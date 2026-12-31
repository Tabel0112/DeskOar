using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace DeskOar
{
    internal sealed partial class WindowsDesktop
    {
        // Use the same explicit executable launch as desktop apps. In particular
        // the resident must never inherit the CLI caller's stdout or stdin.
        internal static void StartCliServer(string session) =>
            StartApplication(new ProcessStartInfo(typeof(Program).Assembly.Location,"--cli-server "+session) { UseShellExecute=false });
    }

    // One local, user-owned named pipe per installation, logon session and name.
    // Each client submits exactly one frame and reads exactly one reply.
    internal sealed class CliSession
    {
        [DllImport("kernel32.dll")] static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe,out int pid);
        [DllImport("kernel32.dll")] static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe,out int pid);

        const int IdleMs=5*60*1000, IOTimeout=10000, MaxReply=64*1024*1024;
        readonly string session, pipeName, mutexName;
        readonly SecurityIdentifier user;
        readonly int login;
        readonly string file=typeof(Program).Assembly.Location;

        internal CliSession(string session)
        {
            this.session=session;
            using (var process=Process.GetCurrentProcess()) login=process.SessionId;
            using (var identity=WindowsIdentity.GetCurrent()) user=identity.User;
            string key=Protocol.Version+"|"+file.ToUpperInvariant()+"|"+user.Value+"|"+login+"|"+session;
            using (var hash=SHA256.Create())
                pipeName="DeskOar.Cli."+BitConverter.ToString(hash.ComputeHash(Cli.Utf8.GetBytes(key))).Replace("-","");
            mutexName=@"Local\"+pipeName;
        }

        Process Peer(PipeStream pipe,bool server)
        {
            int pid;
            bool ok=server ? GetNamedPipeServerProcessId(pipe.SafePipeHandle,out pid)
                           : GetNamedPipeClientProcessId(pipe.SafePipeHandle,out pid);
            if (!ok) throw new IOException();
            var peer=Process.GetProcessById(pid);
            try {
                if (peer.SessionId!=login || !String.Equals(peer.MainModule.FileName,file,StringComparison.OrdinalIgnoreCase))
                    throw new IOException();
                return peer;
            } catch { peer.Dispose(); throw; }
        }

        // Four-byte little-endian length. Negative lengths carry JSON errors.
        static void Send(PipeStream pipe,string text,bool failed)
        {
            byte[] data=Cli.Utf8.GetBytes(text);
            if (data.Length>MaxReply) throw new InvalidDataException();
            byte[] header=BitConverter.GetBytes(failed ? -data.Length : data.Length);
            if (!pipe.WriteAsync(header,0,4).Wait(IOTimeout) ||
                !pipe.WriteAsync(data,0,data.Length).Wait(IOTimeout)) throw new TimeoutException();
        }

        static byte[] Read(PipeStream pipe,int size,int timeout)
        {
            byte[] data=new byte[size];
            var clock=Stopwatch.StartNew();
            for (int offset=0;offset<size;) {
                int left=timeout-(int)clock.ElapsedMilliseconds;
                if (left<=0) throw new TimeoutException();
                var read=pipe.ReadAsync(data,offset,size-offset);
                if (!read.Wait(left) || read.Result==0) throw new EndOfStreamException();
                offset+=read.Result;
            }
            return data;
        }

        static string Receive(PipeStream pipe,bool reply,out bool failed)
        {
            int size=BitConverter.ToInt32(Read(pipe,4,reply ? IdleMs : IOTimeout),0);
            failed=size<0;
            int bound=reply ? MaxReply : Cli.InputLimit+64;
            if (size==0 || size>bound || size<(reply ? -bound : 0)) throw new InvalidDataException();
            return Cli.Utf8.GetString(Read(pipe,Math.Abs(size),IOTimeout));
        }

        internal string Call(string name,string json,out bool failed)
        {
            failed=false;
            using (var pipe=new NamedPipeClientStream(".",pipeName,PipeDirection.InOut,PipeOptions.Asynchronous,
                                                       TokenImpersonationLevel.Identification)) {
                try { pipe.Connect(80); }
                catch (TimeoutException) {
                    if (!Mutex.TryOpenExisting(mutexName,out var existing)) {
                        if (name=="close") return Cli.Closed;
                        WindowsDesktop.StartCliServer(session);
                    } else existing.Dispose();
                    pipe.Connect(IOTimeout);
                }
                if (!user.Equals(pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier)))) throw new IOException();
                using (var server=Peer(pipe,true)) {
                    // Never attempt to reconnect after the first byte might have been sent.
                    try {
                        Send(pipe,name+"\n"+json,false);
                        var result=Receive(pipe,true,out failed);
                        if (name=="close" && !server.WaitForExit(IOTimeout)) throw new TimeoutException();
                        return result;
                    } catch (Exception) {
                        throw new DeskError("SESSION_LOST","No confirmed reply. Inspect state before retrying.","unknown");
                    }
                }
            }
        }

        sealed class Request
        {
            internal NamedPipeServerStream Pipe;
            internal Process Client;
            internal string Name;
            internal Map Args;
            internal CancellationToken Token;
        }

        readonly BlockingCollection<Request> queue=new BlockingCollection<Request>(16);

        // An exit callback may already be queued when the consumer detaches it.
        // Serialize cancellation with disposal, and never capture a later request.
        sealed class ExitSignal : IDisposable
        {
            CancellationTokenSource source=new CancellationTokenSource();
            internal CancellationToken Token => source.Token;
            internal void Cancel() { lock (this) source?.Cancel(); }
            public void Dispose() { lock (this) { source?.Dispose(); source=null; } }
        }

        static Map Execute(Protocol protocol,Request request,CancellationToken shutdown,out bool failed)
        {
            // Once received, stop must clear handles and latch the pause even if
            // its caller exits. Close is handled separately for the same reason.
            if (request.Name=="desk_stop")
                return protocol.Execute(request.Name,request.Args,request.Token,out failed);
            using (var exited=new ExitSignal())
            using (var call=CancellationTokenSource.CreateLinkedTokenSource(request.Token,shutdown,exited.Token)) {
                EventHandler onExit=(_,e)=>exited.Cancel();
                request.Client.Exited+=onExit;
                try {
                    request.Client.EnableRaisingEvents=true;
                    if (request.Client.HasExited) exited.Cancel();
                    return protocol.Execute(request.Name,request.Args,call.Token,out failed);
                } finally { request.Client.Exited-=onExit; }
            }
        }

        // Input runs independently so a valid stop can cancel an in-flight
        // operation and the whole preceding queue, even during an observation.
        void Accept()
        {
            try {
                var security=new PipeSecurity();
                security.SetOwner(user);
                security.SetAccessRuleProtection(true,false);
                security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid,null),
                    PipeAccessRights.FullControl,AccessControlType.Deny));
                security.AddAccessRule(new PipeAccessRule(user,PipeAccessRights.FullControl,AccessControlType.Allow));
                var epoch=new CancellationTokenSource();
                while (true) {
                    var pipe=new NamedPipeServerStream(pipeName,PipeDirection.InOut,32,PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous,65536,65536,security);
                    Process client=null;
                    try {
                        pipe.WaitForConnection();
                        client=Peer(pipe,false);
                        var frame=Receive(pipe,false,out _);
                        int split=frame.IndexOf('\n');
                        if (split<=0 || split>63) throw new InvalidDataException();
                        string name=frame.Substring(0,split), json=frame.Substring(split+1);
                        if (Cli.Utf8.GetByteCount(json)>Cli.InputLimit) throw new InvalidDataException();
                        Map args=Cli.Arguments(json);
                        bool stop=(name=="desk_stop" || name=="close") && args.Count==0;
                        if (stop) {
                            epoch.Cancel();
                            epoch=new CancellationTokenSource();
                        }
                        if (name=="close" && args.Count!=0) throw new InvalidDataException();
                        var request=new Request { Pipe=pipe, Client=client, Name=name, Args=args, Token=epoch.Token };
                        // Leave room for stop and close even if normal calls flood the session.
                        if (stop) queue.Add(request);
                        else if (queue.Count>=queue.BoundedCapacity-2 || !queue.TryAdd(request)) {
                            Send(pipe,Cli.Error("SESSION_BUSY","Session queue full. This request was not dispatched."),true);
                            client.Dispose();
                            pipe.Dispose();
                        }
                        if (name=="close") return;
                    } catch (Exception) { client?.Dispose(); pipe.Dispose(); }
                }
            } catch (Exception) { }
            finally { queue.CompleteAdding(); }
        }

        internal int Listen()
        {
            // Simultaneous first calls may launch siblings. Only the mutex
            // owner can accept work. No tool input goes on its command line.
            using (var mutex=new Mutex(false,mutexName))
            using (var signal=CliShutdown.Open())
            using (var shutdown=new ExitSignal()) {
                try { if (!mutex.WaitOne(0)) return 0; }
                catch (AbandonedMutexException) { }
                var gate=new LocalGate();
                var watcher=ThreadPool.RegisterWaitForSingleObject(signal,(_,expired)=>shutdown.Cancel(),null,Timeout.Infinite,true);
                try {
                    if (signal.WaitOne(0)) return 0;
                    var protocol=new Protocol(gate);
                    new Thread(Accept) { IsBackground=true, Name="DeskOar CLI input" }.Start();
                    while (queue.TryTake(out var request,IdleMs,shutdown.Token)) {
                        using (request.Pipe)
                        using (request.Client) {
                            if (signal.WaitOne(0)) return 0;
                            bool failed=false;
                            string result;
                            try {
                                if (request.Name=="close") {
                                    gate.Shutdown();
                                    result=Cli.Closed;
                                } else {
                                    result=Json.Encode(Execute(protocol,request,shutdown.Token,out failed));
                                }
                            } catch (Exception) {
                                failed=true;
                                result=Cli.Error("EXECUTION_FAILED","Inspect state before retrying.","unknown");
                            }
                            if (shutdown.Token.IsCancellationRequested) return 0;
                            try { Send(request.Pipe,result,failed); }
                            catch (Exception) { } // Client disconnected. Never repeat the operation.
                            if (request.Name=="close") return failed ? 1 : 0;
                        }
                    }
                    return 0;
                } catch (OperationCanceledException) when (shutdown.Token.IsCancellationRequested) { return 0; }
                finally { watcher.Unregister(null); gate.Shutdown(); mutex.ReleaseMutex(); }
            }
        }
    }
}

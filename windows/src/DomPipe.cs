using System;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32.SafeHandles;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace DeskOar
{
    // Exactly one command in flight. Only this browser's two anonymous pipe
    // endpoints are inheritable. No TCP listener or stdin/stdout forwarding.
    internal sealed class DomPipe : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        struct StartupInfoEx {
            public int Size;
            public IntPtr Reserved,Desktop,Title;
            public int X,Y,Width,Height,Columns,Rows,Fill,Flags;
            public short Show,ReservedSize;
            public IntPtr ReservedData,Input,Output,Error,Attributes;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct ProcessInfo {
            public IntPtr Process,Thread;
            public int Pid,Tid;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct JobLimits {
            public long ProcessTime,JobTime;
            public uint Flags;
            public UIntPtr MinWorkingSet,MaxWorkingSet;
            public uint ActiveProcesses;
            public UIntPtr Affinity;
            public uint Priority,Scheduling;
            public ulong Reads,Writes,Other,ReadBytes,WriteBytes,OtherBytes;
            public UIntPtr ProcessMemory,JobMemory,PeakProcess,PeakJob;
        }

        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern bool CreateProcessW(string application,StringBuilder command,IntPtr processAttributes,
            IntPtr threadAttributes,bool inheritHandles,uint flags,IntPtr environment,string directory,
            ref StartupInfoEx startup,out ProcessInfo process);
        [DllImport("kernel32.dll",ExactSpelling=true)] static extern SafeFileHandle CreateJobObjectW(IntPtr security,IntPtr name);
        [DllImport("kernel32.dll")] static extern bool SetInformationJobObject(SafeFileHandle job,int type,ref JobLimits info,int size);
        [DllImport("kernel32.dll")] static extern bool InitializeProcThreadAttributeList(IntPtr list,int count,int flags,ref IntPtr bytes);
        [DllImport("kernel32.dll")] static extern bool UpdateProcThreadAttribute(IntPtr list,int flags,IntPtr key,IntPtr value,IntPtr size,IntPtr prev,IntPtr length);
        [DllImport("kernel32.dll")] static extern void DeleteProcThreadAttributeList(IntPtr list);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(SafeFileHandle handle,uint millis);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)] static extern bool CreateDirectoryW(string path,IntPtr security);

        const int MaxMessage=2*1024*1024;
        static readonly UTF8Encoding Utf8=new UTF8Encoding(false,true);
        readonly byte[] buffer=new byte[16384];
        int start,end,sequence;
        AnonymousPipeServerStream send,receive;
        SafeFileHandle job,process;
        internal string Profile { get; private set; }
        internal bool Running => process!=null && WaitForSingleObject(process,0)==258; // WAIT_TIMEOUT

        internal void Launch(string executable,Action check)
        {
            string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (local.Length<3 || local[1]!=':' || local[2]!='\\') throw new IOException();
            var temp=Path.Combine(local,"Temp");
            Directory.CreateDirectory(temp);
            string profile=Path.Combine(temp,"DeskOar-"+Guid.NewGuid().ToString("N"));
            if (!CreateDirectoryW(profile,IntPtr.Zero)) throw new IOException();
            Profile=profile;
            job=CreateJobObjectW(IntPtr.Zero,IntPtr.Zero);
            var limits=new JobLimits { Flags=0x2000 }; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
            if (job.IsInvalid || !SetInformationJobObject(job,9,ref limits,Marshal.SizeOf(typeof(JobLimits))))
                throw new IOException();

            send=new AnonymousPipeServerStream(PipeDirection.Out,HandleInheritability.Inheritable);
            receive=new AnonymousPipeServerStream(PipeDirection.In,HandleInheritability.Inheritable);
            IntPtr read=send.ClientSafePipeHandle.DangerousGetHandle(),write=receive.ClientSafePipeHandle.DangerousGetHandle();
            // Chromium chrome/test/chromedriver/net/pipe_builder.cc uses decimal
            // uint32 handles, child read first, child write second.
            var command=new StringBuilder().Append('"').Append(executable).Append("\" --user-data-dir=\"")
                .Append(profile).Append("\" --remote-debugging-pipe --remote-debugging-io-pipes=")
                .Append(unchecked((uint)read.ToInt64()).ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(unchecked((uint)write.ToInt64()).ToString(CultureInfo.InvariantCulture))
                .Append(" --enable-automation --disable-sync --no-first-run --no-default-browser-check")
                .Append(" --disable-background-networking --window-size=1150,860 about:blank");

            IntPtr bytes=IntPtr.Zero;
            InitializeProcThreadAttributeList(IntPtr.Zero,2,0,ref bytes);
            if (bytes==IntPtr.Zero) throw new IOException();
            var attributes=Marshal.AllocHGlobal(bytes);
            IntPtr handles=IntPtr.Zero;
            bool initialized=false;
            try {
                initialized=InitializeProcThreadAttributeList(attributes,2,0,ref bytes);
                handles=Marshal.AllocHGlobal(3*IntPtr.Size);
                Marshal.WriteIntPtr(handles,read);
                Marshal.WriteIntPtr(handles,IntPtr.Size,write);
                Marshal.WriteIntPtr(handles,2*IntPtr.Size,job.DangerousGetHandle());
                // HANDLE_LIST and JOB_LIST. Atomic job assignment also covers
                // server failure in the interval before CreateProcessW returns.
                if (!initialized ||
                    !UpdateProcThreadAttribute(attributes,0,(IntPtr)0x20002,handles,(IntPtr)(2*IntPtr.Size),IntPtr.Zero,IntPtr.Zero) ||
                    !UpdateProcThreadAttribute(attributes,0,(IntPtr)0x2000D,handles+2*IntPtr.Size,(IntPtr)IntPtr.Size,IntPtr.Zero,IntPtr.Zero))
                    throw new IOException();
                var startup=new StartupInfoEx { Size=Marshal.SizeOf(typeof(StartupInfoEx)),Attributes=attributes };
                check();
                if (!CreateProcessW(executable,command,IntPtr.Zero,IntPtr.Zero,true,0x80000,IntPtr.Zero,
                        Path.GetDirectoryName(executable),ref startup,out var created)) throw new IOException();
                process=new SafeFileHandle(created.Process,true);
                CloseHandle(created.Thread);
            } finally {
                if (initialized) DeleteProcThreadAttributeList(attributes);
                Marshal.FreeHGlobal(handles);
                Marshal.FreeHGlobal(attributes);
                send.DisposeLocalCopyOfClientHandle();
                receive.DisposeLocalCopyOfClientHandle();
                GC.KeepAlive(job);
            }
        }

        // Preserve the bytes after NUL: a single OS read may also contain
        // the next CDP event. Decode only complete UTF-8 frames.
        string ReadMessage()
        {
            using (var frame=new MemoryStream()) {
                while (true) {
                    if (start==end) {
                        start=0;
                        end=receive.Read(buffer,0,buffer.Length);
                        if (end==0) throw new EndOfStreamException();
                    }
                    int stop=Array.IndexOf(buffer,(byte)0,start,end-start);
                    int size=(stop<0 ? end : stop)-start;
                    if (frame.Length+size>MaxMessage) throw new InvalidDataException();
                    frame.Write(buffer,start,size);
                    start+=size;
                    if (stop<0) continue;
                    start++;
                    return Utf8.GetString(frame.GetBuffer(),0,(int)frame.Length);
                }
            }
        }

        internal Map Command(string method,Map parameters,string session,CancellationToken cancel,Action check,int millis)
        {
            int id=++sequence;
            var request=new Map { ["id"]=id,["method"]=method,["params"]=parameters ?? new Map() };
            if (session!=null) request["sessionId"]=session;
            byte[] data=Utf8.GetBytes(Json.Encode(request)+"\0");
            if (data.Length>MaxMessage) throw new InvalidDataException();
            // Anonymous pipes use synchronous I/O. On timeout or cancellation
            // the caller closes this job, unblocking both directions.
            var exchange=Task.Run(()=>{
                var parser=new JavaScriptSerializer { RecursionLimit=48,MaxJsonLength=MaxMessage };
                check();
                cancel.ThrowIfCancellationRequested();
                send.Write(data,0,data.Length);
                for (int count=0;count<1024;count++) {
                    cancel.ThrowIfCancellationRequested();
                    var response=parser.DeserializeObject(ReadMessage()) as Map;
                    if (response==null) throw new InvalidDataException();
                    if (!response.TryGetValue("id",out object received)) continue;
                    response.TryGetValue("sessionId",out object source);
                    if (!Equals(id,received) || !Equals(session,source)) throw new InvalidDataException();
                    return response;
                }
                throw new InvalidDataException();
            },cancel);
            try {
                if (!exchange.Wait(millis,cancel)) throw new TimeoutException();
            } catch (AggregateException) { return exchange.GetAwaiter().GetResult(); }
            return exchange.Result;
        }

        public void Dispose()
        {
            // Let Chrome observe pipe EOF before closing the whole job.
            try { send?.Dispose(); } catch {}
            try { receive?.Dispose(); } catch {}
            try { if (process!=null) WaitForSingleObject(process,350); } catch {}
            try { job?.Dispose(); } catch {}
            try {
                if (Profile!=null && (process==null || WaitForSingleObject(process,500)==0) &&
                    (File.GetAttributes(Profile)&FileAttributes.ReparsePoint)==0)
                    Directory.Delete(Profile,true);
            } catch {} // Locked profile or unexpected links: leave it in Temp.
            try { process?.Dispose(); } catch {}
        }
    }
}

using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace DeskOar
{
    // Called on the panel's UI thread. An activation request can finish after
    // a newer pause click while an installation is running in the background.
    internal sealed class PanelAccess
    {
        internal int Generation { get; private set; }
        internal void Pause()
        {
            Generation++;
            LocalGate.PauseAll();
        }
        internal bool TryEnable(int requestedGeneration,bool timed)
        {
            if (Generation!=requestedGeneration) return false;
            LocalGate.PauseAll();
            try {
                LocalGate.Set(true,timed);
                if (LocalGate.Read(out _)==null) throw new IOException("无法确认启用状态。");
            } catch { LocalGate.PauseAll(); throw; }
            return true;
        }
        internal async Task<bool> EnableVerified(int requestedGeneration,bool timed,Func<Task> verify)
        {
            if (!TryEnable(requestedGeneration,timed)) return false;
            try {
                await verify();
                return Generation==requestedGeneration;
            } catch(Exception error) {
                if (Generation!=requestedGeneration) return false;
                // A failed revocation must surface its own error, never claim success.
                LocalGate.PauseAll();
                throw new IOException("服务检查未通过，已暂停。"+error.Message,error);
            }
        }
    }

    // One explicit local opt-in interval shared by all connections. A new interval
    // cannot reuse any of the last interval's UI Automation references.
    internal sealed class LocalGate : IDesktop
    {
        IDesktop instance;
        internal void Shutdown() { (instance as IDisposable)?.Dispose(); instance=null; }
        string last;
        internal static string Read(out DateTime expires) => ReadPath(Paths.Permit,out expires,out _);
        // Never let a copied marker authorize a second installation or another Windows user.
        internal static string PermitPrefix(string path)
        {
            bool Named(string known) => String.Equals(Path.GetFileName(path),Path.GetFileName(known),
                StringComparison.OrdinalIgnoreCase);
            if (Named(Paths.LegacyPermit) || Named(Paths.V13Permit) || Named(Paths.V14Permit)) return "";
            string version=Named(Paths.Permit) ? "v110" : Named(Paths.V100Permit) ? "v100" : Named(Paths.V90Permit) ? "v90" : Named(Paths.V80Permit) ? "v80" : Named(Paths.V71Permit) ? "v71" :
                Named(Paths.V70Permit) ? "v70" : Named(Paths.V60Permit) ? "v60" :
                Named(Paths.V31Permit) ? "v31" :
                Named(Paths.V30Permit) ? "v30" :
                Named(Paths.V20Permit) ? "v20" :
                Named(Paths.V17Permit) ? "v7" : Named(Paths.V16Permit) ? "v6" :
                Named(Paths.V15Permit) ? "v5" : throw new InvalidDataException("未知的授权文件。");
            string user;
            if (Environment.OSVersion.Platform==PlatformID.Win32NT) {
                using (var id=System.Security.Principal.WindowsIdentity.GetCurrent())
                    user=id.User.Value;
            } else user=Environment.UserName;
            return version+"|"+user+"|"+Path.GetFullPath(path)+"|";
        }
        static bool Permanent(string value) => value.StartsWith("enabled:",StringComparison.Ordinal) &&
            Guid.TryParseExact(value.Substring(8),"N",out _);
        static string Marker(string path)
        {
            if ((File.GetAttributes(Path.GetDirectoryName(path))&FileAttributes.ReparsePoint)!=0)
                throw new InvalidDataException("安装目录是链接，已停止。");
            if ((File.GetAttributes(path)&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0)
                throw new InvalidDataException("启用文件路径异常，已停止。");
            using (var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
            using (var text=new StreamReader(file)) {
                var prefix=PermitPrefix(path);
                if (file.Length>(prefix.Length>0?4096:100)) throw new InvalidDataException("启用文件大小异常，已保留。");
                var value=text.ReadToEnd();
                if (!value.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("授权与安装位置或账户不匹配。");
                value=value.Substring(prefix.Length);
                if (Permanent(value) || (long.TryParse(value,out long ticks) && ticks>0 && ticks<=DateTime.MaxValue.Ticks))
                    return value;
                throw new InvalidDataException("启用文件格式异常，已保留。");
            }
        }
        static bool Valid(string token,out DateTime expires)
        {
            if (Permanent(token)) { expires=DateTime.MaxValue; return true; }
            expires=new DateTime(long.Parse(token),DateTimeKind.Utc);
            var now=DateTime.UtcNow;
            return expires>now && expires<=now.AddHours(2).AddMinutes(1);
        }
        static string ReadPath(string path,out DateTime expires,out string reason)
        {
            expires=DateTime.MinValue;
            reason="enabled";
            if (path==null) { reason="unregistered_copy"; return null; }
            try {
                string token=Marker(path);
                if (Valid(token,out expires)) return token;
                reason="expired";
            } catch(FileNotFoundException) { reason="missing"; }
              catch(DirectoryNotFoundException) { reason="missing"; }
              catch(InvalidDataException) { reason="invalid"; }
              catch { reason="unreadable"; }
            return null;
        }
        static string ServiceRead(out DateTime expires,out string reason)
        {
            try { return ReadPath(Paths.ServicePermit,out expires,out reason); }
            catch { expires=DateTime.MinValue; reason="unreadable"; return null; }
        }
        internal static void Clear(string path)
        {
            try { Marker(path); }
            catch (FileNotFoundException) { return; }
            catch (DirectoryNotFoundException) { return; }
            File.Delete(path);
        }
        // Revocation must work with no config, no installed EXE and no Codex
        // connection. Never enumerate the directory or touch unrelated files.
        static string[] Permits => new[]{Paths.Permit,Paths.V100Permit,Paths.V90Permit,Paths.V80Permit,Paths.V71Permit,Paths.V70Permit,Paths.V60Permit,Paths.V31Permit,Paths.V30Permit,Paths.V20Permit,Paths.V17Permit,Paths.V16Permit,Paths.V15Permit,Paths.V14Permit,Paths.V13Permit,Paths.LegacyPermit};
        internal static void PauseAll()
        {
            var errors=new System.Collections.Generic.List<Exception>();
            foreach (var path in Permits) {
                try {
                    Clear(path);
                    try {
                        File.GetAttributes(path);
                        throw new IOException("启用文件仍存在。");
                    }
                    catch (FileNotFoundException) { }
                    catch (DirectoryNotFoundException) { }
                }
                catch (Exception ex) { errors.Add(ex); }
            }
            if (errors.Count!=0)
                throw new IOException("未能确认全部暂停（0x"+errors[0].HResult.ToString("X8")+
                    "）。请退出 ChatGPT 和 Codex，再点「立即暂停」。",new AggregateException(errors));
        }
        // Unlike ReadPath, the panel must distinguish access errors from expiry.
        internal static bool AnyEnabled(out bool current,out DateTime until)
        {
            current=false;
            until=DateTime.MinValue;
            bool enabled=false;
            foreach (var path in Permits) {
                string token;
                try { token=Marker(path); }
                catch (FileNotFoundException) { continue; }
                catch (DirectoryNotFoundException) { continue; }
                if (!Valid(token,out var expires)) continue;
                enabled=true;
                if (path==Paths.Permit) current=true;
                if (expires>until) until=expires;
            }
            return enabled;
        }
        internal static void Set(bool on,bool timed=false)
        {
            Clear(Paths.Permit);
            if (!on) return;
            string marker=PermitPrefix(Paths.Permit)+(timed ? DateTime.UtcNow.AddHours(2).Ticks.ToString() : "enabled:"+Guid.NewGuid().ToString("N"));
            using (var file=new FileStream(Paths.Permit,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            using (var writer=new StreamWriter(file))
                writer.Write(marker);
        }
        public Map Call(string name,Map args,CancellationToken cancel)
        {
            var token=ServiceRead(out DateTime expires,out string reason);
            if (token!=last || token==null || name=="desk_release") {
                (instance as IDisposable)?.Dispose();
                instance=null; last=token;
            }
            if (name=="status") {
                return new Map { ["backend"]="Windows UI Automation",["localPaused"]=token==null,
                    ["localAccess"]=reason,
                    ["paused"]=token==null,["interactive"]=Environment.UserInteractive,
                    ["allowedUntilUtc"]=token==null || expires==DateTime.MaxValue ? null : expires.ToString("o"),
                    ["snapshotSeconds"]=120,["screenCapture"]="PrintWindow",["input"]="SendInput" };
            }
            if (name=="desk_release") { instance=null; return new Map {["released"]=true}; }
            if (token==null) throw new DeskError("PAUSED","DeskOar "+Protocol.Version+" 本机授权状态 "+reason+"。请检查控制台版本并重启客户端。desk_resume 无法修改本机授权。");
            if (instance==null) instance=new WindowsDesktop(()=>ServiceRead(out _,out _)==token);
            using (var linked=CancellationTokenSource.CreateLinkedTokenSource(cancel)) {
                using (var watcher=new System.Threading.Timer(tick=>{
                    if (ServiceRead(out _,out _)!=token) {
                        try { linked.Cancel(); } catch(ObjectDisposedException) {}
                    }
                },null,50,50)) {
                    return instance.Call(name,args,linked.Token);
                }
            }
        }
    }
}

using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;
namespace DeskOar {
    // Isolate all paths, shortcuts and UIA calls. Never touch a real installation.
    static class Paths {
        public static string Root=Path.Combine(Path.GetTempPath(),"deskoar-test-"+Guid.NewGuid().ToString("N"));
        public static string UserProfile => Root;
        public static string Home=Path.Combine(Root,"中文 路径");
        public static string LegacyInstalled=Path.Combine(Home,"MacDesk.exe");
        public static string V13Installed=Path.Combine(Home,"MacDesk-0.1.3.exe");
        public static string V14Installed=Path.Combine(Home,"MacDesk-0.1.4.exe");
        public static string V15Installed=Path.Combine(Home,"MacDesk-0.1.5.exe");
        public static string V16Installed=Path.Combine(Home,"MacDesk-0.1.6.exe");
        public static string V17Installed=Path.Combine(Home,"MacDesk-0.1.7.exe");
        public static string V20Installed=Path.Combine(Home,"MacDesk-0.2.0.exe");
        public static string V30Installed=Path.Combine(Home,"MacDesk-0.3.0.exe");
        public static string V31Installed=Path.Combine(Home,"MacDesk-0.3.1.exe");
        public static string V60Installed=Path.Combine(Home,"MacDesk-0.6.0.exe");
        public static string V70Installed=Path.Combine(Home,"MacDesk-0.7.0.exe");
        public static string V71Installed=Path.Combine(Home,"DeskOar-0.7.1.exe");
        public static string V80Installed=Path.Combine(Home,"DeskOar-0.8.0.exe");
        public static string V90Installed=Path.Combine(Home,"DeskOar-0.9.0.exe");
        public static string V100Installed=Path.Combine(Home,"DeskOar-0.10.0.exe");
        public static string Installed=Path.Combine(Home,"DeskOar-0.11.0.exe");
        public static string LegacyPermit=Path.Combine(Home,"desktop.permit");
        public static string V13Permit=Path.Combine(Home,"desktop-0.1.3.permit");
        public static string V14Permit=Path.Combine(Home,"desktop-0.1.4.permit");
        public static string V15Permit=Path.Combine(Home,"desktop-0.1.5.permit");
        public static string V16Permit=Path.Combine(Home,"desktop-0.1.6.permit");
        public static string V17Permit=Path.Combine(Home,"desktop-0.1.7.permit");
        public static string V20Permit=Path.Combine(Home,"desktop-0.2.0.permit");
        public static string V30Permit=Path.Combine(Home,"desktop-0.3.0.permit");
        public static string V31Permit=Path.Combine(Home,"desktop-0.3.1.permit");
        public static string V60Permit=Path.Combine(Home,"desktop-0.6.0.permit");
        public static string V70Permit=Path.Combine(Home,"desktop-0.7.0.permit");
        public static string V71Permit=Path.Combine(Home,"desktop-0.7.1.permit");
        public static string V80Permit=Path.Combine(Home,"desktop-0.8.0.permit");
        public static string V90Permit=Path.Combine(Home,"desktop-0.9.0.permit");
        public static string V100Permit=Path.Combine(Home,"desktop-0.10.0.permit");
        public static string Permit=Path.Combine(Home,"desktop-0.11.0.permit");
        public static string ServiceHome => Home;
        public static string ServicePermit => Permit;
        public static string Config=Path.Combine(Root,"configuration","config.toml");
        public static string Link=Path.Combine(Root,"link");
        public static string LegacyLink=Path.Combine(Root,"old-link");
    }
    class WindowsDesktop : IDesktop {
        public WindowsDesktop(Func<bool> stillAuthorized) {}
        public static int Count;
        readonly int number=++Count;
        public static ManualResetEventSlim Started=new ManualResetEventSlim();
        public Map Call(string name, Map args,CancellationToken token) {
            if(name=="long") { Started.Set(); if(!token.WaitHandle.WaitOne(3000)) throw new Exception("timeout"); }
            return new Map {["number"]=number,["cancelled"]=token.IsCancellationRequested};
        }
    }
    class InstallTests {
        static void Check(bool ok,[System.Runtime.CompilerServices.CallerLineNumber] int line=0) { if(!ok) throw new Exception("failed at line "+line); }
        static string Contents(string path) => File.Exists(path) ? Convert.ToBase64String(File.ReadAllBytes(path)) : null;
        static void Reject(Action action) {
            try { action(); throw new Exception("expected refusal"); }
            catch(InvalidDataException) { }
            catch(IOException) { }
        }
        static void Refused() {
            var before=new System.Collections.Generic.Dictionary<string,string>();
            foreach (string path in new[]{Paths.Config,Paths.LegacyInstalled,Paths.V13Installed,Paths.V14Installed,
                Paths.V15Installed,Paths.V16Installed,Paths.V17Installed,Paths.V20Installed,Paths.V30Installed,Paths.V31Installed,Paths.V60Installed,Paths.V70Installed,Paths.V71Installed,Paths.V80Installed,Paths.V90Installed,Paths.V100Installed,Paths.LegacyPermit,
                Paths.V13Permit,Paths.V14Permit,Paths.V15Permit,Paths.V16Permit,Paths.V17Permit,Paths.V20Permit,Paths.V30Permit,Paths.V31Permit,Paths.V60Permit,Paths.V70Permit,Paths.V71Permit,Paths.V80Permit,Paths.V90Permit,Paths.V100Permit})
                before.Add(path,Contents(path));
            Reject(()=>Installation.Upgrade(b=>{ throw new Exception("unexpected shortcut"); }));
            foreach (var file in before) Check(file.Value==Contents(file.Key));
        }
        [System.Runtime.InteropServices.DllImport("libc",SetLastError=true)]
        static extern int symlink(string source,string link);
        static void CheckUpgrade(string previous,string initial,string conflict,Action<bool> shortcut) {
            long size=new FileInfo(previous).Length;
            string previousPath,previousPermit;
            switch (size) {
                case 257536: previousPath=Paths.V100Installed; previousPermit=Paths.V100Permit; break;
                case 215552: previousPath=Paths.V90Installed; previousPermit=Paths.V90Permit; break;
                case 178688: previousPath=Paths.V80Installed; previousPermit=Paths.V80Permit; break;
                case 162816: previousPath=Paths.V71Installed; previousPermit=Paths.V71Permit; break;
                case 161792: previousPath=Paths.V70Installed; previousPermit=Paths.V70Permit; break;
                case 153088: previousPath=Paths.V60Installed; previousPermit=Paths.V60Permit; break;
                case 165888: previousPath=Paths.V31Installed; previousPermit=Paths.V31Permit; break;
                case 163840: previousPath=Paths.V30Installed; previousPermit=Paths.V30Permit; break;
                case 144384: previousPath=Paths.V20Installed; previousPermit=Paths.V20Permit; break;
                case 130048: previousPath=Paths.V17Installed; previousPermit=Paths.V17Permit; break;
                case 118272: previousPath=Paths.V16Installed; previousPermit=Paths.V16Permit; break;
                case 119296: previousPath=Paths.V15Installed; previousPermit=Paths.V15Permit; break;
                case 114176: previousPath=Paths.V14Installed; previousPermit=Paths.V14Permit; break;
                case 107008: previousPath=Paths.V13Installed; previousPermit=Paths.V13Permit; break;
                default: previousPath=Paths.LegacyInstalled; previousPermit=Paths.LegacyPermit; break;
            }
            string prefix=LocalGate.PermitPrefix(previousPermit);
            const string oldLabel="开启、暂停或移除 MacDesk", label="开启、暂停或移除 DeskOar";
            bool macDesk=Registration.IsMacDesk(previousPath);
            string description=macDesk ? oldLabel : label;
            // A known binary must still be rejected if placed at another release's path.
            var preserved=new System.Collections.Generic.Dictionary<string,string>();
            foreach (string wrongPath in new[]{Paths.LegacyInstalled,Paths.V13Installed,Paths.V14Installed,
                Paths.V15Installed,Paths.V16Installed,Paths.V17Installed,Paths.V20Installed,Paths.V30Installed,Paths.V31Installed,Paths.V60Installed,Paths.V70Installed,Paths.V71Installed,Paths.V80Installed,Paths.V90Installed,Paths.V100Installed}) {
                if (wrongPath==previousPath) continue;
                byte[] other=File.Exists(wrongPath) ? File.ReadAllBytes(wrongPath) : null;
                File.Copy(previous,wrongPath,true);
                File.WriteAllText(Paths.Config,initial+"\r\n"+new Registration(Paths.Config,wrongPath,legacy:Registration.IsMacDesk(wrongPath)).Block());
                Check(!Installation.CanUpgrade && !Installation.ManagedLink(wrongPath,"",Paths.Home,description,wrongPath));
                Refused();
                if (other==null) File.Delete(wrongPath);
                else File.WriteAllBytes(wrongPath,other);
                preserved.Add(wrongPath,Contents(wrongPath));
            }
            string managed=initial+"\r\n"+new Registration(Paths.Config,previousPath,legacy:macDesk).Block();
            string current=initial+"\r\n"+new Registration(Paths.Config,Paths.Installed).Block();
            if (previousPath!=Paths.LegacyInstalled && previousPath!=Paths.V13Installed) {
                managed=managed.Replace("timeout_sec = 30","timeout_sec = 60");
                current=current.Replace("timeout_sec = 30","timeout_sec = 60");
            }
            string stale=previousPath+".stale.tmp";
            File.WriteAllText(stale,"keep");
            byte[] tampered=File.ReadAllBytes(previous);
            tampered[tampered.Length-1]^=1;
            File.WriteAllBytes(previousPath,tampered);
            File.WriteAllText(Paths.Config,managed);
            Check(!Installation.CanUpgrade && !Installation.ManagedLink(previousPath,"",Paths.Home,description,previousPath));
            Refused();
            File.Copy(previous,previousPath,true);
            string oldBytes=Contents(previousPath);
            File.WriteAllText(previousPermit,prefix+"enabled:"+Guid.NewGuid().ToString("N"));
            File.WriteAllText(Paths.Config,initial);
            Refused();
            File.WriteAllText(Paths.Config,managed.Replace("--mcp","--changed"));
            Refused();
            File.WriteAllText(Paths.Config,managed+conflict);
            Refused();
            File.WriteAllText(Paths.Config,managed+conflict.Replace("macdesk","deskoar"));
            Refused();
            Reject(()=>Installation.Install(shortcut));
            Check(File.ReadAllText(Paths.Config)==managed+conflict.Replace("macdesk","deskoar") && !Installation.HasCopy);
            File.WriteAllText(Paths.Config,managed);
            File.WriteAllText(Paths.Installed,"foreign file");
            Refused();
            Reject(()=>Installation.Remove(shortcut));
            Check(File.ReadAllText(Paths.Installed)=="foreign file");
            File.Delete(Paths.Installed);
            if (Environment.OSVersion.Platform==PlatformID.Unix) {
                Check(symlink(Installation.Source,Paths.Installed)==0);
                Refused();
                Check(!Installation.HasCopy);
                File.Delete(Paths.Installed);
            }
            Check(Installation.ManagedLink(previousPath,"",Paths.Home,description,previousPath));
            Check(!Installation.ManagedLink(previousPath,"",Paths.Home,description));
            Check(!Installation.ManagedLink(previousPath,"--mcp",Paths.Home,description,previousPath));
            Check(!Installation.ManagedLink(previousPath,"",Paths.Home,"foreign",previousPath));
            Check(!Installation.ManagedLink(stale,"",Paths.Home,description,previousPath));
            Check(!Installation.ManagedLink(previousPath,"",Paths.Root,description,previousPath));
            Check(!Installation.ManagedLink(Paths.Installed,"",Paths.Home,oldLabel));
            Check(!Installation.ManagedLink(previousPath,"",Paths.Home,macDesk ? label : oldLabel,previousPath));
            Check(Installation.ManagedLink(Paths.Installed,"",Paths.Home,label));
            Check(Installation.ManagedLink(Paths.Installed,"",Paths.Home,label,previousPath)==!macDesk);
            File.WriteAllText(Paths.Link,"foreign");
            File.SetAttributes(previousPath,FileAttributes.ReadOnly);
            var writeTime=File.GetLastWriteTimeUtc(previousPath);
            try {
                using (File.Open(previousPath,FileMode.Open,FileAccess.Read,FileShare.Read)) {
                    Check(Installation.CanUpgrade && !Installation.Installed && File.Exists(previousPermit));
                    Reject(()=>Installation.Upgrade(shortcut,_=>{ throw new Exception("unexpected migration"); },expected: previousPath+".changed"));
                    Check(!Installation.HasCopy && File.Exists(previousPermit) && File.ReadAllText(Paths.Config)==managed);
                    File.WriteAllText(previousPermit,"unknown");
                    Refused();
                    Check(Installation.CanUpgrade && Installation.HasCopy && !Installation.Installed);
                    Reject(()=>Installation.Remove(shortcut));
                    Reject(()=>Installation.Install(shortcut));
                    EnableAll();
                    try {
                        Installation.Upgrade(shortcut,path=>{
                            Check(path==previousPath && AllPaused());
                            DotSkill.Verify();
                            throw new UnauthorizedAccessException(Paths.Config);
                        });
                        throw new Exception("expected write failure");
                    } catch(IOException e) {
                        Check(e.Message.Contains("更新 Codex 配置") && e.Message.Contains("0x80070005") && !e.Message.Contains(Paths.Root));
                    }
                    Check(AllPaused());
                    Check(Installation.CanUpgrade && !Installation.Installed && File.ReadAllText(Paths.Config)==managed);
                    Check(!File.Exists(DotSkill.Skill));
                    // Retrying with no legacy permit and an already verified copy must work.
                    string result=Installation.Upgrade(b=>{ throw new UnauthorizedAccessException(); });
                    Check(result.Contains("快捷方式未更新") && File.ReadAllText(Paths.Link)=="foreign");
                    Check(!Installation.CanUpgrade && Installation.Installed && File.ReadAllText(Paths.Config)==current);
                    Check(AllPaused());
                    LocalGate.Set(true);
                    Check(LocalGate.Read(out _)!=null && !File.Exists(previousPermit));
                    EnableAll();
                    Installation.Remove(shortcut);
                    Check(AllPaused() && File.ReadAllText(Paths.Config)==initial && !File.Exists(Paths.Installed));
                    File.WriteAllText(Paths.Config,managed);
                    File.WriteAllText(previousPermit,prefix+DateTime.UtcNow.AddMinutes(20).Ticks.ToString());
                    bool linked=false;
                    Installation.Upgrade(b=>linked=b);
                    Check(linked && Installation.Installed && !Installation.CanUpgrade && !File.Exists(previousPermit));
                    Installation.Remove(shortcut);
                    Installation.Install(shortcut);
                    Check(Installation.Installed && !Installation.CanUpgrade);
                    Installation.Remove(shortcut);
                }
                Check(File.GetLastWriteTimeUtc(previousPath)==writeTime &&
                    (File.GetAttributes(previousPath)&FileAttributes.ReadOnly)!=0);
                foreach (var other in preserved) Check(Contents(other.Key)==other.Value);
                Check(Contents(previousPath)==oldBytes && File.ReadAllText(stale)=="keep" &&
                    File.ReadAllText(Paths.Config)==initial && File.ReadAllText(Paths.Link)=="foreign");
                Console.WriteLine("PASS read-only locked legacy, migration, denied write retry, separate permits, stale files and reinstall: "+Path.GetFileName(previous));
            } finally {
                File.SetAttributes(previousPath,FileAttributes.Normal);
            }
        }
        static void EnableAll() {
            File.WriteAllText(Paths.LegacyPermit,"enabled:"+Guid.NewGuid().ToString("N"));
            File.WriteAllText(Paths.V13Permit,DateTime.UtcNow.AddMinutes(10).Ticks.ToString());
            File.WriteAllText(Paths.V14Permit,"enabled:"+Guid.NewGuid().ToString("N"));
            foreach (string path in new[]{Paths.V15Permit,Paths.V16Permit,Paths.V17Permit,Paths.V20Permit,Paths.V30Permit,Paths.V31Permit,Paths.V60Permit,Paths.V70Permit,Paths.V71Permit,Paths.V80Permit,Paths.V90Permit,Paths.V100Permit})
                File.WriteAllText(path,LocalGate.PermitPrefix(path)+"enabled:"+Guid.NewGuid().ToString("N"));
            LocalGate.Set(true);
        }
        static bool OlderPaused() => !File.Exists(Paths.LegacyPermit) && !File.Exists(Paths.V13Permit) &&
            !File.Exists(Paths.V14Permit) && !File.Exists(Paths.V15Permit) && !File.Exists(Paths.V16Permit) &&
            !File.Exists(Paths.V17Permit) && !File.Exists(Paths.V20Permit) && !File.Exists(Paths.V30Permit) && !File.Exists(Paths.V31Permit) && !File.Exists(Paths.V60Permit) && !File.Exists(Paths.V70Permit) && !File.Exists(Paths.V71Permit) && !File.Exists(Paths.V80Permit) && !File.Exists(Paths.V90Permit) && !File.Exists(Paths.V100Permit);
        static bool AllPaused() => OlderPaused() && !File.Exists(Paths.Permit);
        static void CheckPermitIdentity(Func<string,Map> call) {
            string legacy="enabled:"+Guid.NewGuid().ToString("N");
            string v15=LocalGate.PermitPrefix(Paths.V15Permit)+legacy;
            string v16=LocalGate.PermitPrefix(Paths.V16Permit)+legacy;
            string v17=LocalGate.PermitPrefix(Paths.V17Permit)+legacy;
            string v20=LocalGate.PermitPrefix(Paths.V20Permit)+legacy;
            string v30=LocalGate.PermitPrefix(Paths.V30Permit)+legacy;
            string v31=LocalGate.PermitPrefix(Paths.V31Permit)+legacy;
            string v60=LocalGate.PermitPrefix(Paths.V60Permit)+legacy;
            string v70=LocalGate.PermitPrefix(Paths.V70Permit)+legacy;
            string v100=LocalGate.PermitPrefix(Paths.V100Permit)+legacy;
            Check(v100.StartsWith("v100|",StringComparison.Ordinal));
            string v90=LocalGate.PermitPrefix(Paths.V90Permit)+legacy;
            Check(v90.StartsWith("v90|",StringComparison.Ordinal));
            string v80=LocalGate.PermitPrefix(Paths.V80Permit)+legacy;
            string v71=LocalGate.PermitPrefix(Paths.V71Permit)+legacy;
            Check(v15.StartsWith("v5|",StringComparison.Ordinal));
            Check(v16.StartsWith("v6|",StringComparison.Ordinal));
            Check(v17.StartsWith("v7|",StringComparison.Ordinal));
            Check(v20.StartsWith("v20|",StringComparison.Ordinal));
            Check(v30.StartsWith("v30|",StringComparison.Ordinal));
            Check(v31.StartsWith("v31|",StringComparison.Ordinal));
            Check(v60.StartsWith("v60|",StringComparison.Ordinal));
            Check(v70.StartsWith("v70|",StringComparison.Ordinal));
            Check(v80.StartsWith("v80|",StringComparison.Ordinal));
            Check(v71.StartsWith("v71|",StringComparison.Ordinal));
            foreach (string path in new[]{Paths.V14Permit,Paths.V15Permit,Paths.V16Permit,Paths.V17Permit,Paths.V20Permit,Paths.V30Permit,Paths.V31Permit,Paths.V60Permit,Paths.V70Permit,Paths.V71Permit,Paths.V80Permit,Paths.V90Permit,Paths.V100Permit}) {
                File.WriteAllText(path,path==Paths.V14Permit ? legacy : LocalGate.PermitPrefix(path)+legacy);
                Check(LocalGate.AnyEnabled(out bool current,out _) && !current);
                Check((bool)call("status")["localPaused"] && (string)call("status")["localAccess"]=="missing");
                LocalGate.PauseAll();
                Check(AllPaused());
            }
            LocalGate.Set(true);
            string valid=File.ReadAllText(Paths.Permit);
            Check(valid.StartsWith("v110|",StringComparison.Ordinal));
            Check((string)call("status")["localAccess"]=="enabled");
            // Change only the user field. Keep the same version, path and live token.
            string otherUser=valid.Insert(valid.IndexOf('|')+1,"other-");
            string oldVersion="v100"+valid.Substring(4);
            foreach (string invalid in new[]{otherUser,oldVersion,v15,v16,v17,v20,v30,v31,v60,v70,v71,v80,v90,v100,legacy,DateTime.UtcNow.AddMinutes(10).Ticks.ToString()}) {
                File.WriteAllText(Paths.Permit,invalid);
                var status=call("status");
                Check((bool)status["localPaused"] && (string)status["localAccess"]=="invalid");
                try { call("desk_apps"); throw new Exception("accepted incompatible permit"); }
                catch (DeskError e) { Check(e.Code=="PAUSED"); }
                Reject(()=>LocalGate.Set(true));
                Reject(()=>LocalGate.PauseAll());
                Check(File.ReadAllText(Paths.Permit)==invalid);
            }
            File.Delete(Paths.Permit);
            Console.WriteLine("PASS old permits and different user cannot enable the current service");
        }
        static void CheckSkill(string initial,Action<bool> shortcut) {
            var file=DotSkill.Skill;
            var folder=Path.GetDirectoryName(file);
            var marker=Path.Combine(folder,".deskoar-dot.receipt");
            var agents=Path.Combine(Paths.Root,".agents");
            if (Environment.OSVersion.Platform==PlatformID.Unix) {
                var other=Path.Combine(Paths.Root,"unrelated");
                Directory.CreateDirectory(other);
                Check(symlink(other,agents)==0);
                Reject(()=>Installation.Install(shortcut));
                Check(!Installation.HasCopy && Directory.GetFileSystemEntries(other).Length==0);
                File.Delete(agents);
                Directory.CreateDirectory(folder);
                foreach (string link in new[]{file,marker}) {
                    Check(symlink(Paths.Config,link)==0);
                    Reject(()=>Installation.Install(shortcut));
                    Check(File.ReadAllText(Paths.Config)==initial && !Installation.HasCopy);
                    File.Delete(link);
                }
            }
            Directory.CreateDirectory(folder);
            var note=Path.Combine(folder,"my-note.txt");
            File.WriteAllText(note,"keep");
            Reject(()=>Installation.Install(shortcut));
            Check(File.ReadAllText(note)=="keep" && !File.Exists(file) && !File.Exists(marker));
            File.Delete(note);
            File.WriteAllText(file,"custom");
            Reject(()=>Installation.Install(shortcut));
            Check(File.ReadAllText(file)=="custom" && !File.Exists(marker) && File.ReadAllText(Paths.Config)==initial);
            File.Delete(file);
            Reject(()=>DotSkill.Configure(()=>{ DotSkill.Verify(); throw new IOException(); }));
            Check(!File.Exists(file) && !File.Exists(marker));
            Installation.Install(shortcut);
            DotSkill.Verify();
            string contents=File.ReadAllText(file);
            Check(contents.Contains(Paths.Installed) && !contents.Contains("__DESKOAR_BIN__"));
            File.WriteAllText(file,contents+"local edit");
            Reject(()=>DotSkill.Verify());
            Reject(()=>Installation.Install(shortcut));
            Check(Installation.Remove(shortcut).Contains("Dot"));
            Check(File.ReadAllText(file)==contents+"local edit" && File.ReadAllText(Paths.Config)==initial);
            File.Delete(file);
            Installation.Install(shortcut);
            DotSkill.Verify();
            Installation.Remove(shortcut);
            Check(!File.Exists(file) && !File.Exists(marker));
            Console.WriteLine("PASS embedded skill path, rollback, conflict, edited files and uninstall");
        }
        static void CheckPause(string initial,Action<bool> shortcut) {
            Installation.Install(shortcut);
            string managed=File.ReadAllText(Paths.Config);
            var panel=new PanelAccess();
            int pending=panel.Generation;
            panel.Pause();
            Check(!panel.TryEnable(pending,false) && AllPaused());
            Reject(()=>panel.EnableVerified(panel.Generation,false,()=>Task.FromException(
                new IOException("verification failed"))).GetAwaiter().GetResult());
            Check(AllPaused());
            var pendingProbe=new TaskCompletionSource<bool>();
            var check=panel.EnableVerified(panel.Generation,false,()=>pendingProbe.Task);
            panel.Pause();
            pendingProbe.SetResult(true);
            Check(!check.GetAwaiter().GetResult() && AllPaused());
            Console.WriteLine("PASS rollback on failed probe and local pause during verification");
            Check(panel.TryEnable(panel.Generation,true));
            Check(LocalGate.AnyEnabled(out bool active,out _) && active);
            File.WriteAllText(Paths.Config,managed.Replace("timeout_sec = 30","timeout_sec = 60"));
            Check(Installation.Installed);
            panel.Pause();
            Check(AllPaused() && File.ReadAllText(Paths.Config).Contains("timeout_sec = 60"));
            Console.WriteLine("PASS pause wins over late enable and preserves an edited timeout");
            string custom=managed.Replace("--mcp","--edited");
            File.WriteAllText(Paths.Config,custom);
            EnableAll();
            LocalGate.PauseAll();
            Check(AllPaused() && File.ReadAllText(Paths.Config)==custom);
            File.Delete(Paths.Config);
            EnableAll();
            LocalGate.PauseAll();
            Check(AllPaused() && !File.Exists(Paths.Config));
            File.WriteAllText(Paths.Config,managed);
            using (File.Open(Paths.Config,FileMode.Open,FileAccess.Read,FileShare.None)) {
                EnableAll();
                LocalGate.PauseAll();
                Check(AllPaused());
                EnableAll();
                Reject(()=>Installation.Remove(shortcut));
                Check(AllPaused() && Installation.HasCopy);
            }
            Check(File.ReadAllText(Paths.Config)==managed);
            EnableAll();
            File.WriteAllText(Paths.Permit,"foreign"); // first path checked by PauseAll
            Reject(()=>LocalGate.PauseAll());
            Check(File.ReadAllText(Paths.Permit)=="foreign" && OlderPaused());
            File.Delete(Paths.Permit);
            Installation.Remove(shortcut);
            Check(AllPaused() && File.ReadAllText(Paths.Config)==initial);
            File.WriteAllText(Paths.V13Permit,"enabled:"+Guid.NewGuid().ToString("N"));
            Check(!Installation.HasCopy && LocalGate.AnyEnabled(out bool current,out _) && !current);
            LocalGate.PauseAll();
            Check(!LocalGate.AnyEnabled(out _,out _) && AllPaused());
            Console.WriteLine("PASS pause independent of edited, missing or locked config; invalid marker does not prevent other revocations");
        }
        static void Main(string[] args) {
            bool shortcut=false;
            Action<bool> fake=b=>shortcut=b;
            var gate=new LocalGate();
            Func<string,Map> call=name=>gate.Call(name,new Map(),CancellationToken.None);
            string initial="[mcp_servers.other]\ncommand='unchanged'";
            Directory.CreateDirectory(Path.GetDirectoryName(Paths.Config));
            try {
                File.WriteAllText(Paths.Config,initial);
                CheckSkill(initial,fake);
                Installation.Install(fake);
                Check(shortcut && Installation.Installed && File.Exists(Paths.Installed));
                Check((bool)call("status")["localPaused"]);
                CheckPermitIdentity(call);
                LocalGate.Set(true,true);
                Check(!(bool)call("status")["localPaused"] && call("status")["allowedUntilUtc"]!=null);
                int n=(int)call("desk_apps")["number"];
                var ongoing=Task.Run(()=>call("long"));
                Check(WindowsDesktop.Started.Wait(3000));
                new PanelAccess().Pause();
                Check((bool)ongoing.Result["cancelled"]);
                LocalGate.Set(true);
                Check((int)call("desk_apps")["number"]!=n && call("status")["allowedUntilUtc"]==null);
                File.WriteAllText(Paths.Permit,LocalGate.PermitPrefix(Paths.Permit)+DateTime.UtcNow.AddSeconds(-1).Ticks.ToString());
                Check((bool)call("status")["paused"] && (string)call("status")["localAccess"]=="expired");
                Installation.Install(fake);
                Installation.Remove(fake);
                Check(!shortcut && !File.Exists(Paths.Permit) && !File.Exists(Paths.Installed));
                Check(File.ReadAllText(Paths.Config)==initial);
                CheckPause(initial,fake);
                string conflict="[mcp_servers.macdesk]\ncommand='another program'";
                File.WriteAllText(Paths.Config,conflict);
                try { Installation.Install(fake); throw new Exception("conflict missed"); }
                catch(InvalidDataException) { }
                Check(!File.Exists(Paths.Installed) && File.ReadAllText(Paths.Config)==conflict);
                Console.WriteLine("PASS isolated install, enable, expiry, mid-call pause, fresh handles, removal and rollback");
                var managed=initial+"\r\n"+new Registration(Paths.Config,Paths.LegacyInstalled,legacy:true).Block();
                File.WriteAllText(Paths.Config,managed);
                File.WriteAllBytes(Paths.LegacyInstalled,new byte[97792]);
                Check(!Installation.CanUpgrade);
                Refused();
                Console.WriteLine("PASS unknown legacy file preserved");
                foreach(string previous in args) CheckUpgrade(previous,initial,conflict,fake);
            } finally { Directory.Delete(Paths.Root,true); }
        }
    }
}

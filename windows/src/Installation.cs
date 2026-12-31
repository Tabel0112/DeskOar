using System;
using System.IO;
using System.Reflection;
using System.Text;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.InteropServices;
using System.Linq;
using System.Security.Cryptography;

namespace DeskOar
{
    internal static class Installation
    {
        public static readonly string Source = Assembly.GetExecutingAssembly().Location;
        static Registration Config => new Registration(Paths.Config,Paths.Installed);
        static bool Here => String.Equals(Source,Paths.Installed,StringComparison.OrdinalIgnoreCase);
        static bool Linked(string path) => (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0;
        static bool NormalFile(string path) => File.Exists(path) && !Linked(Paths.Home) && !Linked(path);
        // 0.1.0–0.1.2 shared a path. Match each release only at its own install path.
        static readonly (string Path,long Size,string Hash)[] PreviousReleases = {
            (Paths.V100Installed,257536,"f81395d4cdc2436f1d2c0a24880d74345798dbb4fd222f82d8c399a372423647"),
            (Paths.V90Installed,215552,"6f4d279c9413e8cc32998ac56b510213bba50f1434552533eac47f087e902aff"),
            (Paths.V80Installed,178688,"1dc82094aaece63f5629bc82afd4dd4c320bb8bb879ec9275d63f39a317923b7"),
            (Paths.V71Installed,162816,"e7b10b59796de8d89013d2d0f8d7aa184d2f30804c4ac0173e8a4fcf48969c19"),
            (Paths.V70Installed,161792,"982962b8284ac3eff25514867b86b8d544fbacf234bc373595760f6048fc0c8c"),
            (Paths.V60Installed,153088,"cb37b85752ed858feee771830db48c69e022006bdab806762d79e5fe7d642d71"),
            (Paths.V31Installed,165888,"730ebbf903264129b47f959175dc1fd2748b89b308addd8b8cfe83bcf2682659"),
            (Paths.V30Installed,163840,"708a6008ad3d06377ac38a245051982ea2dda7f1269b73c416045a696444eee7"),
            (Paths.V20Installed,144384,"8936027066d0a494922bfa3ab5256c81bac039266804b7819074868b00c6e447"),
            (Paths.V17Installed,130048,"b0bcae11d8e16f4c453c3372a8df57b04472cf09092306569ce9091c32e4afdd"),
            (Paths.V16Installed,118272,"c852721797052ce17d0711f04c29ce3236b36a2f6e8db9f0594ec68c55352670"),
            (Paths.V15Installed,119296,"8b76a48cda505d5f0b022a2a36d46b886b6a816125088f6f39205fedfea29cfe"),
            (Paths.V14Installed,114176,"8621fa523f06ad0e6742d0142c9285c544a666755ba8b31e34e8ca7b106b7098"),
            (Paths.V13Installed,107008,"f4394dde8f47de540701c5ba0990e564cfa557f3bb1f1951d630f959e5f885c0"),
            (Paths.LegacyInstalled,104960,"2e5045d52d380530eaca03ddc6442585ea73eada79fa622e75800dda4d941bc8"),
            (Paths.LegacyInstalled,102912,"b36fa8abb7d9ef7510c0d896fd75ddd15ceafe078b75b0f2bed2c0cbe10fdbaf"),
            (Paths.LegacyInstalled,97792,"6037d60bcfcfb020df1ed9dd21ee25b88265b1f4fe7302376622b9d74fc679d8"),
        };
        // Older binaries can coexist. Only the registered executable may migrate.
        static string RegisteredPredecessor {
            get {
                var config=Config;
                return PreviousReleases.Select(r=>r.Path).Distinct(StringComparer.OrdinalIgnoreCase)
                    .FirstOrDefault(config.CanMigrate);
            }
        }
        static bool LegacyRegistration => RegisteredPredecessor!=null;

        // A verified copy may remain after an interrupted configuration change.
        // It is safe to reuse, but it is not yet the registered installation.
        public static bool HasCopy => NormalFile(Paths.Installed) && (Here ||
            (new FileInfo(Source).Length==new FileInfo(Paths.Installed).Length &&
            File.ReadAllBytes(Source).SequenceEqual(File.ReadAllBytes(Paths.Installed))));
        public static bool Installed => HasCopy && !LegacyRegistration && Config.Present();

        static bool PreviousVersion(string path)
        {
            var allowed=PreviousReleases.Where(r=>String.Equals(r.Path,path,StringComparison.OrdinalIgnoreCase));
            if (!allowed.Any() || !NormalFile(path)) return false;
            using (var file=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read))
            using (var hash=SHA256.Create()) {
                long size=file.Length;
                if (!allowed.Any(r=>r.Size==size)) return false;
                string digest=BitConverter.ToString(hash.ComputeHash(file)).Replace("-","");
                return allowed.Any(r=>r.Size==size && r.Hash.Equals(digest,StringComparison.OrdinalIgnoreCase));
            }
        }

        const string Retry="请完全退出 ChatGPT、Codex 和旧版 DeskOar 或 MacDesk，再重新打开安装包。";
        static IOException Failure(string stage,Exception e) =>
            new IOException(stage+"失败（0x"+e.HResult.ToString("X8")+"）。"+Retry,e);
        public static bool CanUpgrade {
            get {
                try { return PreviousVersion(RegisteredPredecessor); }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) {
                    throw Failure("检查旧版",e);
                }
            }
        }

        static bool EnsureCopy()
        {
            Directory.CreateDirectory(Paths.Home);
            if (Linked(Paths.Home)) throw new InvalidDataException("安装目录是链接，已停止。");
            if (HasCopy) return false;
            if (File.Exists(Paths.Installed) || Directory.Exists(Paths.Installed))
                throw new InvalidDataException("新版安装位置已有其他文件，已保留。");
            File.Copy(Source,Paths.Installed,false);
            if (!HasCopy) throw new InvalidDataException("未能验证新版文件，已停止。");
            var attrs=File.GetAttributes(Paths.Installed);
            if ((attrs&FileAttributes.ReadOnly)!=0)
                File.SetAttributes(Paths.Installed,attrs & ~FileAttributes.ReadOnly);
            return true;
        }

        public static string Upgrade(Action<bool> shortcut=null) => Upgrade(shortcut,Config.Migrate);
        // A handoff can only finish in the versioned installation and must
        // still match the predecessor the user chose to update.
        internal static string FinishUpdate(string previousVersion)
        {
            if (!Here) throw new InvalidDataException("请从已安装的控制台更新。");
            return Upgrade(null,Config.Migrate,Path.Combine(Paths.Home,"DeskOar-"+previousVersion+".exe"));
        }
        internal static string Upgrade(Action<bool> shortcut,Action<string> migrate,string expected=null)
        {
            string stage="检查旧版";
            string previous;
            try {
                previous=RegisteredPredecessor;
                if ((expected!=null && previous!=expected) || !PreviousVersion(previous))
                    throw new InvalidDataException("未找到支持的原版程序或原始托管配置，已停止升级。");
                stage="复制新版";
                EnsureCopy();
                stage="复查升级文件";
                if (!HasCopy || previous!=RegisteredPredecessor || !PreviousVersion(previous))
                    throw new InvalidDataException("程序或配置已变化，已停止升级。");
                // The old executable can remain open and read-only. Never share
                // its permit with this release, even if switching config fails.
                stage="暂停各版本";
                LocalGate.PauseAll();
                stage="安装 Dot 技能";
                DotSkill.Configure(()=>{
                    stage="更新 Codex 配置";
                    migrate(previous);
                });
                stage="验证新版";
                if (!Installed) throw new InvalidDataException("升级验证失败，已暂停。");
            } catch (InvalidDataException) { throw; }
            catch (Exception e) { throw Failure(stage,e); }
            try {
                if (shortcut!=null) shortcut(true);
                else if (Registration.IsMacDesk(previous)) {
                    Shortcut(true);
                    // Only retire this upgrade's verified old link once the new one exists.
                    UpdateLink(Paths.LegacyLink,false,previous);
                } else {
                    // DeskOar keeps the same shortcut name across releases.
                    UpdateLink(Paths.Link,true,previous);
                }
                return "已升级并启用。请重启 ChatGPT 或 Codex，新建对话。";
            } catch {
                return "已升级。快捷方式未更新，请用新版安装包打开控制台，勿用旧版快捷方式。";
            }
        }

        const string Description="开启、暂停或移除 DeskOar";
        const string LegacyDescription="开启、暂停或移除 MacDesk";
        internal static bool ManagedLink(string target,string arguments,string working,string description,string previous=null)
        {
            if (!String.IsNullOrEmpty(arguments) ||
                !String.Equals(working,Paths.Home,StringComparison.OrdinalIgnoreCase)) return false;
            bool macDesk=previous!=null && Registration.IsMacDesk(previous);
            if (description!=(macDesk ? LegacyDescription : Description)) return false;
            if (!macDesk && String.Equals(target,Paths.Installed,StringComparison.OrdinalIgnoreCase)) return true;
            return previous!=null && String.Equals(target,previous,StringComparison.OrdinalIgnoreCase) &&
                PreviousVersion(previous);
        }

        // Native Unicode shell links avoid relying on the optional Windows
        // Script Host. Unused methods preserve the IShellLinkW vtable order.
        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        class ShellLink { }
        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        [Guid("000214F9-0000-0000-C000-000000000046")]
        interface IShellLinkW {
            void GetPath([Out,MarshalAs(UnmanagedType.LPWStr)] StringBuilder text,int length,IntPtr data,uint flags);
            void GetIDList(out IntPtr id);
            void SetIDList(IntPtr id);
            void GetDescription([Out,MarshalAs(UnmanagedType.LPWStr)] StringBuilder text,int length);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string text);
            void GetWorkingDirectory([Out,MarshalAs(UnmanagedType.LPWStr)] StringBuilder text,int length);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string text);
            void GetArguments([Out,MarshalAs(UnmanagedType.LPWStr)] StringBuilder text,int length);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string text);
            void GetHotkey(out short key);
            void SetHotkey(short key);
            void GetShowCmd(out int command);
            void SetShowCmd(int command);
            void GetIconLocation([Out,MarshalAs(UnmanagedType.LPWStr)] StringBuilder path,int length,out int index);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path,int index);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path,uint reserved);
            void Resolve(IntPtr hwnd,uint flags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
        }
        static void Shortcut(bool add) => UpdateLink(Paths.Link,add,null);
        static void UpdateLink(string path,bool add,string previous)
        {
            if (!Path.IsPathRooted(path)) throw new IOException("无法定位桌面。");
            bool exists=File.Exists(path);
            if (!add && !exists) return;
            if (exists && Linked(path)) throw new IOException("快捷方式是链接。");
            var link=(IShellLinkW)new ShellLink();
            try {
                var file=(IPersistFile)link;
                if (exists) {
                    file.Load(path,0);
                    var target=new StringBuilder(32768);
                    var args=new StringBuilder(32768);
                    var work=new StringBuilder(32768);
                    var description=new StringBuilder(1024);
                    link.GetPath(target,target.Capacity,IntPtr.Zero,4); // SLGP_RAWPATH
                    link.GetArguments(args,args.Capacity);
                    link.GetWorkingDirectory(work,work.Capacity);
                    link.GetDescription(description,description.Capacity);
                    if (!ManagedLink(target.ToString(),args.ToString(),work.ToString(),description.ToString(),previous))
                        throw new IOException("已有同名快捷方式。");
                }
                if (!add) { File.Delete(path); return; }
                link.SetPath(Paths.Installed);
                link.SetArguments("");
                link.SetWorkingDirectory(Paths.Home);
                link.SetDescription(Description);
                file.Save(path,true);
                if (!File.Exists(path)) throw new IOException("未能创建快捷方式。");
            } finally { Marshal.FinalReleaseComObject(link); }
        }

        public static string Install(Action<bool> shortcut=null)
        {
            if (LegacyRegistration) throw new InvalidDataException("已检测到旧版。请使用升级功能。");
            Config.CheckInstall();
            bool copied=false;
            try {
                copied=EnsureCopy();
                DotSkill.Configure(()=>Config.Apply(true));
                if (!Installed) throw new IOException("未能验证安装，请检查配置文件。");
            } catch {
                if (copied) {
                    try { if (!LegacyRegistration && !Config.Present() && HasCopy) File.Delete(Paths.Installed); }
                    catch { /* Keep the verified copy available for retry. */ }
                }
                throw;
            }
            try { (shortcut ?? Shortcut)(true); return "已安装并启用。请重启 ChatGPT 桌面应用，新建 Codex 对话。"; }
            catch { return "已安装。桌面快捷方式未创建，可重新双击安装包打开控制台。"; }
        }

        public static string Remove(Action<bool> shortcut=null)
        {
            if (!HasCopy) throw new IOException("已安装的文件与当前版本不同，已保留。");
            // Even if the configuration is unreadable, revoke local control first.
            LocalGate.PauseAll();
            if (LegacyRegistration) throw new InvalidDataException("旧版配置仍在使用，已保留。请先完成升级。");
            using (var stop=Environment.OSVersion.Platform==PlatformID.Win32NT ? CliShutdown.Open() : null) {
                stop?.Set();
                if (!Here) {
                    // An idle CLI session can still have the installed image mapped.
                    // Keep registration intact if another client still holds it.
                    var clock=System.Diagnostics.Stopwatch.StartNew();
                    while (true) {
                        try {
                            using (File.Open(Paths.Installed,FileMode.Open,FileAccess.Read,FileShare.None)) { }
                            break;
                        } catch(IOException e) when (stop!=null && (e.HResult & 65535)==32 && clock.ElapsedMilliseconds<5000) {
                            System.Threading.Thread.Sleep(60);
                        }
                    }
                }
                return RemoveVerified(shortcut);
            }
        }

        static string RemoveVerified(Action<bool> shortcut)
        {
            Config.Apply(false);
            if (Config.Present()) throw new IOException("配置未移除，请退出 ChatGPT 后重试。");
            if (!HasCopy) throw new IOException("新版文件已变化，已保留。");
            if (Here) File.Move(Paths.Installed,Path.Combine(Path.GetTempPath(),
                "DeskOar-removed-"+Guid.NewGuid().ToString("N")+".exe"));
            else File.Delete(Paths.Installed);
            string result="已关闭控制并移除配置。请重启 ChatGPT。";
            try { if (!DotSkill.Remove()) result+=" 已保留改动过的 Dot 技能。"; }
            catch { result+=" Dot 技能未完全移除，请检查 .agents\\skills\\deskoar-dot。"; }
            try { (shortcut ?? Shortcut)(false); } catch { result+=" 桌面快捷方式未更改。"; }
            return result;
        }
    }
}

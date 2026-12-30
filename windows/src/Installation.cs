using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Linq;
using System.Security.Cryptography;

namespace MacDesk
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

        const string Retry="请完全退出 ChatGPT、Codex 和旧版 MacDesk，再重新打开安装包。";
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
        internal static string Upgrade(Action<bool> shortcut,Action<string> migrate)
        {
            string stage="检查旧版";
            try {
                string previous=RegisteredPredecessor;
                if (!PreviousVersion(previous))
                    throw new InvalidDataException("未找到支持的原版程序或原始 MacDesk 配置，已停止升级。");
                stage="复制新版";
                EnsureCopy();
                stage="复查升级文件";
                if (!HasCopy || previous!=RegisteredPredecessor || !PreviousVersion(previous))
                    throw new InvalidDataException("程序或配置已变化，已停止升级。");
                // The old executable can remain open and read-only. Never share
                // its permit with this release, even if switching config fails.
                stage="暂停各版本";
                LocalGate.PauseAll();
                stage="更新 Codex 配置";
                migrate(previous);
                stage="验证新版";
                if (!Installed) throw new InvalidDataException("升级验证失败，已暂停。");
            } catch (InvalidDataException) { throw; }
            catch (Exception e) { throw Failure(stage,e); }
            try {
                (shortcut ?? Shortcut)(true);
                return "已升级并启用。请重启 ChatGPT 或 Codex，新建对话。";
            } catch {
                return "已升级。快捷方式未更新，请用新版安装包打开控制台，勿用旧版快捷方式。";
            }
        }

        const string Description="开启、暂停或移除 MacDesk";
        internal static bool ManagedLink(string target,string arguments,string working,string description,bool add)
        {
            if (!String.IsNullOrEmpty(arguments) || description!=Description ||
                !String.Equals(working,Paths.Home,StringComparison.OrdinalIgnoreCase)) return false;
            return String.Equals(target,Paths.Installed,StringComparison.OrdinalIgnoreCase) ||
                (add && PreviousVersion(target));
        }

        static object Property(object obj,string name,BindingFlags flags,params object[] args) =>
            obj.GetType().InvokeMember(name,flags,null,obj,args);
        static void Shortcut(bool add)
        {
            string path=Paths.Link;
            if (!add && !File.Exists(path)) return;
            object shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true));
            try {
                if (File.Exists(path) && Linked(path)) throw new IOException("快捷方式是链接。");
                object link=Property(shell,"CreateShortcut",BindingFlags.InvokeMethod,path);
                try {
                    string Read(string key) => (string)Property(link,key,BindingFlags.GetProperty);
                    if (File.Exists(path) && !ManagedLink(Read("TargetPath"),Read("Arguments"),
                        Read("WorkingDirectory"),Read("Description"),add)) throw new IOException("已有同名快捷方式。");
                    if (!add) { File.Delete(path); return; }
                    Property(link,"TargetPath",BindingFlags.SetProperty,Paths.Installed);
                    Property(link,"Arguments",BindingFlags.SetProperty,"");
                    Property(link,"WorkingDirectory",BindingFlags.SetProperty,Paths.Home);
                    Property(link,"Description",BindingFlags.SetProperty,Description);
                    Property(link,"Save",BindingFlags.InvokeMethod);
                } finally { Marshal.FinalReleaseComObject(link); }
            } finally { Marshal.FinalReleaseComObject(shell); }
        }

        public static string Install(Action<bool> shortcut=null)
        {
            if (LegacyRegistration) throw new InvalidDataException("已检测到旧版。请使用升级功能。");
            bool copied=false;
            try {
                copied=EnsureCopy();
                Config.Apply(true);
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
            if (!Here) using (File.Open(Paths.Installed,FileMode.Open,FileAccess.Read,FileShare.None)) { }
            Config.Apply(false);
            if (Config.Present()) throw new IOException("配置未移除，请退出 ChatGPT 后重试。");
            if (!HasCopy) throw new IOException("新版文件已变化，已保留。");
            if (Here) File.Move(Paths.Installed,Path.Combine(Path.GetTempPath(),
                "MacDesk-removed-"+Guid.NewGuid().ToString("N")+".exe"));
            else File.Delete(Paths.Installed);
            try { (shortcut ?? Shortcut)(false); } catch { return "已移除服务，桌面快捷方式未更改。"; }
            return "已关闭控制并移除配置。请重启 ChatGPT 以刷新工具列表。";
        }
    }
}

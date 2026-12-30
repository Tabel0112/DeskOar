using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace DeskOar
{
    // Only our marked block may change. Never rewrite unrelated TOML via a serializer.
    internal sealed class Registration
    {
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        readonly string Begin, End, Server;
        public readonly string Config, Exe;
        public Registration(string file, string installedExe, bool legacy=false)
        {
            Config = file;
            Exe = installedExe;
            string label = legacy ? "MacDesk Windows (managed)" : "DeskOar Windows (managed)";
            Begin = "# >>> " + label;
            End = "# <<< " + label;
            Server = legacy ? "[mcp_servers.macdesk]" : "[mcp_servers.deskoar]";
        }

        string Command()
        {
            if (Regex.IsMatch(Exe, @"[\x00-\x1f\x7f]")) throw new InvalidDataException("安装路径包含无效字符。");
            string path = Exe.Replace("\\", "\\\\").Replace("\"", "\\\"");
            return "command = \""+path+"\"";
        }
        public string Block() => Begin + "\r\n" + Server + "\r\n" + Command() +
                   "\r\nargs = [\"--mcp\"]\r\nstartup_timeout_sec = 30\r\n" + End + "\r\n";

        static InvalidDataException Conflict() => new InvalidDataException(
            "检测到已有或改过的配置。为保留原设置，已停止。请检查 MCP 服务器 deskoar 和旧版 macdesk。");

        static void CheckConflicts(string other)
        {
            // Neither server name can appear outside the single validated block.
            string plain = other.Replace("\"","").Replace("'","").Replace("\ufeff","");
            // TOML basic quoted keys can spell ASCII letters using Unicode escapes.
            plain = Regex.Replace(plain, @"\\(?:u00|U000000)([0-7][0-9a-fA-F])",
                match => ((char)Convert.ToInt32(match.Groups[1].Value,16)).ToString());
            if (other.Contains("MacDesk Windows (managed)") || other.Contains("DeskOar Windows (managed)") ||
                Regex.IsMatch(plain, @"(?im)^\s*(?:\[{1,2}\s*)?mcp_servers\s*(?:=|\.\s*(?:macdesk|deskoar)\s*[.\]=])|^\s*(?:macdesk|deskoar)\s*[.=]"))
                throw Conflict();
        }

        // Keep an edited integer timeout verbatim. All other lines, especially
        // the executable and arguments, must still match this managed block.
        string MatchBlock(string original,int start)
        {
            string canonical=Block();
            const string timeout="startup_timeout_sec = ";
            int i=canonical.LastIndexOf(timeout,StringComparison.Ordinal)+timeout.Length;
            string prefix=canonical.Substring(0,i);
            string suffix=canonical.Substring(canonical.IndexOf("\r\n",i,StringComparison.Ordinal));
            if (original.IndexOf(prefix,start,StringComparison.Ordinal)!=start) {
                prefix=prefix.Replace("\r\n","\n");
                suffix=suffix.Replace("\r\n","\n");
                if (original.IndexOf(prefix,start,StringComparison.Ordinal)!=start) throw Conflict();
            }
            int offset=start+prefix.Length;
            int end=original.IndexOf(suffix,offset,StringComparison.Ordinal);
            // A final newline is optional only at EOF. Do not consume any
            // appended text on the same line as the closing marker.
            if (end<0) {
                suffix=suffix.TrimEnd('\r','\n');
                if (original.EndsWith(suffix,StringComparison.Ordinal)) end=original.Length-suffix.Length;
            }
            if (end<=offset || end-offset>10 ||
                !Regex.IsMatch(original.Substring(offset,end-offset),@"\A[1-9][0-9]*\z")) throw Conflict();
            return original.Substring(start,end+suffix.Length-start);
        }

        public string Edit(string original, bool install)
        {
            string block = Block();
            int start = original.IndexOf(Begin, StringComparison.Ordinal);
            if (start >= 0)
            {
                if (start > 0 && original[start-1] != '\n' && original[start-1] != '\ufeff') throw Conflict();
                string found = MatchBlock(original,start);
                string rest = original.Substring(start + found.Length);
                CheckConflicts(original.Substring(0,start)+rest);
                if (!Regex.IsMatch(rest, @"\A(?:[ \t]*(?:#[^\r\n]*)?\r?\n)*\s*(?:\[|(?:#[^\r\n]*)?\z)")) throw Conflict();
                if (install) return original;
                // We always inserted one separator line, even if config already ended in LF.
                int sep = start >= 2 && original.Substring(start-2,2) == "\r\n" ? 2 :
                          (start>0 && original[start-1]=='\n' ? 1 : 0);
                if (rest.Length > 0 && start > sep && original[start-sep-1] != '\n') sep=0;
                return original.Substring(0,start-sep) + rest;
            }
            if (original.Contains(End)) throw Conflict();
            if (!install) return original;
            CheckConflicts(original);
            return original + "\r\n" + block;
        }

        public bool Present()
        {
            if (!File.Exists(Config)) return false;
            var contents = Utf8.GetString(File.ReadAllBytes(Config));
            return Edit(contents,false) != contents;
        }

        // The shared install directory still contains "MacDesk" even for DeskOar.
        internal static bool IsMacDesk(string path) =>
            Path.GetFileName(path.Replace('\\','/')).StartsWith("MacDesk",StringComparison.OrdinalIgnoreCase);

        string SwitchCommand(string original, string legacyExe)
        {
            var legacy = new Registration(Config, legacyExe, legacy:IsMacDesk(legacyExe));
            string rest = legacy.Edit(original,false);
            if (rest == original) throw Conflict();
            int start=original.IndexOf(legacy.Begin,StringComparison.Ordinal);
            string before=legacy.MatchBlock(original,start);
            // Rebuild only the verified header and command. A user directory may
            // itself contain the old product name or even a TOML table name.
            string newline=before.Contains("\r\n") ? "\r\n" : "\n";
            string tail=before.Substring(before.IndexOf(newline+"args = ",StringComparison.Ordinal));
            string after=Begin+newline+Server+newline+Command()+tail.Replace(legacy.End,End);
            return original.Substring(0,start)+after+original.Substring(start+before.Length);
        }

        public bool CanMigrate(string legacyExe)
        {
            if (!File.Exists(Config) || (File.GetAttributes(Config)&FileAttributes.ReparsePoint) != 0) return false;
            var original = Utf8.GetString(File.ReadAllBytes(Config));
            var legacy = new Registration(Config,legacyExe,legacy:IsMacDesk(legacyExe));
            if (!original.Contains(legacy.Begin) || !original.Contains(legacy.Command())) return false;
            try { return SwitchCommand(original,legacyExe) != original; }
            catch (InvalidDataException) { return false; }
        }

        public void Migrate(string legacyExe) => Update(text=>SwitchCommand(text,legacyExe));

        // A changed DeskOar registration has the same markers as a current
        // installation. Reject it before copying, then validate again in Apply.
        public void CheckInstall()
        {
            if (File.Exists(Config)) Edit(Utf8.GetString(File.ReadAllBytes(Config)),true);
        }

        public void Apply(bool install)
        {
            if (!install && !File.Exists(Config)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(Config));
            Update(text=>Edit(text,install));
        }

        void Update(Func<string,string> transform)
        {
            if (File.Exists(Config) && (File.GetAttributes(Config)&FileAttributes.ReparsePoint) != 0)
                throw new IOException("配置文件是链接，已停止自动修改。");
            byte[] old = File.Exists(Config) ? File.ReadAllBytes(Config) : null;
            string initial = old == null ? "" : Utf8.GetString(old);
            string next = transform(initial);
            if (initial == next) return;
            var tmp = Config + ".deskoar-" + Guid.NewGuid().ToString("N") + ".tmp";
            bool created=false;
            try {
                using (var file = new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                    created=true;
                    var bytes = Utf8.GetBytes(next);
                    file.Write(bytes,0,bytes.Length);
                    file.Flush(true);
                }
                if (old == null) File.Move(tmp,Config);
                else {
                    if ((File.GetAttributes(Config)&FileAttributes.ReparsePoint) != 0 ||
                        !System.Linq.Enumerable.SequenceEqual(old,File.ReadAllBytes(Config)))
                        throw new IOException("检测到其他程序修改了设置，请退出 ChatGPT 后重试。");
                    string backup=tmp+".bak";
                    if (File.Exists(backup)) throw new IOException("配置备份名称冲突。");
                    try { File.Replace(tmp, Config, backup); }
                    catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) {
                        if (!File.Exists(Config) && File.Exists(backup)) {
                            try { File.Move(backup,Config); }
                            catch (Exception restore) {
                                throw new IOException("未能还原 Codex 配置，请保留配置目录中的 .bak 文件。",new AggregateException(error,restore));
                            }
                        }
                        throw;
                    }
                    if (!System.Linq.Enumerable.SequenceEqual(old,File.ReadAllBytes(backup)))
                        throw new InvalidDataException("升级期间配置发生变化，请保留配置目录内的 .bak 备份并核对设置。");
                    try { File.Delete(backup); }
                    catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) {
                        throw new InvalidDataException("配置已更新，旧配置备份未能清理。请点「重新检查」确认当前状态。",error);
                    }
                }
            }
            catch (Exception primary) {
                if (created && File.Exists(tmp)) {
                    try { File.Delete(tmp); }
                    catch (Exception cleanup) { primary.Data["cleanupHResult"]=cleanup.HResult; }
                }
                throw;
            }
        }
    }
}

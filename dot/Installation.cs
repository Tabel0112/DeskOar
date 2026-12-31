using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

[assembly: InternalsVisibleTo("DotTests")]

namespace DotKit
{
    internal static class Files
    {
        internal static byte[] Resource(string name)
        {
            using (var source = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            using (var buffer = new MemoryStream()) {
                if (source == null || source.Length == 0) throw new InvalidDataException("安装包不完整。");
                source.CopyTo(buffer);
                return buffer.ToArray();
            }
        }

        // Check every ancestor, including junctions and dangling links. Only a
        // missing entry counts as absent. Permission errors must surface.
        internal static bool Exists(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path))
                throw new IOException("找不到本机用户目录。");
            string full = Path.GetFullPath(path);
            string current = Path.GetPathRoot(full);
            if (current.StartsWith(@"\\", StringComparison.Ordinal))
                throw new IOException("请使用本机用户目录。");
            foreach (string part in full.Substring(current.Length).Split(Path.DirectorySeparatorChar)) {
                if (part.Length == 0) continue;
                current = Path.Combine(current, part);
                try {
                    if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidDataException("安装路径含有链接，已停止。");
                } catch (FileNotFoundException) { return false; }
                  catch (DirectoryNotFoundException) { return false; }
            }
            return true;
        }

        internal static void WriteNew(string path, byte[] data)
        {
            using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                file.Write(data, 0, data.Length);
        }

        internal static bool Matches(string path, byte[] data) =>
            Exists(path) && File.Exists(path) && new FileInfo(path).Length == data.Length &&
            File.ReadAllBytes(path).SequenceEqual(data);

        internal static string TemporaryFolder(string parent)
        {
            string path = Path.Combine(parent, ".deskoar-dot-" + Guid.NewGuid().ToString("N"));
            if (Exists(path)) throw new IOException("临时目录已被占用。");
            return path;
        }
    }

    internal sealed class Skill
    {
        readonly string parent, target;
        readonly byte[] skill = Files.Resource("SKILL.md"), metadata = Files.Resource("openai.yaml");
        readonly byte[] receipt = Encoding.ASCII.GetBytes("DeskOar Dot Setup 1\n");
        const string Marker = ".deskoar-dot.receipt";
        const string Conflict = "已有同名助手，或安装后文件已变动。已保留原文件，请先检查 .agents\\skills\\deskoar-dot。";

        internal Skill(string profile)
        {
            if (!Files.Exists(profile) || !Directory.Exists(profile)) throw new IOException("找不到用户目录。");
            parent = Path.Combine(profile, ".agents");
            target = Path.Combine(parent, "skills", "deskoar-dot");
        }

        void Validate(string dir)
        {
            string agents = Path.Combine(dir, "agents");
            if (!Files.Exists(dir) || !Directory.Exists(dir) || Directory.GetFileSystemEntries(dir).Length != 3 ||
                !Files.Exists(agents) || !Directory.Exists(agents) || Directory.GetFileSystemEntries(agents).Length != 1 ||
                !Files.Matches(Path.Combine(dir, "SKILL.md"), skill) ||
                !Files.Matches(Path.Combine(agents, "openai.yaml"), metadata) ||
                !Files.Matches(Path.Combine(dir, Marker), receipt))
                throw new InvalidDataException(Conflict);
        }

        void Populate(string dir)
        {
            string agents = Path.Combine(dir, "agents");
            Files.Exists(agents);
            Directory.CreateDirectory(agents);
            WriteMissing(Path.Combine(dir, Marker), receipt);
            WriteMissing(Path.Combine(agents, "openai.yaml"), metadata);
            WriteMissing(Path.Combine(dir, "SKILL.md"), skill);
            Validate(dir);
        }

        static void WriteMissing(string path, byte[] bytes)
        {
            if (!Files.Exists(path)) Files.WriteNew(path, bytes);
        }

        void Clean(string dir)
        {
            // Never recursively delete. Leave any unexpected or modified file alone.
            string agents = Path.Combine(dir, "agents");
            DeleteMatching(Path.Combine(dir, "SKILL.md"), skill);
            DeleteMatching(Path.Combine(agents, "openai.yaml"), metadata);
            if (Files.Exists(agents)) Directory.Delete(agents);
            DeleteMatching(Path.Combine(dir, Marker), receipt);
            if (Files.Exists(dir)) Directory.Delete(dir);
        }

        static void DeleteMatching(string file, byte[] bytes)
        {
            if (Files.Matches(file, bytes)) File.Delete(file);
        }

        internal bool Install()
        {
            if (Files.Exists(target)) {
                Validate(target);
                return false;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            string stage = Files.TemporaryFolder(parent);
            try {
                Populate(stage);
                Directory.Move(stage, target);
                return true;
            } catch {
                Clean(stage);
                throw;
            }
        }

        internal bool InstallAndOpen(Func<bool> open)
        {
            bool added = Install();
            try { return open(); }
            catch {
                if (added) Remove();
                throw;
            }
        }

        internal bool Remove()
        {
            if (!Files.Exists(target)) return false;
            Validate(target);
            string stage = Files.TemporaryFolder(parent);
            Directory.Move(target, stage);
            try {
                Validate(stage);
                Clean(stage);
                return true;
            } catch {
                try {
                    Populate(stage);
                    Directory.Move(stage, target);
                } catch {
                    throw new IOException("移除失败。请保留这个目录以便恢复：" + stage);
                }
                throw;
            }
        }
    }

    internal static class Panel
    {
        const string Hash = "f81395d4cdc2436f1d2c0a24880d74345798dbb4fd222f82d8c399a372423647";
        const string FileName = "DeskOar-0.10.0.exe";

        internal static void Verify(Stream source)
        {
            using (var sha = SHA256.Create()) {
                string digest = BitConverter.ToString(sha.ComputeHash(source)).Replace("-", "");
                if (!Hash.Equals(digest, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("控制台文件与原版不符，已停止。");
            }
        }

        // The managed config is read only. Never execute a path from config.toml.
        internal static bool Newer(string config)
        {
            if (!Files.Exists(config)) return false;
            bool managed = false;
            foreach (string line in File.ReadLines(config, new UTF8Encoding(false, true))) {
                if (line.Trim() == "# >>> DeskOar Windows (managed)") managed = true;
                if (line.Trim() == "# <<< DeskOar Windows (managed)") managed = false;
                if (!managed) continue;
                Match match = Regex.Match(line, @"DeskOar-(\d+\.\d+\.\d+)\.exe", RegexOptions.IgnoreCase);
                if (match.Success && Version.TryParse(match.Groups[1].Value, out var version) &&
                    version > new Version(0, 10, 0)) return true;
            }
            return false;
        }

        // Returns false only when a newer managed panel needs to be opened manually.
        internal static bool Open(string config, string local, string temp, Func<string, Process> start)
        {
            if (Newer(config)) return false;
            string file = Path.Combine(local, "Programs", "MacDesk", FileName);
            string scratch = null;
            Process child = null;
            try {
                if (!Files.Exists(file)) {
                    byte[] bytes = Files.Resource("panel.exe");
                    using (var source = new MemoryStream(bytes)) Verify(source);
                    scratch = Files.TemporaryFolder(temp);
                    file = Path.Combine(scratch, FileName);
                    Directory.CreateDirectory(scratch);
                    Files.WriteNew(file, bytes);
                }
                if (!Files.Exists(file)) throw new IOException("找不到控制台。");
                using (var source = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read)) {
                    Verify(source);
                    child = start(file);
                }
                return true;
            } finally {
                if (scratch == null) child?.Dispose();
                else if (child == null) Cleanup(file, scratch);
                else new Thread(() => {
                    try { using (child) child.WaitForExit(); }
                    catch (Exception) { return; }
                    Cleanup(file, scratch);
                }).Start();
            }
        }

        static void Cleanup(string path, string folder)
        {
            try {
                if (Files.Matches(path, Files.Resource("panel.exe"))) File.Delete(path);
                if (Files.Exists(folder)) Directory.Delete(folder);
            } catch (IOException) { } catch (UnauthorizedAccessException) { } catch (InvalidDataException) { }
        }
    }
}

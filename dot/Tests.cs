using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Linq;
using DotKit;

static class Tests
{
    [DllImport("libc")] static extern int symlink(string target, string link);
    static int checks;

    static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
        ++checks;
        Console.WriteLine("OK " + message);
    }

    static void Reject(Action operation, string message)
    {
        try { operation(); }
        catch (Exception ex) when (ex is IOException || ex is InvalidDataException) {
            Check(true, message);
            return;
        }
        throw new Exception("unexpected success: " + message);
    }

    static void Main(string[] args)
    {
        bool sample = args.SequenceEqual(new[] { "--sample" });
        string root = Path.GetFullPath("bin/" + (sample ? "test-profile" : Guid.NewGuid().ToString("N") + " 测试"));
        if (!sample && Files.Exists(root)) throw new Exception("temp collision");
        if (!Files.Exists(root)) Directory.CreateDirectory(root);
        if (sample) {
            Console.WriteLine(new Skill(root).Install() ? "Sample installed" : "Sample unchanged");
            return;
        }
        try {
            TestSkill(root);
            TestPanel(root);
            Console.WriteLine(checks + " checks passed");
        } finally { Directory.Delete(root, true); }
    }

    static void TestSkill(string root)
    {
        var skill = new Skill(root);
        string folder = Path.Combine(root, ".agents", "skills", "deskoar-dot");
        string md = Path.Combine(folder, "SKILL.md");
        string yaml = Path.Combine(folder, "agents", "openai.yaml");
        string extra = Path.Combine(folder, "notes.md");
        string marker = Path.Combine(folder, ".deskoar-dot.receipt");
        Check(!skill.Remove(), "absent");
        Reject(() => skill.InstallAndOpen(() => throw new IOException()), "launcher failure");
        Check(!Directory.Exists(folder), "rollback new installation");
        Check(skill.Install() && !skill.Install(), "idempotent install");
        Reject(() => skill.InstallAndOpen(() => throw new IOException()), "launcher failure on repeat");
        Check(Files.Matches(md, File.ReadAllBytes("deskoar-dot/SKILL.md")) &&
            Files.Matches(yaml, File.ReadAllBytes("deskoar-dot/agents/openai.yaml")), "exact payload preserved");
        Check(Files.Resource("prompt.txt").SequenceEqual(File.ReadAllBytes("prompt.txt")), "exact message");
        File.WriteAllText(extra, "private");
        Reject(() => skill.Remove(), "extra file");
        Check(File.ReadAllText(extra) == "private", "extra preserved");
        File.Delete(extra);
        var stamp = File.ReadAllBytes(marker);
        File.Delete(marker);
        Reject(() => skill.Remove(), "no ownership marker");
        File.WriteAllBytes(marker, stamp);
        File.WriteAllText(md, "custom");
        Reject(() => skill.Install(), "modified install");
        Reject(() => skill.Remove(), "modified removal");
        Check(File.ReadAllText(md) == "custom", "modified file preserved");
        File.WriteAllBytes(md, Files.Resource("SKILL.md"));
        if (Environment.OSVersion.Platform != PlatformID.Win32NT) {
            string other = Path.Combine(root, "other");
            File.Move(yaml, other);
            Check(symlink(other, yaml) == 0, "file link fixture");
            Reject(() => skill.Remove(), "linked metadata");
            File.Delete(yaml);
            File.Move(other, yaml);
        }
        Check(skill.Remove() && !Directory.Exists(folder), "clean removal");
        Directory.CreateDirectory(folder);
        Reject(() => skill.Install(), "empty existing folder");
        Directory.Delete(folder);
        if (Environment.OSVersion.Platform != PlatformID.Win32NT) {
            string p = Path.GetDirectoryName(folder);
            string other = Directory.CreateDirectory(Path.Combine(root, "other")).FullName;
            Directory.Delete(p);
            Check(symlink(other, p) == 0, "directory link fixture");
            Reject(() => skill.Install(), "linked ancestor");
            Check(Directory.GetFileSystemEntries(other).Length == 0, "link target untouched");
            File.Delete(p);
        }
    }

    static void TestPanel(string root)
    {
        byte[] panel = Files.Resource("panel.exe");
        DotKit.Panel.Verify(new MemoryStream(panel));
        Check(panel.SequenceEqual(File.ReadAllBytes("bin/DeskOar-Windows-0.10.0-Setup.exe")), "pinned original");
        string config = Path.Combine(root, "config.toml");
        string file = Path.Combine(root, "Programs", "MacDesk", "DeskOar-0.10.0.exe");
        string called = null;
        Func<bool> open = () => DotKit.Panel.Open(config, root, root, path => {
            Check(Files.Matches(path, panel), "verified at launch");
            called = path;
            return null;
        });
        Check(open() && called != null && called != file && !File.Exists(called), "temporary launch + cleanup");
        Directory.CreateDirectory(Path.GetDirectoryName(file));
        File.WriteAllText(file, "unknown");
        called = null;
        Reject(() => open(), "wrong hash blocked");
        Check(called == null && File.ReadAllText(file) == "unknown", "other executable untouched");
        File.WriteAllBytes(file, panel);
        string block = "# >>> DeskOar Windows (managed)\r\n[mcp_servers.deskoar]\r\ncommand = \"C:\\\\Programs\\\\MacDesk\\\\DeskOar-0.11.0.exe\"\r\n# <<< DeskOar Windows (managed)\r\n";
        File.WriteAllText(config, block);
        Check(!open() && called == null && File.ReadAllText(config) == block, "newer registration protected");
        File.WriteAllText(config, block.Replace("0.11.0", "0.9.0"));
        Check(open() && called == file && Files.Matches(file, panel), "select exact installed panel");
    }
}

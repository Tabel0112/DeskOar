using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace DeskOar
{
    // The user-scope skill belongs to the Windows profile, independent of CODEX_HOME.
    internal static class DotSkill
    {
        const string Conflict = @"已保留已有文件。请检查 .agents\skills\deskoar-dot。 Existing Dot skill or link preserved. Check that folder.";
        static readonly byte[] Receipt = Encoding.ASCII.GetBytes("DeskOar Windows 0.11.0\n");
        static readonly byte[] PreviewReceipt = Encoding.ASCII.GetBytes("DeskOar Dot Setup 1\n");
        static string Folder => Path.Combine(Paths.UserProfile,".agents","skills","deskoar-dot");
        static string Marker => Path.Combine(Folder,".deskoar-dot.receipt");
        internal static string Skill => Path.Combine(Folder,"SKILL.md");

        static byte[] Expected()
        {
            var utf8=new UTF8Encoding(false,true);
            using (var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("DeskOar.SKILL.md")) {
                if (stream==null || stream.Length==0 || !Path.IsPathRooted(Paths.Installed))
                    throw new InvalidDataException("无法读取 DeskOar 技能或安装位置。");
                using (var reader=new StreamReader(stream,utf8))
                    return utf8.GetBytes(reader.ReadToEnd().Replace("__DESKOAR_BIN__",Paths.Installed));
            }
        }

        // Inspect the entire chain before creating anything. File.Exists alone
        // hides access failures and dangling links. Never follow a junction.
        static bool Exists(string path)
        {
            if (!Path.IsPathRooted(Paths.UserProfile) || !Path.IsPathRooted(path) ||
                path.StartsWith(@"\\",StringComparison.Ordinal))
                throw new IOException("找不到本机用户目录。");
            string current=Path.GetPathRoot(path);
            foreach (string part in path.Substring(current.Length).Split(Path.DirectorySeparatorChar)) {
                if (part.Length==0) continue;
                current=Path.Combine(current,part);
                try {
                    if ((File.GetAttributes(current)&FileAttributes.ReparsePoint)!=0)
                        throw new InvalidDataException(Conflict);
                } catch(FileNotFoundException) { return false; }
                  catch(DirectoryNotFoundException) { return false; }
            }
            return true;
        }

        static bool Matches(string path,byte[] bytes) => Exists(path) && File.Exists(path) &&
            new FileInfo(path).Length==bytes.Length && File.ReadAllBytes(path).SequenceEqual(bytes);

        // The independent preview bundled the original skill and a receipt.
        // Its optional agents/openai.yaml belongs to that preview. Never edit it.
        static bool Preview(string path)
        {
            if (!Matches(Marker,PreviewReceipt) || !Exists(path) || !File.Exists(path) ||
                new FileInfo(path).Length!=3291) return false;
            using (var sha=SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(path))).Replace("-","")
                    .Equals("3caf2e21f03232afda1bf549f279d302becc741085fdab0e8d867f5bac2ea3e1",StringComparison.OrdinalIgnoreCase);
        }

        internal static void Verify()
        {
            if (!Matches(Skill,Expected())) throw new InvalidDataException(Conflict);
        }

        // Publish complete bytes before registration. If registration fails,
        // undo only this attempt and never overwrite a concurrent user edit.
        internal static void Configure(Action register=null)
        {
            byte[] bytes=Expected();
            bool hasMarker=Exists(Marker);
            if (Matches(Skill,bytes)) { register?.Invoke(); return; }
            bool preview=Preview(Skill);
            if (!preview) {
                bool foreign=hasMarker ? !Matches(Marker,Receipt) && !Matches(Marker,PreviewReceipt) :
                    Exists(Folder) && Directory.GetFileSystemEntries(Folder).Length!=0;
                if (Exists(Skill) || foreign) throw new InvalidDataException(Conflict);
            }
            Directory.CreateDirectory(Folder);
            string temp=Path.Combine(Folder,".setup-"+Guid.NewGuid().ToString("N"));
            string backup=temp+".bak";
            bool staged=false, marked=false, published=false;
            try {
                if (Exists(temp) || Exists(backup)) throw new InvalidDataException(Conflict);
                using (var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                    staged=true;
                    file.Write(bytes,0,bytes.Length);
                }
                if (!Exists(Marker)) {
                    using (var file=new FileStream(Marker,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                        marked=true;
                        file.Write(Receipt,0,Receipt.Length);
                    }
                }
                if (preview) {
                    if (!Preview(Skill)) throw new InvalidDataException(Conflict);
                    File.Replace(temp,Skill,backup);
                } else File.Move(temp,Skill);
                published=true;
                if (preview && !Preview(backup)) throw new InvalidDataException(Conflict);
                Verify();
                register?.Invoke();
            } catch {
                // A failed ReplaceFile can leave the original under the backup name.
                if (!published && preview && !Exists(Skill) && Preview(backup))
                    File.Move(backup,Skill);
                if (published && Matches(Skill,bytes)) {
                    if (preview && Exists(backup)) File.Replace(backup,Skill,null);
                    else if (!preview) File.Delete(Skill);
                }
                if (marked && Matches(Marker,Receipt)) File.Delete(Marker);
                throw;
            } finally {
                if (staged && !published && Exists(temp)) File.Delete(temp);
            }
            if (preview && Preview(backup)) File.Delete(backup);
        }

        // Uninstall must still revoke access and remove the service if the
        // user edited the skill. Only remove files matching the installer.
        internal static bool Remove()
        {
            if (!Exists(Folder)) return true;
            bool ours=Matches(Marker,Receipt);
            if (!ours && !Matches(Marker,PreviewReceipt)) return false;
            if (Exists(Skill)) {
                if (!Matches(Skill,Expected())) return false;
                File.Delete(Skill);
            }
            if (ours && Matches(Marker,Receipt)) File.Delete(Marker);
            if (Exists(Folder) && Directory.GetFileSystemEntries(Folder).Length==0) Directory.Delete(Folder);
            return true;
        }
    }
}

using System;
using System.IO;
using System.Text;
using DeskOar;
class ConfigTests
{
    static void Check(bool ok) { if(!ok) throw new Exception("failed"); }
    static void Reject(Action a) { try{ a(); } catch(InvalidDataException){ return; } throw new Exception("should reject"); }
    static void Main(string[] args) {
        string path=Path.GetFullPath(args[0]);
        Directory.CreateDirectory(path);
        var config=Path.Combine(path,"config.toml");
        if (File.Exists(config)) throw new Exception("use an empty directory");
        var r=new Registration(config,@"C:\Users\测试 Demo's\AppData\Local\Programs\MacDesk\DeskOar-0.11.0.exe");
        foreach(string start in new[]{"","\ufeffmodel = \"test\"\n", "# 中文\n[tools]\na=1", "[mcp_servers.mail]\r\ncommand = \"demo\"\r\n",
                                      "[mcp_servers.deskoar-dev]\ncommand = 'other'\n"}) {
            File.WriteAllBytes(config, new UTF8Encoding(false).GetBytes(start));
            r.Apply(true);
            string after=Encoding.UTF8.GetString(File.ReadAllBytes(config));
            Check(r.Present() && after.StartsWith(start) && after.Contains("测试 Demo's"));
            r.Apply(true);
            Check(after==Encoding.UTF8.GetString(File.ReadAllBytes(config)));
            r.Apply(false);r.Apply(false);
            Check(start==Encoding.UTF8.GetString(File.ReadAllBytes(config)));
            Check(r.Edit(after+"[later]\nx=4",false).EndsWith("[later]\nx=4"));
        }
        Reject(()=>r.Edit("[mcp_servers.macdesk]\ncommand='mine'",true));
        Reject(()=>r.Edit("[mcp_servers . 'macdesk' ]",true));
        Reject(()=>r.Edit(r.Block().Replace("--mcp","--other"),false));
        Reject(()=>r.Edit(r.Block()+"new_key=true",false));
        Reject(()=>r.Edit(r.Block()+r.Block(),true));
        var current=r;
        foreach (var duplicate in new[]{"[mcp_servers.deskoar]","[mcp_servers . 'deskoar' ]",
                                       "[mcp_servers.\"desko\\u0061r\"]","[\"mcp_serv\\U00000065rs\".macdesk]",
                                       "[mcp_servers.macdesk]","[mcp_servers]\ndeskoar.command = 'other'"}) {
            Reject(()=>r.Edit(duplicate,true));
            Reject(()=>r.Edit(duplicate+"\n"+r.Block(),true));
            Reject(()=>r.Edit(r.Block()+duplicate,false));
        }
        foreach (string legacy in new[]{"MacDesk.exe","MacDesk-0.1.3.exe","MacDesk-0.1.4.exe",
            "MacDesk-0.1.5.exe","MacDesk-0.1.6.exe","MacDesk-0.1.7.exe","MacDesk-0.2.0.exe","MacDesk-0.3.0.exe","MacDesk-0.3.1.exe","MacDesk-0.6.0.exe","MacDesk-0.7.0.exe","DeskOar-0.7.1.exe","DeskOar-0.8.0.exe","DeskOar-0.9.0.exe","DeskOar-0.10.0.exe"})
        foreach (var newline in new[]{"\r\n","\n"}) {
            bool macDesk=legacy.StartsWith("MacDesk",StringComparison.Ordinal);
            var previous=new Registration(config,r.Exe.Replace("DeskOar-0.11.0.exe",legacy),legacy:macDesk);
            var head="\ufeff# 中文\r\n[other]\r\nlegacy = 'MacDesk.exe'\r\n";
            var tail="# keep me\n[later]\nx = 3\n";
            var old=head+previous.Block().Replace("\r\n",newline)+tail;
            var expected=head+current.Block().Replace("\r\n",newline)+tail;
            File.WriteAllBytes(config,Encoding.UTF8.GetBytes(old));
            Check(current.CanMigrate(previous.Exe));
            current.Migrate(previous.Exe);
            Check(Encoding.UTF8.GetString(File.ReadAllBytes(config))==expected);
            Check(current.Present() && !current.CanMigrate(previous.Exe));
            Reject(()=>current.Migrate(previous.Exe));
            File.WriteAllBytes(config,Encoding.UTF8.GetBytes(old.Replace("timeout_sec = 30","timeout_sec = 60")));
            Check(current.CanMigrate(previous.Exe));
            current.Migrate(previous.Exe);
            Check(current.Present() && Encoding.UTF8.GetString(File.ReadAllBytes(config))==
                expected.Replace("timeout_sec = 30","timeout_sec = 60"));
            var trimmed=head+previous.Block().Replace("\r\n",newline).TrimEnd().Replace("timeout_sec = 30","timeout_sec = 60");
            foreach (var ending in new[]{"",newline+"# keep",newline+"\t# 备注"+newline+"# last"}) {
                var text=trimmed+ending;
                File.WriteAllBytes(config,Encoding.UTF8.GetBytes(text));
                Check(current.CanMigrate(previous.Exe));
                current.Migrate(previous.Exe);
                Check(current.Present() && Encoding.UTF8.GetString(File.ReadAllBytes(config))==
                    head+current.Block().Replace("\r\n",newline).TrimEnd().Replace("timeout_sec = 30","timeout_sec = 60")+ending);
                current.Apply(false);
                Check(Encoding.UTF8.GetString(File.ReadAllBytes(config)).EndsWith(ending.TrimStart('\r','\n')));
            }
            foreach (var bad in new[]{trimmed+"#append",trimmed+"x",trimmed+newline+"enabled = false",old+"[mcp_servers.macdesk]\ncommand = 'other'\n",
                                     old.Replace("timeout_sec = 30","timeout_sec = 60\nenabled = false"),
                                     old.Replace("timeout_sec = 30","timeout_sec = 60x"),
                                     old+"[mcp_servers.deskoar]\ncommand = 'other'\n",old+current.Block(),
                                     current.Block()+old,old.Replace(macDesk ? "mcp_servers.macdesk" : "mcp_servers.deskoar",
                                         macDesk ? "mcp_servers.deskoar" : "mcp_servers.macdesk"),
                                     old.Replace(macDesk ? "MacDesk Windows (managed)" : "DeskOar Windows (managed)",
                                         macDesk ? "DeskOar Windows (managed)" : "MacDesk Windows (managed)"),
                                     old.Replace("--mcp","--custom"),head,old+old}) {
                File.WriteAllBytes(config,Encoding.UTF8.GetBytes(old));
                Check(current.CanMigrate(previous.Exe));
                File.WriteAllBytes(config,Encoding.UTF8.GetBytes(bad));
                Check(!current.CanMigrate(previous.Exe));
                Reject(()=>current.Migrate(previous.Exe));
                Check(Encoding.UTF8.GetString(File.ReadAllBytes(config))==bad);
            }
        }
        Check(Directory.GetFiles(path).Length==1);
        Console.WriteLine("PASS legacy migration / BOM / CRLF and LF / changed registration / unrelated sections");
        Console.WriteLine("PASS registration / preserve bytes / reinstall / remove / conflict");
        Console.WriteLine(r.Block());
    }
}

using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Linq;

namespace DeskOar
{
    static class UpdateTests
    {
        static void Check(bool ok) { if (!ok) throw new Exception("Update assertion failed"); }
        static void Refuse(Action action) {
            try { action(); throw new Exception("Expected rejection"); }
            catch(InvalidDataException) {}
        }

        static void Main()
        {
            string root=Path.Combine(Path.GetTempPath(),"DeskOar 测试 "+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try {
                const string host="release-assets.githubusercontent.com/github-production-release-asset/42/file";
                Check(ReleaseUpdate.AllowedRedirect(new Uri("https://"+host+"?token=opaque")));
                foreach(string path in new[]{"http://"+host,"https://other.test/"+host,
                    "https://user@"+host,"https://release-assets.githubusercontent.com:444/github-production-release-asset/a",
                    "https://release-assets.githubusercontent.com.example/github-production-release-asset/a"})
                    Check(!ReleaseUpdate.AllowedRedirect(new Uri(path)));
                Refuse(()=>ReleaseUpdate.ReadLimited(new MemoryStream(new byte[33]),32));
                foreach (var bad in new[]{"0.09.0","0.10.0.0","0.9","0.10.0-beta","0.10.0 ","0.10.0/other"})
                    Check(!ReleaseUpdate.IsOlder(bad,"0.11.0"));
                var fixture=new ReleaseFixture();
                var dest=Path.Combine(root,"DeskOar-0.11.0.exe");
                int launches=0;
                Process Launch(ProcessStartInfo info) {
                    launches++;
                    Check(!info.UseShellExecute && info.FileName==dest && info.Arguments=="--update-from 0.10.0 zh");
                    Check(File.ReadAllBytes(dest).SequenceEqual(fixture.Setup));
                    return Process.GetCurrentProcess();
                }
                void Try(string metadata) {
                    byte[] Fetch(string url,int max) => url.StartsWith("https://api.github.com/") ?
                        Encoding.UTF8.GetBytes(metadata) : fixture.Read(url,max);
                    ReleaseUpdate.Start(root,"0.10.0",true,()=>true,Fetch,Launch);
                }
                foreach (string from in new[]{"0.11.0","0.12.0"}) {
                    int requests=0;
                    Check(ReleaseUpdate.Start(root,from,true,()=>true,(url,max)=>{
                        requests++;return fixture.Read(url,max);
                    },Launch)==null && requests==1);
                }
                string json=fixture.Metadata;
                foreach(var bad in new[]{json.Replace("false","true"),json.Replace("v0.11.0","v0.11.0-rc"),
                    json.Replace(fixture.Url,"https://example.invalid"),json.Replace("uploaded","pending"),
                    json.Replace("sha256:","sha512:"),json.Replace(fixture.Setup.Length.ToString(),"2147483647")})
                    Refuse(()=>Try(bad));
                Refuse(()=>ReleaseUpdate.Start(root,"0.10.0",true,()=>true,new ReleaseFixture(wrongLine:true).Read,Launch));
                Refuse(()=>ReleaseUpdate.Start(root,"0.10.0",true,()=>true,new ReleaseFixture("0.12.0").Read,Launch));
                Refuse(()=>ReleaseUpdate.Start(root,"0.10.0",true,()=>false,fixture.Read,Launch));
                fixture.Setup[0]^=1;
                Refuse(()=>Try(json));
                fixture.Setup[0]^=1;
                Check(launches==0 && Directory.GetFiles(root).Length==0);
                File.WriteAllText(dest,"foreign");
                Refuse(()=>Try(json));
                Check(launches==0 && File.ReadAllText(dest)=="foreign");
                File.Delete(dest);
                for(int i=0;i<2;i++)
                    using(var process=ReleaseUpdate.Start(root,"0.10.0",true,()=>true,fixture.Read,Launch))
                        Check(process!=null && launches==i+1 && Directory.GetFiles(root).Length==1);
                Console.WriteLine("PASS stable update checks, bounded reads, digest, version, staging, launch and retry");
            } finally { Directory.Delete(root,true); }
        }
    }
}

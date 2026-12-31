using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace DeskOar
{
    // The trust root is GitHub's HTTPS release service and the repository's
    // publishers. A matching hash is an integrity check, not a code signature.
    internal static class ReleaseUpdate
    {
        const string Latest="https://api.github.com/repos/Tabel0112/DeskOar/releases/latest";
        const string Downloads="https://github.com/Tabel0112/DeskOar/releases/download/";
        const int MaxMetadata=512*1024, MaxSetup=16*1024*1024;
        static void Require(bool ok)
        {
            if (!ok) throw new InvalidDataException("Invalid DeskOar release");
        }

        static bool Parse(string value,out Version parsed)
        {
            parsed=null;
            return value!=null && Version.TryParse(value,out parsed) && parsed.Build>=0 &&
                parsed.Revision==-1 && parsed.ToString(3)==value &&
                parsed.Major<65535 && parsed.Minor<65535 && parsed.Build<65535;
        }
        internal static bool IsOlder(string from,string to) =>
            Parse(from,out var before) && Parse(to,out var after) && before<after;

        internal static bool AllowedRedirect(Uri uri) => uri!=null && uri.IsAbsoluteUri &&
            uri.Scheme=="https" && uri.IsDefaultPort && uri.UserInfo=="" && uri.Fragment=="" &&
            uri.Host=="release-assets.githubusercontent.com" &&
            uri.AbsolutePath.StartsWith("/github-production-release-asset/",StringComparison.Ordinal);

        static byte[] Fetch(string url,int max)
        {
            // Standalone Roslyn builds can inherit legacy TLS defaults.
            // The panel has its own process, separate from --mcp.
            ServicePointManager.SecurityProtocol=SecurityProtocolType.SystemDefault;
            var uri=new Uri(url);
            for(int hop=0;hop<=1;hop++) {
                var request=(HttpWebRequest)WebRequest.Create(uri);
                request.UserAgent="DeskOar-Windows-Update";
                request.AllowAutoRedirect=false;
                request.Timeout=request.ReadWriteTimeout=12000;
                request.CachePolicy=new System.Net.Cache.RequestCachePolicy(System.Net.Cache.RequestCacheLevel.NoCacheNoStore);
                using (var timeout=new Timer(_=>request.Abort(),null,20000,Timeout.Infinite))
                using (var response=(HttpWebResponse)request.GetResponse()) {
                    if (hop==0 && url!=Latest && response.StatusCode==HttpStatusCode.Found) {
                        Require(Uri.TryCreate(response.Headers["Location"],UriKind.Absolute,out uri) && AllowedRedirect(uri));
                        continue;
                    }
                    Require(response.StatusCode==HttpStatusCode.OK && response.ContentLength<=max);
                    using (var stream=response.GetResponseStream())
                        return ReadLimited(stream,max);
                }
            }
            throw new InvalidDataException();
        }

        internal static byte[] ReadLimited(Stream input,int max)
        {
            using (var output=new MemoryStream()) {
                var buffer=new byte[16384];
                int count;
                while ((count=input.Read(buffer,0,buffer.Length))>0) {
                    Require(output.Length+count<=max);
                    output.Write(buffer,0,count);
                }
                return output.ToArray();
            }
        }

        static string Digest(Stream stream)
        {
            using (var sha=SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","").ToLowerInvariant();
        }

        static byte[] Asset(object[] assets,string tag,string name,int max,Func<string,int,byte[]> fetch)
        {
            var matches=assets.Cast<Map>().Where(a=>(string)a["name"]==name).ToArray();
            Require(matches.Length==1);
            var asset=matches[0];
            var url=Downloads+tag+"/"+name;
            int size=(int)asset["size"];
            Require((string)asset["browser_download_url"]==url && (string)asset["state"]=="uploaded" &&
                size>0 && size<=max && Regex.IsMatch((string)asset["digest"],@"\Asha256:[0-9a-f]{64}\z"));
            var bytes=fetch(url,size);
            Require(bytes.Length==size && (string)asset["digest"]=="sha256:"+Digest(new MemoryStream(bytes)));
            return bytes;
        }

        internal static Process Start(string home,string current,bool chinese,Func<bool> stillInstalled,
            Func<string,int,byte[]> fetch=null,Func<ProcessStartInfo,Process> launch=null)
        {
            fetch=fetch ?? Fetch;
            var utf8=new UTF8Encoding(false,true);
            var json=new JavaScriptSerializer { MaxJsonLength=MaxMetadata,RecursionLimit=32 };
            var release=(Map)json.DeserializeObject(utf8.GetString(fetch(Latest,MaxMetadata)));
            var tag=(string)release["tag_name"];
            Require(!(bool)release["draft"] && !(bool)release["prerelease"] &&
                tag.StartsWith("v",StringComparison.Ordinal));
            var version=tag.Substring(1);
            Require(Parse(version,out var target) && Parse(current,out _));
            if (!IsOlder(current,version)) return null;
            var assets=(object[])release["assets"];
            var name="DeskOar-Windows-"+version+"-Setup.exe";
            var checksum=utf8.GetString(Asset(assets,tag,"SHA256SUMS.txt",4096,fetch));
            var bytes=Asset(assets,tag,name,MaxSetup,fetch);
            string digest=Digest(new MemoryStream(bytes));
            Require(checksum==digest+"  "+name+"\n" || checksum==digest+"  "+name+"\r\n");
            Require(stillInstalled() && (File.GetAttributes(home)&FileAttributes.ReparsePoint)==0);

            // Publish a verified copy atomically. Never replace an existing
            // file. Interrupted migrations may have left an identical copy.
            var path=Path.Combine(home,"DeskOar-"+version+".exe");
            if (!File.Exists(path)) {
                var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
                bool created=false;
                try {
                    using (var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                        created=true;
                        output.Write(bytes,0,bytes.Length);
                        output.Flush(true);
                    }
                    Verify(temp,bytes.Length,digest,target);
                    File.Move(temp,path);
                    created=false;
                } finally { if (created) File.Delete(temp); }
            }
            // Keep the validated image read-locked across CreateProcess.
            using (var locked=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read)) {
                Verify(path,bytes.Length,digest,target);
                var info=new ProcessStartInfo(path,"--update-from "+current+(chinese ? " zh" : " en")) {
                    UseShellExecute=false,WorkingDirectory=home
                };
                return (launch ?? Process.Start)(info) ?? throw new IOException("Update launch failed");
            }
        }

        static void Verify(string path,int size,string digest,Version target)
        {
            Require((File.GetAttributes(path)&FileAttributes.ReparsePoint)==0);
            using (var file=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read))
                Require(file.Length==size && Digest(file)==digest);
            var assembly=AssemblyName.GetAssemblyName(path);
            var version=new Version(target.Major,target.Minor,target.Build,0);
            Require(assembly.Name=="DeskOar-Setup" && assembly.Version==version &&
                FileVersionInfo.GetVersionInfo(path).FileVersion==version.ToString());
        }
    }
}

using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace DeskOar
{
    // Offline copy of the public release shape. Exercise the same parser,
    // copy verification and process arguments used by the panel.
    internal sealed class ReleaseFixture
    {
        internal readonly string Name,Url,Checksums,Metadata;
        internal readonly byte[] Setup,Checksum;

        static string Hash(byte[] bytes)
        {
            using (var sha=SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();
        }
        internal ReleaseFixture(string version="0.11.0",bool wrongLine=false)
        {
            Setup=File.ReadAllBytes("build/DeskOar-Setup.exe");
            Name="DeskOar-Windows-"+version+"-Setup.exe";
            string prefix="https://github.com/Tabel0112/DeskOar/releases/download/v"+version+"/";
            Url=prefix+Name;
            Checksums=prefix+"SHA256SUMS.txt";
            Checksum=Encoding.UTF8.GetBytes(Hash(Setup)+"  "+(wrongLine ? "other.exe" : Name)+"\n");
            object Asset(string name,byte[] bytes) => new {
                name, state="uploaded", browser_download_url=prefix+name, size=bytes.Length, digest="sha256:"+Hash(bytes)
            };
            Metadata=new JavaScriptSerializer().Serialize(new {
                tag_name="v"+version,draft=false,prerelease=false,
                assets=new[]{Asset(Name,Setup),Asset("SHA256SUMS.txt",Checksum)}
            });
        }

        internal byte[] Read(string url,int max)
        {
            if (url=="https://api.github.com/repos/Tabel0112/DeskOar/releases/latest")
                return Encoding.UTF8.GetBytes(Metadata);
            if (url==Url) return Setup;
            if (url==Checksums) return Checksum;
            throw new Exception("Unexpected URL");
        }
    }
}

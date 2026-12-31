using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace DeskOar
{
    internal static class Cli
    {
        internal const int InputLimit=1024*1024;
        internal static readonly UTF8Encoding Utf8=new UTF8Encoding(false,true);
        internal static readonly string Closed=Json.Encode(new Map { ["closed"]=true });

        static bool ValidSession(string name) => Regex.IsMatch(name,@"\A[A-Za-z0-9_-]{1,32}\z");
        static DeskError Usage() => new DeskError("INVALID_ARGUMENT",
            "Use --cli [--session NAME] list | schema TOOL | TOOL [JSON or -] | close. NAME must match [A-Za-z0-9_-]{1,32}.");

        static string ReadInput()
        {
            using (var stream=Console.OpenStandardInput()) {
                byte[] bytes=new byte[InputLimit+1];
                int size=0, count;
                while ((count=stream.Read(bytes,size,bytes.Length-size))>0) {
                    size+=count;
                    if (size>InputLimit) throw new DeskError("INVALID_ARGUMENT","Input exceeds 1 MiB.");
                }
                return Utf8.GetString(bytes,0,size);
            }
        }

        internal static Map Arguments(string json)
        {
            if (json.Length>0 && json[0]=='\uFEFF') json=json.Substring(1);
            try {
                if (Json.Decode(json,InputLimit+2) is Map args) return args;
            } catch (Exception) { }
            throw new DeskError("INVALID_ARGUMENT","Supply one UTF-8 JSON object.");
        }

        static string Invoke(string[] argv,out bool failed)
        {
            failed=false;
            int index=1;
            string session="default";
            if (argv.Length>index && argv[index]=="--session") {
                if (argv.Length<4 || !ValidSession(argv[2])) throw Usage();
                session=argv[2];
                index=3;
            }
            if (index>=argv.Length) throw Usage();
            string name=argv[index++];
            int remaining=argv.Length-index;
            var registry=new Protocol(new LocalGate());
            if (name=="list" && remaining==0) return Json.Encode(registry.ToolNames);
            if (name=="schema" && remaining==1) return Json.Encode(registry.Schema(argv[index]));
            if (name=="list" || name=="schema" || remaining>1 || (name=="close" && remaining!=0)) throw Usage();

            string json="{}";
            if (name!="close") {
                registry.Schema(name);
                if (remaining==1) json=argv[index]=="-" ? ReadInput() : argv[index];
                if (Utf8.GetByteCount(json)>InputLimit) throw new DeskError("INVALID_ARGUMENT","Input exceeds 1 MiB.");
                Arguments(json); // reject malformed input before starting a session
            }
            if (Environment.OSVersion.Platform!=PlatformID.Win32NT)
                throw new DeskError("UNAVAILABLE","Windows is required for CLI sessions.");
            return new CliSession(session).Call(name,json,out failed);
        }

        internal static string Error(string code,string message,string outcome="failed") =>
            Json.Encode(new Map { ["code"]=code, ["message"]=message, ["outcome"]=outcome });

        internal static int Run(string[] argv)
        {
            bool failed;
            string result;
            try { result=Invoke(argv,out failed); }
            catch (DeskError e) { failed=true; result=Error(e.Code,e.Message,e.Outcome); }
            catch (Exception e) when (e is EncoderFallbackException || e is DecoderFallbackException) {
                failed=true; result=Error("INVALID_ARGUMENT","Use valid UTF-8.");
            }
            catch (Exception) { failed=true; result=Error("UNAVAILABLE","Could not open the local DeskOar session."); }
            try {
                byte[] data=Utf8.GetBytes(result+"\n");
                using (var output=Console.OpenStandardOutput()) output.Write(data,0,data.Length);
            } catch (Exception) { return 1; }
            return failed ? 1 : 0;
        }

        internal static int Serve(string session)
        {
            if (!ValidSession(session) || Environment.OSVersion.Platform!=PlatformID.Win32NT) return 2;
            try { return new CliSession(session).Listen(); }
            catch (Exception) { return 1; }
        }
    }
}

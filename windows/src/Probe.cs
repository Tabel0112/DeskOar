using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

using Map=System.Collections.Generic.Dictionary<string,object>;

namespace DeskOar
{
    // Talk to the actual installed EXE over a pipe. Only the owner's private
    // throwaway window can be written to. No mouse or keyboard events.
    internal sealed class Probe
    {
        internal const int ToolCount=20;
        public const string Sample="DeskOar 中文测试";
        readonly Process process;
        readonly StreamWriter input;
        int seq;
        Probe(Process process)
        {
            this.process=process;
            // Windows may use an ANSI code page for the default stdin writer.
            input=new StreamWriter(process.StandardInput.BaseStream,new UTF8Encoding(false)) {AutoFlush=true,NewLine="\n"};
        }
        Map Request(string method,object parameters,int timeout=9000)
        {
            string msg=Json.Encode(new {jsonrpc="2.0",id=++seq,method,@params=parameters});
            input.WriteLine(msg);
            var pending=process.StandardOutput.ReadLineAsync();
            if(!pending.Wait(timeout)) throw new TimeoutException("本机服务未在限定时间内返回。");
            string line=pending.Result;
            if(String.IsNullOrEmpty(line)) throw new IOException("未收到服务响应。");
            var response=(Map)Json.Decode(line);
            if (!response.ContainsKey("result")) {
                string code=response.TryGetValue("error",out object error) && error is Map details &&
                    details.TryGetValue("code",out object number) && number is int ? number.ToString() : "unknown";
                throw new IOException("未收到有效工具结果。("+method+", "+code+")");
            }
            if (!response.TryGetValue("id",out object id) || !Equals(id,seq))
                throw new IOException("服务响应序号不匹配。("+method+")");
            return (Map)response["result"];
        }
        Map Call(string name,object args,string step)
        {
            try {
                var result=Request("tools/call",new {name,arguments=args},name=="desk_focus" ? 22000 : 9000);
                var state=(Map)result["structuredContent"];
                if((bool)result["isError"]) throw new IOException((string)state["code"]);
                return state;
            } catch(Exception e) when (e is IOException || e is TimeoutException) {
                throw new IOException(step+"失败："+e.Message,e);
            }
        }
        void Run(int pid,string title,string fieldLabel)
        {
            Request("initialize",new {protocolVersion="2025-11-25",capabilities=new {},clientInfo=new {name="DeskOar",version=Protocol.Version}});
            input.WriteLine("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}");
            if(((IEnumerable)Request("tools/list",new {})["tools"]).Cast<object>().Count()!=ToolCount)
                throw new IOException("工具列表不完整。");
            var status=Call("status",new {},"检查本机授权");
            if (!Equals(status["version"],Protocol.Version)) throw new IOException("服务版本不匹配。");
            if (!Equals(status["paused"],false) || !Equals(status["localAccess"],"enabled"))
                throw new IOException("服务未确认本机授权。");
            if (title==null) return; // Automatic installation check never calls the desktop.
            var windows=(IEnumerable)Call("desk_windows",new {pid},"查找自检窗口")["windows"];
            var target=windows.Cast<Map>().SingleOrDefault(x=>(string)x["title"]==title);
            if(target==null) throw new IOException("未找到自检窗口。");
            var window=(string)target["id"];
            var focused=Call("desk_focus",new {window},"聚焦自检窗口");
            if(!(bool)focused["focused"] || (string)focused["window"]!=window)
                throw new IOException("自检窗口未获得焦点。");
            var search=Call("desk_search",new {window,query=Sample,waitMs=0},"写入中文并触发搜索");
            if (!search.TryGetValue("accepted",out var accepted) || !Equals(accepted,true))
                throw new IOException("服务未接受临时窗口的搜索请求。");
            if (!search.TryGetValue("valueWritten",out var written) || !Equals(written,true))
                throw new IOException("服务未确认已向空搜索框写入中文。");
            if (!search.TryGetValue("resultsVerified",out var verified) || !Equals(verified,false))
                throw new IOException("搜索结果验证状态异常。临时窗口只验证提交。");
            var result=Call("desk_inspect",new {window},"读回搜索框");
            if(!((IEnumerable)result["controls"]).Cast<Map>().Any(x=>(string)x["role"]=="Edit" &&
                (string)x["label"]==fieldLabel && (bool)x["visible"] && !(bool)x["secure"] &&
                x.ContainsKey("value") && Sample.Equals(x["value"]))) throw new IOException("未从搜索框读回中文测试文字。");
        }
        // list is stateless. Do not open a CLI session or interact with any apps.
        static void CheckCli()
        {
            var info=new ProcessStartInfo(Paths.Installed,"--cli list") {
                CreateNoWindow=true,UseShellExecute=false,RedirectStandardOutput=true,
                StandardOutputEncoding=new UTF8Encoding(false) };
            using (var child=Process.Start(info)) {
                var output=child.StandardOutput.ReadToEndAsync();
                if (!child.WaitForExit(9000)) {
                    child.Kill();
                    throw new TimeoutException("CLI 检查超时。");
                }
                if (child.ExitCode!=0 || !output.Wait(1200) || !(Json.Decode(output.Result) is IEnumerable list) ||
                    !list.Cast<string>().OrderBy(x=>x).SequenceEqual(new Protocol(new LocalGate()).ToolNames.OrderBy(x=>x)))
                    throw new IOException("CLI 工具列表不完整。");
            }
        }
        internal static void VerifyAccess() => Check(0,null,null);
        internal static void Check(int pid,string title,string fieldLabel)
        {
            DotSkill.Verify();
            CheckCli();
            var info=new ProcessStartInfo(Paths.Installed,"--mcp") {
                CreateNoWindow=true,UseShellExecute=false,RedirectStandardInput=true,RedirectStandardOutput=true,
                StandardOutputEncoding=new UTF8Encoding(false) };
            using(var p=Process.Start(info)) {
                try { new Probe(p).Run(pid,title,fieldLabel); }
                finally {
                    try { p.StandardInput.Close(); } catch(IOException) {}
                    if(!p.WaitForExit(1200)) p.Kill();
                }
            }
        }
    }
}

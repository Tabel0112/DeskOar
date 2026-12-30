using System;
using System.Threading;
using DeskOar;

class SearchTests
{
    static void Check(bool condition) { if (!condition) throw new Exception("Assertion failed"); }

    sealed class Form
    {
        public string value="", events="";
        public readonly CancellationTokenSource stop=new CancellationTokenSource();
        public Action beforeWrite, afterWrite, beforeInvoke, afterInvoke;
        public bool Run(string query="星空",string previous=null)
        {
            string inspected=value;
            return SearchPolicy.Run(inspected,query,(expected,submit)=>{
                events+=submit ? "R" : "C";
                if (submit) beforeInvoke?.Invoke(); else beforeWrite?.Invoke();
                if (value!=expected) throw new DeskError("FIELD_CHANGED","Input changed");
                if (submit) return () => { events+="I"; afterInvoke?.Invoke(); };
                return () => { events+="W"; value=query; afterWrite?.Invoke(); };
            },stop.Token,previous);
        }
        public void Fails(string code,string outcome,string sequence,string previous=null)
        {
            try { Run(previous:previous); throw new Exception("Expected failure "+code); }
            catch (DeskError e) {
                Check(e.Code==code && e.Outcome==outcome && events==sequence && !e.Message.Contains("secret"));
            }
        }
    }

    static void Main()
    {
        foreach (string label in new[]{"Search"," SEARCH ","搜索","搜索一下","搜一下","查找","Find","Submit search"})
            Check(SearchPolicy.Button(label));
        foreach (string label in new[]{null,"","Pay","Delete search history","搜索并发送","查找并替换","Search\0"})
            Check(!SearchPolicy.Button(label));
        Check(SearchPolicy.Field("搜索框") && SearchPolicy.Field("Submit search"));
        Check(!SearchPolicy.Field("") && !SearchPolicy.Field("Address and search bar") && !SearchPolicy.Field("Password"));

        Check(SearchPolicy.Field("请输入搜索内容") && SearchPolicy.Field("Enter keywords"));
        Check(SearchPolicy.Button("Submit search") && !SearchPolicy.Button("Search and send"));
        string wide=String.Concat(System.Linq.Enumerable.Repeat("🔍",256));
        Check(SearchPolicy.CanReplace(wide) && !SearchPolicy.CanReplace(wide+"a"));
        foreach (string prior in new[]{""," ","https://example.org/?q=x","ftp://example.org","one\ntwo","one\u2028two","\udabc"}) {
            var bad=new Form { value=prior };
            bad.Fails("FIELD_CHANGED","failed","",prior);
        }
        var refine=new Form { value="旧搜索词" };
        Check(refine.Run(previous:"旧搜索词") && refine.events=="CWRI" && refine.value=="星空");
        foreach (string prior in new[]{"旧搜索词","旧搜索词 ","星空",""}) {
            var mismatch=new Form { value=prior };
            mismatch.Fails("FIELD_CHANGED","failed","","不同的词");
        }
        var changedPrior=new Form { value="旧搜索词" };
        changedPrior.beforeWrite=()=>changedPrior.value="user draft";
        changedPrior.Fails("FIELD_CHANGED","failed","C","旧搜索词");
        Check(changedPrior.value=="user draft");

        var ok=new Form();
        Check(ok.Run() && ok.events=="CWRI" && ok.value=="星空");
        var same=new Form { value="星空" };
        Check(!same.Run() && same.events=="RI");
        foreach (string existing in new[]{"draft"," ","星空 "}) {
            var form=new Form { value=existing };
            form.Fails("FIELD_NOT_EMPTY","failed","");
            Check(form.value==existing);
        }
        var changed=new Form();
        changed.beforeWrite=()=>changed.value="draft";
        changed.Fails("FIELD_CHANGED","failed","C");
        var changedAfter=new Form();
        changedAfter.afterWrite=()=>changedAfter.value="星";
        changedAfter.Fails("SEARCH_PARTIAL","partial","CWR");
        Check(changedAfter.value=="星");
        var stale=new Form { beforeInvoke=()=>throw new DeskError("TARGET_CHANGED","stale") };
        stale.Fails("SEARCH_PARTIAL","partial","CWR");
        var paused=new Form { beforeWrite=()=>throw new DeskError("PAUSED","revoked") };
        paused.Fails("PAUSED","failed","C");
        var cancelled=new Form();
        cancelled.beforeWrite=cancelled.stop.Cancel;
        try { cancelled.Run(); throw new Exception("missed cancellation"); }
        catch(OperationCanceledException) { Check(cancelled.events=="C"); }
        var cancelledAfter=new Form();
        cancelledAfter.afterWrite=cancelledAfter.stop.Cancel;
        cancelledAfter.Fails("SEARCH_PARTIAL","partial","CW");
        var duringRead=new Form();
        duringRead.beforeInvoke=duringRead.stop.Cancel;
        duringRead.Fails("SEARCH_PARTIAL","partial","CWR");
        var uncertainWrite=new Form { afterWrite=()=>throw new Exception("secret") };
        uncertainWrite.Fails("SEARCH_WRITE_UNKNOWN","unknown","CW");
        var uncertainInvoke=new Form { afterInvoke=()=>throw new Exception("secret") };
        uncertainInvoke.Fails("SEARCH_INVOKE_UNKNOWN","unknown","CWRI");
        Console.WriteLine("PASS search policy: exact labels, write/read/invoke order, exact replacement, existing input, stale state, cancellation, uncertain dispatch");
    }
}

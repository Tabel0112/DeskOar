using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Windows.Automation;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace DeskOar
{
    internal sealed partial class WindowsDesktop
    {
        static bool Matches(Map view,string needle)
        {
            bool Contains(string label) => label.IndexOf(needle,StringComparison.OrdinalIgnoreCase)>=0;
            if (view.TryGetValue("text",out object text) || view.TryGetValue("rows",out text))
                return ((IEnumerable<string>)text).Any(Contains);
            return ((IEnumerable<Map>)view["controls"]).Any(row=>
                (!row.ContainsKey("visible") || (bool)row["visible"]) &&
                (!row.ContainsKey("secure") || !(bool)row["secure"]) && Contains((string)row["label"]));
        }

        // Space polls from start to start. Preserve the last complete view
        // when another traversal of the same cost would exceed the budget.
        static bool NextPoll(Stopwatch clock,long started,int pass,int budget,CancellationToken cancel)
        {
            long now=clock.ElapsedMilliseconds;
            long cost=now-started;
            long interval=Math.Min(400,80+80*pass);
            // Use the tail of a short wait for one last scan even when a
            // full polling interval would overshoot it. The 65 ms floor
            // allows for timer jitter on cheap inspections.
            long available=budget-now-Math.Max(65,cost);
            if (available<=0) return false;
            int delay=(int)Math.Min(available,Math.Max(0,interval-cost));
            if (delay>0) cancel.WaitHandle.WaitOne(delay);
            cancel.ThrowIfCancellationRequested();
            return clock.ElapsedMilliseconds+cost<=budget;
        }

        // Retry reads only. waitMs bounds polling, not an individual synchronous UIA request.
        Map Observe(Window w,Map request,CancellationToken cancel,Action<Snapshot> check=null)
        {
            var clock=Stopwatch.StartNew();
            string needle=request.TryGetValue("waitFor",out object value) ? (string)value : null;
            int budget=request.TryGetValue("waitMs",out value) ? (int)value : needle!=null ? 1400 : 0;
            if (needle==null && budget>0) cancel.WaitHandle.WaitOne(budget);
            bool retriedProvider=false;
            for (int pass=0; ; pass++) {
                long started=clock.ElapsedMilliseconds;
                CheckPermission(cancel);
                latest=null;
                Map view;
                Snapshot observed;
                try {
                    view=Inspect(w,request,cancel,out observed);
                } catch (Exception ex) when (needle!=null && !retriedProvider &&
                    (ex is ElementNotAvailableException || ex is InvalidOperationException ||
                     ex is System.Runtime.InteropServices.COMException)) {
                    // A renderer may detach an element mid-read. Discard partial
                    // state. Never re-enter the caller that dispatched the action.
                    latest=null;
                    CheckPermission(cancel);
                    if (!w.Front || !NextPoll(clock,started,pass,budget,cancel) || !w.Front) throw;
                    retriedProvider=true;
                    continue;
                }
                if (retriedProvider) view["retried"]=true;
                // Never retry a context mismatch as a transient renderer change.
                check?.Invoke(observed);
                CheckPermission(cancel);
                if (needle==null) return view;
                bool matched=Matches(view,needle);
                view["matched"]=matched;
                if (matched || !NextPoll(clock,started,pass,budget,cancel)) return view;
            }
        }

        static string FailureCode(Exception e) => e is OperationCanceledException ? "CANCELLED" :
            (e as DeskError)?.Code ?? "DESKTOP_UNAVAILABLE";

        Map After(Window w,Map result,Map args,CancellationToken cancel,Action<Snapshot> check=null)
        {
            if (!args.TryGetValue("after",out object mode)) return result;
            var request=Data("mode",mode);
            if (!args.ContainsKey("waitFor")) request["waitMs"]=60;
            foreach (var key in new[]{"waitFor","waitMs"})
                if (args.ContainsKey(key)) request[key]=args[key];
            try {
                var view=Observe(w,request,cancel,check);
                result["view"]=view;
                if (view.ContainsKey("matched")) result["matched"]=view["matched"];
            } catch (Exception e) {
                latest=null;
                result["observationError"]=FailureCode(e);
                if (args.ContainsKey("waitFor")) result["matched"]=false;
                result["next"]="Action already dispatched. Inspect the intended window. Do not replay.";
            }
            return result;
        }

        // A fresh snapshot can have a new tree of controls, but the underlying
        // document (including its private URL and query) must not have changed.
        static void CheckContext(Snapshot first,Snapshot now,CancellationToken cancel)
        {
            Validate(first,cancel);
            if (!Same(first.Root,now.Root) || first.Pages.Count!=now.Pages.Count ||
                (first.Pages.Count==1 && (!Same(first.Pages[0].Element,now.Pages[0].Element) ||
                    first.Pages[0].Value!=now.Pages[0].Value))) throw Changed();
        }

        static DeskError BatchSnapshot() => new DeskError("STALE_SNAPSHOT",
            "Supply the latest full snapshot of this window for a web batch.");

        Map Batch(Window w,Snapshot prior,Map args,CancellationToken cancel)
        {
            int completed=0;
            Snapshot first=null;
            var result=Data("window",w.Id,"accepted",false);
            Action<Snapshot> check=s=>CheckContext(first,s,cancel);
            try {
                // A window ID cannot distinguish two tabs with the same title.
                // Validate the exact inspected page, even before the first step.
                if (args.TryGetValue("snapshot",out object idArg)) {
                    if (prior==null || prior.Id!=(string)idArg || prior.Window!=w || prior.TabsOnly ||
                        prior.SearchOnly || prior.Incomplete || prior.Age.Elapsed.TotalSeconds>=120)
                        throw BatchSnapshot();
                    Validate(prior,cancel);
                    if (prior.Pages.Count>1 || (prior.Pages.Count==1 &&
                        Protocol.SearchOrigin(prior.Pages[0].Value)==null)) throw Changed();
                    first=prior;
                } else if (w.ListedAge.Elapsed.TotalSeconds>=120 || w.ListedTitle!=w.Title)
                    throw new DeskError("STALE_WINDOW","List the intended window again.");
                var steps=(System.Collections.IList)args["steps"];
                foreach (Map step in steps) {
                    CheckPermission(cancel);
                    result.Remove("view");
                    var view=Inspect(w,Data("mode","full","limit",500),cancel,out var s);
                    latest=null;
                    if (first==null && s.Pages.Count>0) throw BatchSnapshot();
                    if ((bool)view["traversalTruncated"] || s.Title!=(first?.Title ?? w.ListedTitle) ||
                        s.Pages.Count>1 || (s.Pages.Count==1 && Protocol.SearchOrigin(s.Pages[0].Value)==null))
                        throw Changed();
                    if (first==null) first=s;
                    check(s);
                    string label=(string)step["label"], action=(string)step["action"];
                    var matches=s.Layout.Where(n=>!n.Secure && n.Label==label &&
                        PublicText(label)==label && n.Actions.Contains(action)).ToArray();
                    if (matches.Length!=1)
                        throw new DeskError("ACTION_UNAVAILABLE",
                            "Expected a unique visible control.");
                    var target=matches[0];
                    if (target.Web && Ancestors(target).FirstOrDefault(n=>n.Role==ControlType.Document)!=s.Pages.SingleOrDefault())
                        throw Changed();
                    if (action=="setValue" && (!InputRole(target.Role) || target.Value!=""))
                        throw new DeskError("FIELD_NOT_EMPTY","Batch writes require an empty field.");
                    // Use the same verifier and dispatch path even for controls
                    // that were beyond the presentation limit.
                    string id=Token();
                    s.Controls[id]=target;
                    Act(s,new Map(step) { ["id"]=id },cancel);
                    completed++;
                    if (!step.ContainsKey("waitFor")) cancel.WaitHandle.WaitOne(60);
                    if (completed==steps.Count || step.ContainsKey("waitFor")) {
                        var request=Data("mode","read");
                        if (step.ContainsKey("waitFor")) request["waitFor"]=step["waitFor"];
                        var read=Observe(w,request,cancel,check);
                        result["view"]=read;
                        if (read.TryGetValue("matched",out object matched) && !(bool)matched)
                            throw new DeskError("WAIT_TIMEOUT","The requested text did not appear.");
                    }
                }
                result["accepted"]=true;
                result["outcome"]="dispatched";
            } catch (Exception e) {
                result["code"]=FailureCode(e);
                result["outcome"]=(e as DeskError)?.Outcome=="unknown" ? "unknown" : completed==0 ? "failed" : "partial";
                result["message"]=(e as DeskError)?.Code=="STALE_SNAPSHOT" ? e.Message :
                    "Batch stopped. Inspect the intended window before continuing. Do not replay steps.";
                if (first!=null && !result.ContainsKey("view") && !cancel.IsCancellationRequested) {
                    try { result["view"]=Observe(w,Data("mode","read"),cancel,check); }
                    catch (Exception error) { result["observationError"]=FailureCode(error); }
                }
            } finally { latest=null; }
            result["completed"]=completed;
            return result;
        }
    }
}

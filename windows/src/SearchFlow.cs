using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Windows.Automation;
using Element = System.Windows.Automation.AutomationElement;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace DeskOar
{
    internal sealed partial class WindowsDesktop
    {
        Map AutoSearch(Window window, Map args, CancellationToken cancel)
        {
            // Window handles survive tab switches. A title change since listing
            // invalidates unattended selection, even if the new form is unique.
            if (window.ListedTitle==null || window.ListedAge.Elapsed.TotalSeconds>=120 ||
                window.Title!=window.ListedTitle)
                throw new DeskError("STALE_WINDOW","List the intended window again or inspect and choose a pair.");
            bool button=(string)args["submit"]=="button";
            var view=Inspect(window,Data("mode","search","requireComplete",true,"fieldOnly",!button),cancel);
            CheckPermission(cancel);
            if (latest.Title!=window.ListedTitle) { latest=null; throw Changed(); }
            var pairs=(Map[])view["searchPairs"];
            bool unique=pairs.Length==1 && !(bool)view["searchAmbiguous"];
            var field=unique ? latest.Controls[(string)pairs[0]["field"]] : null;
            if (!button) {
                field=latest.Search.OnlyField;
                unique=field!=null && !(bool)view["traversalTruncated"] &&
                    (field.Web ? latest.Pages.Count==1 && latest.Pages[0]==Ancestors(field).First(n=>n.Role==ControlType.Document)
                        && FieldOrigin(field)!=null : latest.Pages.Count==0);
            }
            string initial=field?.Value;
            // Different tabs can share a title. Bind the caller's intended origin
            // to this field's own document, never the first page in the window.
            string expected=args.TryGetValue("expectedOrigin",out object supplied)
                ? Protocol.SearchOrigin((string)supplied,true) : null;
            bool originBlocked=unique && (field.Web
                ? expected==null || expected!=FieldOrigin(field)
                : expected!=null);
            bool occupied=unique && initial!="" && initial!=(string)args["query"] && !args.ContainsKey("expectedPrevious");
            if (!unique || occupied || originBlocked) {
                view["accepted"]=false;
                view["outcome"]="failed";
                view["resultsVerified"]=false;
                view["resultState"]="not_submitted";
                view["next"]=pairs.Length==0 ? "No supported pair. Inspect full controls." :
                    "No submission. Choose one intended searchPairs entry with this snapshot. Inspect full controls if unclear.";
                if (!button) view["next"]="No submission. Inspect the intended search field and verify the page.";
                if (originBlocked) {
                    view["code"]=expected==null ? "ORIGIN_REQUIRED" : "ORIGIN_MISMATCH";
                    view["next"]="No changes. Verify the intended field and its origin before selecting a pair from this snapshot. If the target differs, switch to the authorized window and inspect again.";
                } else if (occupied) {
                    view["code"]="FIELD_NOT_EMPTY";
                    view["next"]="No changes. Only if authorized, use this snapshot and pair with exact expectedPrevious.";
                }
                return view;
            }
            var snapshot=latest;
            latest=null;
            var chosen=new Map(args) { ["field"]=snapshot.Controls.Single(pair=>pair.Value==field).Key };
            if (pairs.Length==1) chosen["button"]=pairs[0]["button"];
            Validate(snapshot,cancel);
            var result=SubmitAndObserve(snapshot,chosen,cancel);
            result["visitedNodes"]=view["visitedNodes"];
            result["inspectMs"]=view["elapsedMs"];
            return result;
        }

        Map SubmitAndObserve(Snapshot s, Map args, CancellationToken cancel)
        {
            var result=Search(s,args,cancel);
            result["window"]=s.Window.Id;
            if (!args.ContainsKey("after")) return ObserveResults(result,s,args,cancel);
            result["resultState"]="unconfirmed";
            result["next"]="Inspect the returned view to verify results. Do not repeat automatically.";
            var field=s.Controls[(string)args["field"]];
            string origin=field.Web ? FieldOrigin(field) : null;
            return After(s.Window,result,args,cancel,now=>{
                if (!Same(now.Root,s.Root) || (field.Web ?
                    now.Pages.Count!=1 || origin==null || Protocol.SearchOrigin(now.Pages[0].Value)!=origin :
                    now.Pages.Count!=0)) throw Changed();
            });
        }

        static string FieldOrigin(Node field) =>
            Protocol.SearchOrigin(Ancestors(field).FirstOrDefault(n=>n.Role==ControlType.Document)?.Value);

        static bool Loading(string label)
        {
            string text=label.TrimEnd('.', '…', ' ');
            return text.Equals("Loading",StringComparison.OrdinalIgnoreCase) ||
                text.Equals("Loading results",StringComparison.OrdinalIgnoreCase) ||
                text.Equals("Searching",StringComparison.OrdinalIgnoreCase) ||
                text=="正在加载" || text=="加载中" || text=="正在搜索" || text=="搜索中";
        }

        // Read only the submitted window. For web searches first locate a single
        // visible document, then scan that document without following nested frames.
        static string[] ReadMatches(Snapshot before, string expected, string query,
            HashSet<string> old, Stopwatch clock, int budget, CancellationToken cancel,
            out bool partialScan, out bool loading)
        {
            partialScan=loading=false;
            Window w=before.Window;
            var s=new Snapshot { Window=w, Frame=w.Frame, Title=w.Title, Root=Element.FromHandle(w.Handle) };
            if (!Same(s.Root,before.Root)) throw Changed();
            var walker=TreeWalker.ControlViewWalker;
            var metadata=Metadata();
            var pending=new Queue<Element>();
            pending.Enqueue(s.Root);
            var labels=new List<string>();
            bool locating=expected!=null;
            int remaining=360;
            while (pending.Count>0) {
                cancel.ThrowIfCancellationRequested();
                if (clock.ElapsedMilliseconds>=budget) { partialScan=true; break; }
                for (var child=walker.GetFirstChild(pending.Dequeue(),metadata); child!=null;
                     child=walker.GetNextSibling(child,metadata)) {
                    cancel.ThrowIfCancellationRequested();
                    if (--remaining<0 || clock.ElapsedMilliseconds>=budget) { partialScan=true; break; }
                    var info=child.Cached;
                    var role=info.ControlType;
                    if (info.IsPassword || InputRole(role)) continue;
                    if (role==ControlType.Document) {
                        if (!locating) continue;
                        var page=Describe(child,s,false);
                        if (!page.Visible) continue;
                        if (s.Pages.Count!=0 || !page.Enabled || page.Editable || Protocol.SearchOrigin(page.Value)!=expected)
                            return null;
                        s.Pages.Add(page);
                        continue;
                    }
                    pending.Enqueue(child);
                    if (locating || info.IsOffscreen || info.BoundingRectangle.IsEmpty ||
                        !s.Frame.IntersectsWith(info.BoundingRectangle)) continue;
                    string label=(info.Name ?? "").Trim();
                    if (Loading(label)) loading=true;
                    if (role!=ControlType.Hyperlink && role!=ControlType.ListItem && role!=ControlType.DataItem) continue;
                    if (label.Length<=query.Length || label.Length>300 || IsUrl(label) || PublicText(label)!=label || old.Contains(label) ||
                        label.IndexOf(query,StringComparison.OrdinalIgnoreCase)<0 || labels.Contains(label)) continue;
                    if (labels.Count==6) { partialScan=true; continue; }
                    if (InWindow(child,s)) labels.Add(label);
                }
                if (remaining<0) break;
                if (locating && pending.Count==0 && !partialScan && s.Pages.Count==1) {
                    locating=false;
                    pending.Enqueue(s.Pages[0].Element);
                }
            }
            if (locating) {
                // The browser may remove the old document before exposing the
                // next one. Retry only reads of this same foreground window.
                loading=!partialScan && s.Pages.Count==0;
                return null;
            }
            Validate(s,cancel);
            return labels.ToArray();
        }

        Map ObserveResults(Map result, Snapshot before, Map args, CancellationToken cancel)
        {
            var clock=Stopwatch.StartNew();
            int budget=(int)args["waitMs"];
            result["resultsVerified"]=false;
            result["resultState"]=budget==0 ? "not_requested" : "unconfirmed";
            result["next"]="Dispatched once. Inspect to confirm. Do not automatically repeat.";
            if (budget==0) return result;
            try {
                var field=before.Controls[(string)args["field"]];
                string expected=field.Web ? FieldOrigin(field) : null;
                string query=((string)args["query"]).Trim();
                var old=new HashSet<string>(before.Layout.Select(n=>(n.Label ?? "").Trim()),StringComparer.OrdinalIgnoreCase);
                long scanAllowance=0;
                for (int pass=0; clock.ElapsedMilliseconds+scanAllowance<budget; pass++) {
                    long started=clock.ElapsedMilliseconds;
                    CheckPermission(cancel);
                    if (!before.Window.Front) { result["resultState"]="unconfirmed"; break; }
                    var labels=ReadMatches(before,expected,query,old,clock,budget,cancel,out bool partialScan,out bool loading);
                    CheckPermission(cancel);
                    result["observationTruncated"]=partialScan;
                    if ((labels==null && !loading) || !before.Window.Front) {
                        result["resultState"]="unconfirmed";
                        break;
                    }
                    result["resultState"]=loading ? "loading" : "no_match_observed";
                    if (!loading && labels.Length>0) {
                        // A link may also be a suggestion, ad or related term.
                        result["items"]=labels;
                        result["resultState"]="matches_visible";
                        result["next"]="Visible matching labels only. Inspect the returned window to verify details. Never repeat automatically.";
                        break;
                    }
                    // Do not sleep to the deadline or start a scan with only a
                    // few milliseconds left. Keep the last completed observation.
                    int delay=Math.Min(400,80+pass*80);
                    long now=clock.ElapsedMilliseconds;
                    scanAllowance=Math.Max(65L,now-started);
                    if (now+delay+scanAllowance>=budget) break;
                    cancel.WaitHandle.WaitOne(delay);
                }
            } catch (Exception) {
                // The action already ran. A failed read must not imply a safe retry.
                result["resultState"]="observation_interrupted";
            } finally { result["observeMs"]=clock.ElapsedMilliseconds; }
            return result;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows.Automation;
using Element = System.Windows.Automation.AutomationElement;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace DeskOar
{
    internal sealed partial class WindowsDesktop
    {
        static Node TabInfo(Element e, Snapshot s)
        {
            var n=VisibleInfo(e,s,false);
            if (n.Role!=ControlType.TabItem || !n.Visible || n.Secure) return n;
            if (e.GetCachedPropertyValue(SelectionItemPattern.IsSelectedProperty,true) is bool selected)
                n.Selected=selected;
            if (n.Enabled && true.Equals(e.GetCachedPropertyValue(Element.IsSelectionItemPatternAvailableProperty))) {
                n.Press="select";
                n.Actions.Add("press");
            }
            return n;
        }

        // Compare vertical centers, with a tolerance tied to the smaller
        // item's height so a tall heading cannot merge several adjacent lines.
        static string[] Rows(List<Node> nodes,int limit,ref bool clipped)
        {
            double Center(Node n) => n.Frame.Top+n.Frame.Height/2;
            var rows=new List<List<Node>>();
            foreach (var n in nodes.OrderBy(Center)) {
                var previous=rows.LastOrDefault();
                if (previous==null || Center(n)-Center(previous[0])>Math.Min(n.Frame.Height,previous[0].Frame.Height)*0.45)
                    rows.Add(new List<Node>());
                rows.Last().Add(n);
            }
            // A limit counts complete visual rows, never individual cells.
            var lines=rows.Take(limit).Select(row=>
                string.Join(" | ",row.OrderBy(n=>n.Frame.Left).Select(n=>n.Label))).ToArray();
            clipped |= rows.Count>limit || lines.Any(line=>line.Length>1024);
            return lines.Select(line=>Clip(line,1024)).ToArray();
        }

        // Read UIA names only. Prefer visible page content over browser toolbars.
        // A tabs snapshot omits page descendants and cannot authorize pixel input.
        Map CompactInspect(Window w,string mode,int limit,CancellationToken cancel,out Snapshot observed)
        {
            bool tabs=mode=="tabs", rows=mode=="rows";
            var cells=new List<Node>();
            var s=new Snapshot { Window=w, TabsOnly=tabs, Frame=w.Frame, Title=w.Title, Root=Element.FromHandle(w.Handle) };
            var walker=TreeWalker.ControlViewWalker;
            var metadata=Metadata(mode);
            var native=new Queue<Element>();
            var pages=new Queue<Element>();
            native.Enqueue(s.Root);
            var controls=new List<Map>();
            var text=new List<string>();
            var seen=new HashSet<string>(StringComparer.Ordinal);
            bool partial=false, clipped=false, stop=false;
            int visited=0;
            while (!stop && (pages.Count!=0 || native.Count!=0)) {
                cancel.ThrowIfCancellationRequested();
                if (visited>=1500 || s.Age.ElapsedMilliseconds>=5000) { partial=true; break; }
                bool web=pages.Count!=0;
                var queue=web ? pages : native;
                try {
                    for (var child=walker.GetFirstChild(queue.Dequeue(),metadata); child!=null;
                         child=walker.GetNextSibling(child,metadata)) {
                        cancel.ThrowIfCancellationRequested();
                        if (visited>=1500 || s.Age.ElapsedMilliseconds>=5000) { partial=stop=true; break; }
                        visited++;
                        var info=child.Cached;
                        if (info.IsPassword || InputRole(info.ControlType)) continue;
                        if (info.ControlType==ControlType.Document) {
                            if (web || info.IsOffscreen || !info.IsEnabled || !InFrame(info.BoundingRectangle,s)) continue;
                            var n=VisibleInfo(child,s,false);
                            // Record identity even for tabs so navigation invalidates a stale ID.
                            ReadValue(n,identityOnly:true);
                            if (n.Editable) continue;
                            if (!tabs && s.Pages.Count==0) {
                                text.Clear();
                                cells.Clear();
                                seen.Clear();
                                clipped=false;
                            }
                            s.Pages.Add(n);
                            if (!tabs) pages.Enqueue(child);
                            continue;
                        }
                        if (tabs) {
                            if (info.ControlType!=ControlType.TabItem) { native.Enqueue(child); continue; }
                            var n=TabInfo(child,s);
                            if (!n.Visible) continue;
                            if (controls.Count>=limit) { partial=stop=true; break; }
                            string label=PublicText(n.Label);
                            clipped |= label.Length>240;
                            string id=Token();
                            var row=Data("id",id,"role","TabItem","label",Clip(label,240),
                                "enabled",n.Enabled,"actions",n.Actions,"frame",Frame(n.Frame,s.Frame.Left,s.Frame.Top));
                            if (n.Selected.HasValue) row["selected"]=n.Selected.Value;
                            if (n.Press!=null) s.Controls.Add(id,n);
                            controls.Add(row);
                            continue;
                        }
                        // A hidden wrapper can have visible children. Keep traversing,
                        // but allocate row data only for labels we will actually use.
                        queue.Enqueue(child);
                        if ((!web && s.Pages.Count>0) || info.IsOffscreen || !InFrame(info.BoundingRectangle,s)) continue;
                        string value=PublicText((info.Name ?? "").Trim());
                        string line=Clip(value,512);
                        if (line.Length==0 || (!rows && !seen.Add(line))) continue;
                        if (!rows && text.Count>=limit) {
                            // Keep looking past the first toolbar for a document.
                            if (web || visited>=360) { partial=stop=true; break; }
                            clipped=true;
                            continue;
                        }
                        clipped |= value.Length>512;
                        if (rows) cells.Add(new Node { Label=line,Frame=info.BoundingRectangle });
                        else text.Add(line);
                    }
                } catch (ElementNotAvailableException) { partial=true; }
                  catch (InvalidOperationException) { partial=true; }
            }
            Validate(s,cancel);
            observed=s;
            var lines=rows ? Rows(cells,limit,ref clipped) : null;
            var result=Data("mode",mode,"window",w.Id,"pid",w.Pid,"title",Clip(PublicText(s.Title),512),
                "visitedNodes",visited,"elapsedMs",s.Age.ElapsedMilliseconds,
                "traversalTruncated",partial,"truncated",partial || clipped);
            var page=s.Pages.Count==1 && IsUrl(s.Pages[0].Value) ? s.Pages[0] : null;
            result["pageIdentity"]=s.Pages.Count>1 ? "ambiguous" : page==null ? "unavailable" : "observed";
            if (page!=null) result["url"]=Clip(PublicText(page.Value),1024);
            if (tabs) {
                result["controls"]=controls;
                result["snapshot"]=s.Id;
                latest=s;
            } else if (rows) result["rows"]=lines;
            else result["text"]=text;
            return result;
        }
    }
}

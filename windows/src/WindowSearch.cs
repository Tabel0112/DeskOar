using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows.Automation;
using Element = System.Windows.Automation.AutomationElement;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace MacDesk
{
    internal sealed partial class WindowsDesktop
    {
        static bool InputRole(ControlType role) => role==ControlType.Edit || role==ControlType.ComboBox;

        // Inspection hints are candidates only. Validate the pair again at dispatch.
        static string SearchRole(Node n)
        {
            if (n.Secure || !n.Visible || !n.Enabled) return null;
            if (InputRole(n.Role) && n.Editable && n.Actions.Contains("setValue") &&
                SearchPolicy.Field(n.Label)) return "field";
            if (n.Role==ControlType.Button && n.Press=="invoke" && SearchPolicy.Button(n.Label)) return "button";
            return null;
        }

        static DeskError SearchUnavailable() => new DeskError("SEARCH_UNAVAILABLE",
            "Choose one labeled search field and a labeled search button in the same small group. Inspect again.");

        static IEnumerable<Node> Ancestors(Node n)
        {
            for (var current=n.Parent; current!=null; current=current.Parent) yield return current;
        }

        static Node SearchGroup(Snapshot s, Node field, Node button)
        {
            // Siblings, or a single wrapper around one control inside a small
            // form. Never join controls in distinct panels via a common ancestor.
            var group=field.Parent;
            if (group!=button.Parent) {
                if (group.Parent==button.Parent) group=button.Parent;
                else if (button.Parent.Parent!=group) return null;
                if (group.Parent==null || group.Role==ControlType.Document) return null;
            }
            if (field.Web!=button.Web) return null;
            if (field.Web) {
                var doc=Ancestors(field).FirstOrDefault(n=>n.Role==ControlType.Document);
                if (doc==null || doc!=Ancestors(button).FirstOrDefault(n=>n.Role==ControlType.Document) ||
                    !s.Pages.Contains(doc) || Protocol.SearchOrigin(doc.Value)==null) return null;
            }
            return group;
        }

        // Validate a group once during discovery, even when several hints point
        // into it. Re-check live before each operation regardless of this result.
        sealed class SearchDiscovery
        {
            const int MaxPairs=6;
            readonly List<Node> fields=new List<Node>(), buttons=new List<Node>();
            readonly HashSet<Node> examined=new HashSet<Node>();
            bool pending, incomplete;
            internal bool Ambiguous => incomplete || Pairs.Count>1 ||
                fields.Count!=Pairs.Count || buttons.Count!=Pairs.Count;
            internal readonly List<KeyValuePair<Node,Node>> Pairs=new List<KeyValuePair<Node,Node>>();

            internal void Observe(Node n)
            {
                string role=SearchRole(n);
                if (role==null) return;
                var candidates=role=="field" ? fields : buttons;
                if (candidates.Count>=MaxPairs) { incomplete=true; return; }
                candidates.Add(n);
                pending=true;
            }

            internal bool Find(Snapshot s, CancellationToken cancel)
            {
                if (!pending) return Pairs.Count>0;
                pending=false;
                foreach (var field in fields) foreach (var button in buttons) {
                    var group=SearchGroup(s,field,button);
                    if (group==null || examined.Contains(group)) continue;
                    if (examined.Count>=MaxPairs) { incomplete=true; return Pairs.Count>0; }
                    examined.Add(group);
                    try {
                        CheckGroup(group,field,button,cancel);
                        Pairs.Add(new KeyValuePair<Node,Node>(field,button));
                    } catch (DeskError) { incomplete=true; }
                      catch (ElementNotAvailableException) { incomplete=true; }
                      catch (InvalidOperationException) { incomplete=true; }
                      catch (System.Runtime.InteropServices.COMException) { incomplete=true; }
                }
                return Pairs.Count>0;
            }
        }

        // Inspect may truncate. Walk just the common container live to reject an
        // unlisted second input, a moved target or a newly inserted field.
        static void CheckGroup(Node group, Node field, Node button, CancellationToken cancel)
        {
            var walker=TreeWalker.ControlViewWalker;
            var metadata=Metadata();
            var pending=new Queue<Element>();
            pending.Enqueue(group.Element);
            bool foundField=false, foundButton=false;
            int remaining=64;
            while (pending.Count>0) {
                cancel.ThrowIfCancellationRequested();
                for (var child=walker.GetFirstChild(pending.Dequeue(),metadata); child!=null;
                     child=walker.GetNextSibling(child,metadata)) {
                    cancel.ThrowIfCancellationRequested();
                    if (--remaining<0) throw SearchUnavailable();
                    var info=child.Cached;
                    if (info.IsPassword || info.ControlType==ControlType.Document) throw SearchUnavailable();
                    if (InputRole(info.ControlType)) {
                        if (foundField || !Same(child,field.Element) || info.Name!=field.Label ||
                            info.ControlType!=field.Role || !info.IsEnabled || info.IsOffscreen)
                            throw SearchUnavailable();
                        foundField=true;
                    }
                    if (info.ControlType==ControlType.Button && SearchPolicy.Button(info.Name)) {
                        if (foundButton || !Same(child,button.Element) || info.Name!=button.Label ||
                            !info.IsEnabled || info.IsOffscreen) throw SearchUnavailable();
                        foundButton=true;
                    }
                    pending.Enqueue(child);
                }
            }
            if (!foundField || !foundButton) throw Changed();
            // The entire group may have moved, including to a different page.
            foreach (var node in new[]{field,button}) {
                var current=node.Element;
                int depth=0;
                foreach (var parent in Ancestors(node)) {
                    cancel.ThrowIfCancellationRequested();
                    if (++depth>=64) throw SearchUnavailable();
                    current=walker.GetParent(current);
                    if (!Same(current,parent.Element)) throw Changed();
                }
            }
        }

        Map Search(Snapshot s, Map args, CancellationToken cancel)
        {
            string fieldId=(string)args["field"], buttonId=(string)args["button"], query=(string)args["query"];
            if (fieldId==buttonId || !s.Controls.TryGetValue(fieldId,out Node field) ||
                !s.Controls.TryGetValue(buttonId,out Node button) || Same(field.Element,button.Element) ||
                SearchRole(field)!="field" || SearchRole(button)!="button") throw SearchUnavailable();
            var group=SearchGroup(s,field,button);
            if (group==null || !s.Search.Pairs.Contains(new KeyValuePair<Node,Node>(field,button)))
                throw SearchUnavailable();
            string previous=args.ContainsKey("expectedPrevious") ? (string)args["expectedPrevious"] : null;
            bool written=SearchPolicy.Run(field.Value,query,(expected,submit)=>{
                CheckGroup(group,field,button,cancel);
                var b=Verify(button,s);
                var f=Verify(field,s,expected);
                // Verify checks labels, roles, bounds, security and the expected value.
                // A URL-shaped query can suppress setValue after the initial write.
                if (!f.Editable || (!submit && !f.Actions.Contains("setValue")) || SearchRole(b)!="button")
                    throw SearchUnavailable();
                var invoke=(InvokePattern)b.Element.GetCurrentPattern(InvokePattern.Pattern);
                var value=(ValuePattern)f.Element.GetCurrentPattern(ValuePattern.Pattern);
                Validate(s,cancel);
                if (b.Element.Current.IsPassword || f.Element.Current.IsPassword ||
                    !b.Element.Current.IsEnabled || !f.Element.Current.IsEnabled ||
                    b.Element.Current.Name!=button.Label || f.Element.Current.Name!=field.Label ||
                    value.Current.IsReadOnly || value.Current.Value!=expected) throw Changed();
                Ready(s,cancel);
                CheckPermission(cancel);
                if (submit) return invoke.Invoke;
                return () => value.SetValue(query);
            },cancel,previous);
            return Data("accepted",true,"action","search","valueWritten",written,"resultsVerified",false,
                "next","Inspect again to verify search results.");
        }
    }
}

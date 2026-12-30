using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows.Automation;
using Element = System.Windows.Automation.AutomationElement;

namespace DeskOar
{
    internal sealed partial class WindowsDesktop
    {
        static DeskError UnsafeCapture() => new DeskError("CAPTURE_UNAVAILABLE",
            "Cannot confirm protected bounds. Inspect again or read accessible text.");

        // Compare both sides of PrintWindow against the inspected geometry.
        // Use only cached flags and bounds, never a password value.
        List<Rectangle> CaptureMasks(Snapshot s,Rectangle region,CancellationToken cancel)
        {
            CheckPermission(cancel);
            Validate(s,cancel);
            if (s.Incomplete) throw UnsafeCapture();
            var expected=new List<Node>(s.Protected);
            var masks=new List<Rectangle>();
            var walker=TreeWalker.ControlViewWalker;
            var metadata=Metadata("mask");
            var pending=new Queue<Element>();
            pending.Enqueue(s.Root);
            var clock=Stopwatch.StartNew();
            int remaining=1500;
            while (pending.Count>0) {
                cancel.ThrowIfCancellationRequested();
                for (var child=walker.GetFirstChild(pending.Dequeue(),metadata); child!=null;
                     child=walker.GetNextSibling(child,metadata)) {
                    cancel.ThrowIfCancellationRequested();
                    if (--remaining<0 || clock.ElapsedMilliseconds>=5000) throw UnsafeCapture();
                    if (!child.Cached.IsPassword) { pending.Enqueue(child); continue; }
                    var old=expected.FirstOrDefault(n=>Same(n.Element,child));
                    var r=child.Cached.BoundingRectangle;
                    if (old==null || old.Frame!=r || old.Offscreen!=child.Cached.IsOffscreen)
                        throw UnsafeCapture();
                    expected.Remove(old);
                    if (old.Offscreen) continue;
                    if (r.IsEmpty || !(r.Width>0 && r.Height>0) ||
                        !new[]{r.Left,r.Top,r.Width,r.Height,r.Left+r.Width,r.Top+r.Height}
                            .All(v=>!double.IsNaN(v) && !double.IsInfinity(v))) throw UnsafeCapture();
                    // Clip in double coordinates before casting. Round outwards
                    // to cover every intersected native pixel, including edges.
                    double x=r.Left-s.Frame.Left,y=r.Top-s.Frame.Top;
                    double left=Math.Max(region.Left,x),top=Math.Max(region.Top,y);
                    double right=Math.Min(region.Right,x+r.Width),bottom=Math.Min(region.Bottom,y+r.Height);
                    if (left<right && top<bottom)
                        masks.Add(Rectangle.FromLTRB((int)Math.Floor(left),(int)Math.Floor(top),
                            (int)Math.Ceiling(right),(int)Math.Ceiling(bottom)));
                }
            }
            var focused=Element.FocusedElement;
            if (expected.Count!=0 || ((focused?.Current.IsPassword ?? false) &&
                !s.Protected.Any(n=>!n.Offscreen && Same(n.Element,focused)))) throw UnsafeCapture();
            Validate(s,cancel);
            CheckPermission(cancel);
            return masks;
        }
    }
}

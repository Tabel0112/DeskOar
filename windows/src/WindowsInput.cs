using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Automation;
using Element = System.Windows.Automation.AutomationElement;
using Map = System.Collections.Generic.Dictionary<string, object>;
using Point = System.Windows.Point;

namespace DeskOar
{
    internal sealed partial class WindowsDesktop
    {
        [StructLayout(LayoutKind.Sequential)]
        struct CursorPoint { public int X,Y; }
        [StructLayout(LayoutKind.Sequential)]
        struct KeyEvent { public ushort Key, Scan; public uint Flags, Time; public UIntPtr Extra; }
        [StructLayout(LayoutKind.Sequential)]
        struct MouseEvent { public int X,Y,Data; public uint Flags, Time; public UIntPtr Extra; }
        [StructLayout(LayoutKind.Explicit)]
        struct Payload {
            [FieldOffset(0)] public KeyEvent Keyboard;
            [FieldOffset(0)] public MouseEvent Mouse;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct Input { public uint Type; public Payload Payload; }

        [DllImport("user32.dll")] static extern uint SendInput(uint count, Input[] events, int size);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] static extern bool GetCursorPos(out CursorPoint pt);
        [DllImport("user32.dll")] static extern bool SetCursorPos(int x,int y);
        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(CursorPoint pt);
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hwnd,uint flag);
        [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr hwnd,IntPtr dc,uint flags);
        [DllImport("user32.dll")] static extern bool IsHungAppWindow(IntPtr hwnd);

        // A successful PrintWindow call may still yield a solid black bitmap.
        // Sample broadly first, then verify every pixel only for a flat candidate.
        static bool Uniform(Bitmap image,CancellationToken cancel)
        {
            var first=image.GetPixel(0,0);
            for (int y=0;y<image.Height;y+=Math.Max(1,image.Height/16))
                for (int x=0;x<image.Width;x+=Math.Max(1,image.Width/16))
                    if (image.GetPixel(x,y)!=first) return false;
            var bits=image.LockBits(new Rectangle(0,0,image.Width,image.Height),ImageLockMode.ReadOnly,
                PixelFormat.Format24bppRgb);
            try {
                var row=new byte[image.Width*3];
                for (int y=0;y<image.Height;y++) {
                    cancel.ThrowIfCancellationRequested();
                    Marshal.Copy(IntPtr.Add(bits.Scan0,y*bits.Stride),row,0,row.Length);
                    for (int i=0;i<row.Length;i+=3)
                        if (row[i]!=first.B || row[i+1]!=first.G || row[i+2]!=first.R) return false;
                }
                return true;
            } finally { image.UnlockBits(bits); }
        }

        static Map Screenshot(Snapshot s,Map args,CancellationToken cancel)
        {
            int w=(int)s.Frame.Width, h=(int)s.Frame.Height;
            if (w<1 || h<1 || (long)w*h > 32000000 || IsHungAppWindow(s.Window.Handle))
                throw new DeskError("CAPTURE_UNAVAILABLE","Resize the window or wait until it responds.");
            bool crop=args.ContainsKey("x");
            var region=crop ? new Rectangle((int)args["x"],(int)args["y"],(int)args["width"],(int)args["height"]) :
                new Rectangle(0,0,w,h);
            if (region.Right>w || region.Bottom>h)
                throw new DeskError("INVALID_ARGUMENT","Capture region must fit inside the inspected window.");
            if (s.Layout.Any(n => n.Secure) || (Element.FocusedElement?.Current.IsPassword ?? false))
                throw new DeskError("CAPTURE_UNAVAILABLE","A password field was detected.");
            // A desktop crop can capture unrelated overlays. Use only the target's own rendering.
            using (var image = new Bitmap(w,h,PixelFormat.Format24bppRgb)) {
                using (var graphics = Graphics.FromImage(image)) {
                    var dc = graphics.GetHdc();
                    try {
                        cancel.ThrowIfCancellationRequested();
                        if (!PrintWindow(s.Window.Handle,dc,2))
                            throw new DeskError("CAPTURE_UNAVAILABLE","This application did not render the window.");
                    } finally { graphics.ReleaseHdc(dc); }
                }
                Validate(s,cancel);
                if (Element.FocusedElement?.Current.IsPassword ?? false)
                    throw new DeskError("CAPTURE_UNAVAILABLE","A password field was detected.");
                // Crop at native resolution, then bound the PNG. Never downsample
                // the full image first or interpolate pixels outside the crop.
                double scale = Math.Min(1,2048.0/Math.Max(region.Width,region.Height));
                int width = Math.Max(1,(int)Math.Round(region.Width*scale));
                int height = Math.Max(1,(int)Math.Round(region.Height*scale));
                using (var cropped = crop ? image.Clone(region,PixelFormat.Format24bppRgb) : null)
                using (var small = scale<1 ? new Bitmap(cropped ?? image,width,height) : null)
                using (var output = new MemoryStream()) {
                    var result=small ?? cropped ?? image;
                    if (Uniform(result,cancel))
                        throw new DeskError("CAPTURE_UNAVAILABLE","The capture is a single color. Try a larger region or inspect accessible text.");
                    result.Save(output,ImageFormat.Png);
                    Validate(s,cancel);
                    return Data("png",Convert.ToBase64String(output.ToArray()),"width",width,"height",height,
                        "logicalWidth",region.Width,"logicalHeight",region.Height,"offsetX",region.X,"offsetY",region.Y);
                }
            }
        }

        static Input Key(ushort vk,bool up=false,ushort unicode=0)
        {
            uint kind = unicode!=0 ? 4u : (vk>=0x21 && vk<=0x2e ? 1u : 0u);
            return new Input { Type=1, Payload=new Payload { Keyboard=new KeyEvent {
                Key=vk, Scan=unicode, Flags=kind | (up ? 2u : 0u) } } };
        }
        static Input Mouse(uint flags,int delta=0) => new Input {
            Payload=new Payload { Mouse=new MouseEvent { Flags=flags, Data=delta } } };
        static void Ready(Snapshot s,CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            if (GetAsyncKeyState(0x1b)<0) throw new DeskError("CANCELLED","Escape is held. Inspect again.");
            // A user's held modifier could turn a letter or click into a shortcut.
            foreach (int key in new[]{1,2,4,0x10,0x11,0x12,0x5b,0x5c})
                if (GetAsyncKeyState(key)<0) throw new DeskError("INPUT_BUSY","Release mouse buttons and modifiers, then inspect again.");
            if (!s.Window.Front || s.Frame != s.Window.Frame) throw Changed();
        }
        static void Post(Input[] events)
        {
            int size=Marshal.SizeOf(typeof(Input));
            uint count=SendInput((uint)events.Length,events,size);
            if (count==events.Length) return;
            if (count==0) throw new DeskError("INPUT_BLOCKED","Windows rejected input. Check the target and its permission level.");
            // A partial write may leave a modifier or mouse button pressed. Release only
            // keys/buttons with a matching down event in the successfully posted prefix.
            var down=new Stack<Input>();
            for (int i=0; i<count; i++) {
                var e=events[i];
                if (e.Type==1) {
                    if ((e.Payload.Keyboard.Flags & 2)!=0) down.Pop();
                    else { e.Payload.Keyboard.Flags |= 2; down.Push(e); }
                } else if (e.Payload.Mouse.Flags==2 || e.Payload.Mouse.Flags==8) down.Push(Mouse(e.Payload.Mouse.Flags*2));
                else if (e.Payload.Mouse.Flags==4 || e.Payload.Mouse.Flags==16) down.Pop();
            }
            if (down.Count>0) SendInput((uint)down.Count,down.ToArray(),size);
            throw new DeskError("PARTIAL_INPUT","Only part of the input was posted. Inspect before further input.","partial");
        }

        static void CheckFocus(Snapshot s,bool typing)
        {
            var e=Element.FocusedElement;
            if (!Same(e,s.Focus) || !e.Current.IsEnabled || !InWindow(e,s))
                throw new DeskError("FOCUS_CHANGED","Focus changed or is protected. Inspect the intended field again.");
            if (typing) {
                var type=e.Current.ControlType;
                if (type!=ControlType.Edit && type!=ControlType.ComboBox && type!=ControlType.Document) throw Unavailable();
            }
        }
        static readonly Dictionary<string,ushort> Keys = new Dictionary<string,ushort> {
            {"ctrl",0x11},{"shift",0x10},{"alt",0x12},{"return",13},{"enter",13},{"tab",9},{"space",32},
            {"escape",27},{"delete",46},{"backspace",8},{"left",37},{"right",39},{"up",38},{"down",40},
            {"home",36},{"end",35},{"pageup",33},{"pagedown",34}
        };
        Map Keyboard(Snapshot s,Map args,CancellationToken cancel)
        {
            bool typing=args.ContainsKey("text");
            CheckFocus(s,typing);
            var focused=s.Layout.FirstOrDefault(n => Same(n.Element,s.Focus));
            if (focused!=null) {
                var current=Verify(focused,s);
                if (typing && !current.Editable) throw Unavailable();
            } else if (typing) throw Unavailable();
            if (!typing) {
                string key=(string)args["key"];
                ushort code=key.Length==1 ? (ushort)char.ToUpperInvariant(key[0]) : Keys[key];
                var keys=new List<ushort>();
                if (args.ContainsKey("modifiers"))
                    foreach (var m in ((string)args["modifiers"]).Split('+')) keys.Add(Keys[m]);
                keys.Add(code);
                var batch=keys.Select(k=>Key(k)).Concat(keys.AsEnumerable().Reverse().Select(k=>Key(k,true))).ToArray();
                CheckFocus(s,false);
                CheckPermission(cancel);
                Ready(s,cancel);
                Post(batch);
                return Data("keySent",true);
            }
            int posted=0;
            try {
                var chars=StringInfo.GetTextElementEnumerator((string)args["text"]);
                while (chars.MoveNext()) {
                    string text=chars.GetTextElement();
                    var batch=text.SelectMany(c=>new[]{Key(0,false,c),Key(0,true,c)}).ToArray();
                    if (posted>0) Thread.Sleep(3);
                    cancel.ThrowIfCancellationRequested();
                    CheckFocus(s,true);
                    CheckPermission(cancel);
                    Ready(s,cancel);
                    Post(batch);
                    posted++;
                }
            } catch (Exception ex) when (posted>0) {
                bool stopped=ex is OperationCanceledException || (ex as DeskError)?.Code=="CANCELLED";
                throw new DeskError(stopped ? "CANCELLED" : "PARTIAL_INPUT",
                    "Typing was interrupted. Inspect before further input.","partial",posted);
            }
            return Data("typeSent",true,"postedCharacters",posted);
        }

        static void Hit(Snapshot s,CursorPoint pt,Node expected)
        {
            if (GetAncestor(WindowFromPoint(pt),2)!=s.Window.Handle) throw Changed();
            var hit=Element.FromPoint(new Point(pt.X,pt.Y));
            if (!Same(hit,expected.Element) || hit.Current.IsPassword || !hit.Current.IsEnabled) throw Changed();
        }
        Map Pointer(Snapshot s,Map args,CancellationToken cancel)
        {
            int x=(int)args["x"], y=(int)args["y"];
            if (x<0 || y<0 || x>=s.Frame.Width || y>=s.Frame.Height) throw Invalid();
            var pt=new CursorPoint { X=x+(int)s.Frame.X, Y=y+(int)s.Frame.Y };
            var point=new Point(pt.X,pt.Y);
            CheckFocus(s,false);
            if (GetAncestor(WindowFromPoint(pt),2)!=s.Window.Handle) throw Changed();
            var hit=Element.FromPoint(point);
            var under=s.Layout.Where(n=>n.Frame.Contains(point)).ToList();
            var expected=under.FirstOrDefault(n=>Same(n.Element,hit));
            if (expected==null || expected.Secure || under.Any(n=>n.Secure)) throw Changed();
            Verify(expected,s);
            Ready(s,cancel);
            CheckPermission(cancel);
            if (!SetCursorPos(pt.X,pt.Y)) throw Changed();
            Thread.Sleep(45);
            // Hover can reveal another button, dismiss an overlay or move the original hit.
            Validate(s,cancel);
            CheckFocus(s,false);
            foreach (var n in under) {
                cancel.ThrowIfCancellationRequested();
                if (n.Enabled) Verify(n,s);
            }
            Hit(s,pt,expected);
            bool scroll=args.ContainsKey("pixels");
            var batch=new List<Input>();
            if (scroll) {
                int pixels=(int)args["pixels"];
                if (pixels==0) throw Invalid();
                // Win32 wheel distance depends on OS and application settings.
                int steps=Math.Sign(pixels)*Math.Max(1,(int)Math.Round(Math.Abs(pixels)/120.0));
                batch.Add(Mouse(0x0800,-120*steps));
            } else {
                bool right=args.ContainsKey("button") && (string)args["button"]=="right";
                int count=args.ContainsKey("count") ? (int)args["count"] : 1;
                for (int i=0; i<count; i++) {
                    batch.Add(Mouse(right ? 8u : 2u));
                    batch.Add(Mouse(right ? 16u : 4u));
                }
            }
            CheckPermission(cancel);
            Ready(s,cancel);
            if (!GetCursorPos(out CursorPoint current) || pt.X!=current.X || pt.Y!=current.Y ||
                GetAncestor(WindowFromPoint(pt),2)!=s.Window.Handle) throw Changed();
            Post(batch.ToArray());
            return Data(scroll ? "scrollSent" : "clickSent",true);
        }
    }
}

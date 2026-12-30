using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using Map = System.Collections.Generic.Dictionary<string, object>;
using Element = System.Windows.Automation.AutomationElement;

namespace DeskOar
{
    // One instance per stdio connection, called serially on the MTA thread.
    internal sealed partial class WindowsDesktop : IDesktop, IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        struct Bounds { public int Left, Top, Right, Bottom; }
        delegate bool Visitor(IntPtr hwnd, IntPtr state);
        [DllImport("user32.dll")] static extern bool EnumWindows(Visitor visit, IntPtr state);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr hwnd, out int pid);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern IntPtr GetProp(IntPtr hwnd, string name);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd, uint command);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out Bounds b);
        [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd, StringBuilder s, int capacity);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr hwnd, int command);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);

        [StructLayout(LayoutKind.Sequential)]
        struct StartupInfo {
            public int Size;
            public IntPtr Reserved,Desktop,Title;
            public int X,Y,Width,Height,Columns,Rows,Fill,Flags;
            public short Show,ReservedSize;
            public IntPtr ReservedData,Input,Output,Error;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct ProcessInfo {
            public IntPtr Process,Thread;
            public int Pid,Tid;
        }
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern bool CreateProcessW(string application, StringBuilder command, IntPtr processAttributes,
            IntPtr threadAttributes, bool inheritHandles, uint flags, IntPtr environment, string directory,
            ref StartupInfo startup, out ProcessInfo process);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);

        // A GUI child can outlive the server. Even one inherited copy of
        // a transport handle can keep a client's stream open indefinitely.
        static int StartApplication(ProcessStartInfo start)
        {
            if (start.UseShellExecute) {
                // Only the validated default-browser URL uses shell association.
                using (var opened=Process.Start(start)) return opened?.Id ?? 0;
            }
            var info=new StartupInfo { Size=Marshal.SizeOf(typeof(StartupInfo)) };
            var command=new StringBuilder().Append('"').Append(start.FileName).Append('"');
            if (!String.IsNullOrEmpty(start.Arguments)) command.Append(' ').Append(start.Arguments);
            // Separate application name is always the resolved allowlisted path.
            if (!CreateProcessW(start.FileName,command,IntPtr.Zero,IntPtr.Zero,false,0,
                    IntPtr.Zero,null,ref info,out var created))
                throw new DeskError("ACTION_UNAVAILABLE","Could not start the requested application.");
            CloseHandle(created.Thread);
            CloseHandle(created.Process);
            return created.Pid;
        }

        static bool PrivateWindow(IntPtr hwnd)
        {
            // Protect the control panel and its owned dialogs, including across server processes.
            for (int depth=0; depth<32 && hwnd!=IntPtr.Zero; depth++) {
                if (GetProp(hwnd,"MacDesk.Private")!=IntPtr.Zero) return true;
                hwnd = GetWindow(hwnd,4); // GW_OWNER
            }
            return hwnd!=IntPtr.Zero;
        }

        sealed class Window
        {
            public IntPtr Handle;
            public int Pid, Thread;
            public string Id = Token(), ListedTitle;
            public Stopwatch ListedAge=Stopwatch.StartNew();
            public bool Front => GetForegroundWindow() == Handle && !IsIconic(Handle);
            public string Title {
                get {
                    var text = new StringBuilder(4096);
                    GetWindowText(Handle, text, text.Capacity);
                    return text.ToString();
                }
            }
            public Rect Frame {
                get {
                    if (GetWindowThreadProcessId(Handle, out int pid) != Thread || pid != Pid ||
                        PrivateWindow(Handle) || !IsWindowVisible(Handle) || !GetWindowRect(Handle, out Bounds b) ||
                        b.Right <= b.Left || b.Bottom <= b.Top)
                        throw new DeskError("STALE_WINDOW", "List the application's windows again.");
                    return new Rect(b.Left, b.Top, b.Right-b.Left, b.Bottom-b.Top);
                }
            }
        }
        sealed class Node
        {
            public Element Element;
            public Node Parent;
            public Rect Frame;
            public ControlType Role;
            public string Label, Value, Press;
            public bool Enabled, Secure, Focusable, Visible, Web, Editable, Offscreen;
            public bool? Selected;
            public List<string> Actions = new List<string>();
        }
        sealed class Snapshot
        {
            public string Id = Token(), Title;
            public bool SearchOnly, TabsOnly, Incomplete, WebButton;
            public readonly List<Node> Protected=new List<Node>();
            public readonly SearchDiscovery Search = new SearchDiscovery();
            public Window Window;
            public Rect Frame;
            public Element Root, Focus;
            public Stopwatch Age = Stopwatch.StartNew();
            public Dictionary<string, Node> Controls = new Dictionary<string, Node>();
            public List<Node> Layout = new List<Node>(), Pages = new List<Node>();
        }
        readonly Dictionary<string, Window> windows = new Dictionary<string, Window>();
        Snapshot latest;

        static string Token() => Guid.NewGuid().ToString("N");
        static string Clip(string value, int length) => value.Length <= length ? value :
            value.Substring(0, char.IsHighSurrogate(value[length-1]) ? length-1 : length);
        static Map Data(params object[] pairs)
        {
            var result = new Map();
            for (int i=0; i<pairs.Length; i+=2) result[(string)pairs[i]] = pairs[i+1];
            return result;
        }
        static Map Frame(Rect r, double left=0, double top=0) =>
            Data("x",r.X-left,"y",r.Y-top,"width",r.Width,"height",r.Height);
        static DeskError Changed() => new DeskError("TARGET_CHANGED", "The target changed or is unavailable. Inspect again.");
        static DeskError Unavailable() => new DeskError("ACTION_UNAVAILABLE", "Choose an available action on a visible, enabled, non-password control.");
        static DeskError Invalid() => new DeskError("INVALID_ARGUMENT", "Invalid desktop arguments.");

        public void Dispose() { dom.Close(); }
        readonly DomSession dom = new DomSession();
        public Map Call(string name, Map args, CancellationToken cancel)
        {
            if (name == "desk_release") {
                dom.Close();
                latest = null;
                windows.Clear();
                return Data("released",true);
            }
            cancel.ThrowIfCancellationRequested();
            try {
                switch (name) {
                    case "status": case "desk_status":
                        return Data("backend","Windows UI Automation","interactive",Environment.UserInteractive,
                            "snapshotSeconds",120,"screenCapture","PrintWindow","input","SendInput");
                    case "desk_dom":
                        latest = null;
                        CheckPermission(cancel);
                        var page = dom.Call(args, cancel, () => CheckPermission(cancel));
                        CheckPermission(cancel);
                        return page;
                    case "desk_apps": return ListWindows(null, cancel);
                    case "desk_open_app": case "desk_open_url":
                        latest = null;
                        windows.Clear();
                        return Launch(args,cancel);
                    case "desk_windows":
                        latest = null;
                        windows.Clear();
                        return ListWindows((int)args["pid"], cancel);
                    case "desk_focus": case "desk_inspect": case "desk_batch": case "desk_search" when args.ContainsKey("window"):
                        var prior=latest;
                        latest = null;
                        if (!windows.TryGetValue((string)args["window"], out Window w))
                            throw new DeskError("STALE_WINDOW", "List windows again.");
                        CheckPermission(cancel);
                        if (name == "desk_focus") return After(w,Focus(w,cancel),args,cancel);
                        if (name == "desk_batch") return Batch(w,prior,args,cancel);
                        return name=="desk_search" ? AutoSearch(w,args,cancel) : Observe(w,args,cancel);
                }
                var s = latest;
                if (name != "desk_screenshot") latest = null;
                if (s == null || (s.SearchOnly && name!="desk_search") ||
                    (s.TabsOnly && name!="desk_action") || s.Id != (string)args["snapshot"] || s.Age.Elapsed.TotalSeconds >= 120)
                    throw new DeskError("STALE_SNAPSHOT", "Inspect again before the next action.");
                Validate(s, cancel);
                switch (name) {
                    case "desk_action": return After(s.Window,Act(s,args,cancel),args,cancel);
                    case "desk_search": return SubmitAndObserve(s,args,cancel);
                    case "desk_screenshot": return Screenshot(s,args,cancel);
                    case "desk_click_at": case "desk_scroll": return After(s.Window,Pointer(s,args,cancel),args,cancel);
                    case "desk_key": case "desk_type": return After(s.Window,Keyboard(s,args,cancel),args,cancel);
                    default: throw Invalid();
                }
            } catch (DeskError) { throw; }
              catch (OperationCanceledException) { throw; }
              catch (Exception) {
                latest = null;
                // Do not expose provider exceptions, which may include field contents.
                throw new DeskError("DESKTOP_UNAVAILABLE", "Windows could not verify the application. Check its desktop and permission level, then inspect again.", "unknown");
            }
        }

        const int MaxWindows=1024;

        void AttachWindow(Map app, Window candidate, bool active)
        {
            _=candidate.Frame;
            string title=candidate.Title;
            if (active ? !candidate.Front : String.IsNullOrWhiteSpace(title)) return;
            var w=windows.Values.FirstOrDefault(v=>v.Handle==candidate.Handle && v.Pid==candidate.Pid &&
                v.Thread==candidate.Thread && v.ListedTitle==title);
            if (w==null) {
                if (windows.Count>=MaxWindows) return;
                w=candidate;
                w.ListedTitle=title;
                windows.Add(w.Id,w);
            }
            w.ListedAge.Restart();
            app["window"]=w.Id;
            if (active) app["title"]=Clip(PublicText(title),240);
        }

        Map ListWindows(int? selected, CancellationToken cancel)
        {
            var rows = new List<Map>();
            IntPtr front = GetForegroundWindow();
            // No exceptions across the unmanaged callback boundary.
            var handles = new List<IntPtr>();
            EnumWindows((hwnd, state) => { handles.Add(hwnd); return !cancel.IsCancellationRequested; }, IntPtr.Zero);
            var candidates=new Dictionary<int,Window>();
            foreach (IntPtr hwnd in handles) {
                cancel.ThrowIfCancellationRequested();
                if (!IsWindowVisible(hwnd) || PrivateWindow(hwnd) ||
                    (DwmGetWindowAttribute(hwnd,14,out int cloaked,4)==0 && cloaked!=0)) continue;
                int thread = GetWindowThreadProcessId(hwnd,out int pid);
                if (pid <= 0 || thread == 0 || (selected.HasValue && pid != selected.Value)) continue;
                var w = new Window { Handle=hwnd, Pid=pid, Thread=thread };
                if (!selected.HasValue) {
                    // Only the foreground HWND disambiguates a multi-window process.
                    if (hwnd==front || !candidates.TryGetValue(pid,out Window previous)) candidates[pid]=w;
                    else if (previous?.Handle!=front) candidates[pid]=null;
                    continue;
                }
                try {
                    w.ListedTitle=w.Title;
                    rows.Add(Data("window",w.Id,"id",w.Id,"title",Clip(PublicText(w.ListedTitle),512),"focused",w.Front,
                        "minimized",IsIconic(hwnd),"frame",Frame(w.Frame)));
                    windows.Add(w.Id,w);
                    if (windows.Count>=MaxWindows) return Data("pid",pid,"windows",rows,"truncated",true);
                } catch (DeskError) { /* The window closed during enumeration. */ }
            }
            cancel.ThrowIfCancellationRequested();
            if (selected.HasValue) return Data("pid",selected.Value,"windows",rows);
            foreach (var old in windows.Values.Where(v=>v.ListedAge.Elapsed.TotalSeconds>=120).ToArray())
                windows.Remove(old.Id);
            foreach (var entry in candidates.OrderByDescending(pair=>pair.Value?.Handle==front)) {
                cancel.ThrowIfCancellationRequested();
                try {
                    using (var p=Process.GetProcessById(entry.Key)) {
                        var w=entry.Value;
                        bool active=w?.Handle==front && w.Front;
                        var app=Data("pid",entry.Key,"name",p.ProcessName,"active",active);
                        rows.Add(app);
                        if (w!=null && (active || w.Handle!=front)) AttachWindow(app,w,active);
                    }
                } catch (Exception) { /* A closing or inaccessible process. */ }
            }
            return Data("apps",rows);
        }

        internal static string Executable(string app)
        {
            string system = Environment.SystemDirectory;
            switch (app) {
                case "notepad": return Path.Combine(system,"notepad.exe");
                case "calculator": return Path.Combine(system,"calc.exe");
                case "paint": return Path.Combine(system,"mspaint.exe");
                case "explorer": return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe");
                case "edge": case "chrome": case "wechat":
                    string[] paths=app=="wechat" ? new[]{@"Tencent\Weixin\Weixin.exe",@"Tencent\WeChat\WeChat.exe"} :
                        new[]{app=="edge" ? @"Microsoft\Edge\Application\msedge.exe" : @"Google\Chrome\Application\chrome.exe"};
                    foreach (var folder in new[] { Environment.SpecialFolder.ProgramFiles,
                        Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.LocalApplicationData }) {
                        string root=Environment.GetFolderPath(folder);
                        if (root.Length<3 || root[1]!=':' || root[2]!='\\' || !Char.IsLetter(root[0])) continue;
                        foreach (string suffix in paths) {
                            string path=Path.Combine(root,suffix);
                            if (File.Exists(path)) return path;
                        }
                    }
                    throw new DeskError("ACTION_UNAVAILABLE",app=="wechat" ?
                        "WeChat not found in standard locations. Open it manually and use desk_apps." :
                        "Browser not found in standard locations. Try the default browser.");
                default: throw Invalid();
            }
        }

        static ProcessStartInfo PrepareLaunch(Map args,out string app)
        {
            string address = null;
            bool url = args.ContainsKey("url");
            app = url ? (args.ContainsKey("browser") ? (string)args["browser"] : "default") : (string)args["app"];
            if (url) {
                string raw = (string)args["url"];
                if (!Uri.TryCreate(raw,UriKind.Absolute,out Uri u) || (u.Scheme != "http" && u.Scheme != "https") ||
                    u.Host.Length == 0 || u.UserInfo.Length != 0 || raw.IndexOfAny(new[]{'"','\\'}) >= 0 ||
                    raw.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)) ||
                    (app != "default" && app != "chrome" && app != "edge")) throw Invalid();
                address = u.AbsoluteUri;
            }
            // Only the validated URI ever uses the registered system association.
            return url && app == "default" ? new ProcessStartInfo(address) { UseShellExecute=true } :
                new ProcessStartInfo(Executable(app), url ? "\"" + address + "\"" : "") { UseShellExecute=false };
        }

        Map Launch(Map args, CancellationToken cancel)
        {
            var start=PrepareLaunch(args,out string app);
            CheckPermission(cancel);
            int pid=StartApplication(start);
            var result = Data("launchRequested",true,"app",app,"next","Check desk_apps for the actual process and window. Use desk_windows if needed.");
            // Browsers and Store apps often hand off to an existing process.
            if (pid>0 && GetWindowThreadProcessId(GetForegroundWindow(),out int active)!=0 && active==pid)
                result["pid"]=active;
            return result;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct FlashInfo {
            public uint Size;
            public IntPtr Window;
            public uint Flags, Count, Timeout;
        }
        [DllImport("user32.dll")] static extern bool FlashWindowEx(ref FlashInfo info);

        Map Focus(Window w, CancellationToken cancel)
        {
            var watch=Stopwatch.StartNew();
            Func<Foreground.State> observe=()=>{
                CheckPermission(cancel);
                // Also revalidate the PID, thread, visibility and private-window guard.
                _=w.Frame;
                if (IsIconic(w.Handle)) return Foreground.State.Minimized;
                return w.Front ? Foreground.State.Front : Foreground.State.Background;
            };
            string mode=Foreground.Acquire(observe,()=>ShowWindowAsync(w.Handle,9),
                ()=>SetForegroundWindow(w.Handle),
                ()=>{
                    var flash=new FlashInfo { Size=(uint)Marshal.SizeOf(typeof(FlashInfo)),
                        Window=w.Handle, Flags=2, Count=3, Timeout=0 }; // FLASHW_TRAY
                    FlashWindowEx(ref flash);
                },()=>watch.ElapsedMilliseconds,ms=>cancel.WaitHandle.WaitOne(ms),cancel);
            cancel.ThrowIfCancellationRequested();
            // Querying UIA can also initialize Chromium's accessibility provider.
            Element.FromHandle(w.Handle);
            var frame=w.Frame;
            cancel.ThrowIfCancellationRequested();
            if (!w.Front) throw new DeskError("FOCUS_CHANGED","Target lost focus during verification. Inspect the chosen window again.");
            return Data("window",w.Id,"pid",w.Pid,"focused",true,"frame",Frame(frame),
                "activation",mode,"elapsedMs",watch.ElapsedMilliseconds);
        }

        // Fetch metadata together. Do not request Value until the password flag is known.
        static CacheRequest Metadata(string mode="full")
        {
            var request = new CacheRequest { TreeScope=TreeScope.Element };
            request.Add(Element.IsPasswordProperty);
            if (mode=="ancestor") {
                request.TreeFilter=Automation.RawViewCondition;
                return request;
            }
            request.Add(Element.IsOffscreenProperty);
            if (mode!="group") request.Add(Element.BoundingRectangleProperty);
            if (mode=="mask") return request;
            request.Add(Element.NameProperty);
            request.Add(Element.ControlTypeProperty);
            request.Add(Element.IsEnabledProperty);
            if (mode=="tabs") {
                request.Add(Element.IsSelectionItemPatternAvailableProperty);
                request.Add(SelectionItemPattern.IsSelectedProperty);
            } else if (mode=="full") {
                request.Add(Element.IsKeyboardFocusableProperty);
                request.Add(Element.IsInvokePatternAvailableProperty);
                request.Add(Element.IsTogglePatternAvailableProperty);
                request.Add(Element.IsSelectionItemPatternAvailableProperty);
            }
            return request;
        }
        static bool Same(Element a, Element b) => a != null && b != null && Automation.Compare(a,b);
        static bool InWindow(Element element, Snapshot s)
        {
            // Renderer descendants can have another PID. Require the actual UIA ancestor,
            // and reject protected ancestors (including children of password controls).
            // Fetch each ancestor's protection flag with this live parent lookup.
            // The starting element may carry stale inspection metadata.
            var metadata=Metadata("ancestor");
            for (int depth=0; depth<64 && element!=null; depth++) {
                if (depth==0 ? element.Current.IsPassword : element.Cached.IsPassword) return false;
                if (Same(element,s.Root)) return true;
                element = TreeWalker.RawViewWalker.GetParent(element,metadata);
            }
            return false;
        }
        static bool InFrame(Rect frame,Snapshot s) => !frame.IsEmpty && frame.Width>0 && frame.Height>0 &&
            s.Frame.IntersectsWith(frame);

        static Node VisibleInfo(Element e, Snapshot s, bool web)
        {
            var info = e.Cached;
            var n = new Node { Element=e, Role=info.ControlType, Frame=info.BoundingRectangle,
                Secure=info.IsPassword, Enabled=info.IsEnabled, Offscreen=info.IsOffscreen };
            n.Web = web || n.Role == ControlType.Document;
            n.Visible = !n.Offscreen && InFrame(n.Frame,s);
            n.Label = n.Secure ? "[secure]" : (info.Name ?? "");
            return n;
        }
        static Node Describe(Element e, Snapshot s, bool web)
        {
            var n=VisibleInfo(e,s,web);
            if (n.Secure || !n.Enabled || !n.Visible) return n;
            n.Focusable=e.Cached.IsKeyboardFocusable;
            if (true.Equals(e.GetCachedPropertyValue(Element.IsInvokePatternAvailableProperty))) n.Press="invoke";
            else if (true.Equals(e.GetCachedPropertyValue(Element.IsTogglePatternAvailableProperty))) n.Press="toggle";
            else if (true.Equals(e.GetCachedPropertyValue(Element.IsSelectionItemPatternAvailableProperty))) n.Press="select";
            if (n.Press!=null) n.Actions.Add("press");
            if (n.Focusable) n.Actions.Add("focus");
            if (InputRole(n.Role) || n.Role==ControlType.Document) ReadValue(n);
            return n;
        }
        static void ReadValue(Node n,bool identityOnly=false)
        {
            var e=n.Element;
            if (e.TryGetCurrentPattern(ValuePattern.Pattern,out object pattern)) {
                var value = ((ValuePattern)pattern).Current;
                n.Editable = !value.IsReadOnly;
                if (identityOnly && n.Editable) return;
                n.Value = value.Value;
                if (n.Editable && n.Value!=null && n.Value.Length<=512 && !IsUrl(n.Value) && PublicText(n.Value)==n.Value)
                    n.Actions.Add("setValue");
            } else if (e.TryGetCurrentPattern(TextPattern.Pattern,out object text)) {
                n.Editable = false.Equals(((TextPattern)text).DocumentRange.GetAttributeValue(TextPattern.IsReadOnlyAttribute));
            }
        }
        static bool IsUrl(string value) => Uri.TryCreate(value,UriKind.Absolute,out Uri uri) &&
            (uri.Scheme == "http" || uri.Scheme == "https");
        // Redact before clipping. URLs also appear inside prose and tab titles.
        static readonly System.Text.RegularExpressions.Regex Links =
            new System.Text.RegularExpressions.Regex(@"https?://[^\s<>""']+",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        static string PublicText(string text)
        {
            if (String.IsNullOrEmpty(text)) return text;
            if (text.IndexOf("://",StringComparison.Ordinal)>=0)
                return Links.Replace(text,match=>IsUrl(match.Value) ? PublicAddress(match.Value) : "[url]");
            return PublicAddress(text);
        }
        static string PublicAddress(string text)
        {
            if (!IsUrl(text)) {
                // Address bars can omit the scheme, regardless of UI language.
                if (String.IsNullOrEmpty(text) || (text.IndexOf('?')<0 && text.IndexOf('#')<0)) return text;
                string address="https://"+text;
                if (!IsUrl(address)) return text;
                var candidate=new Uri(address);
                if (!candidate.Host.Contains(".") && !candidate.IsLoopback && candidate.HostNameType!=UriHostNameType.IPv6)
                    return text;
                return candidate.GetComponents(UriComponents.Host | UriComponents.Port | UriComponents.Path,UriFormat.UriEscaped);
            }
            var uri = new Uri(text);
            return uri.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path,UriFormat.UriEscaped);
        }
        static void Validate(Snapshot s, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            if (s.Age.Elapsed.TotalSeconds >= 120 || !s.Window.Front || s.Frame != s.Window.Frame ||
                s.Window.Title != s.Title || !Same(Element.FromHandle(s.Window.Handle),s.Root) || s.Root.Current.IsPassword)
                throw new DeskError("STALE_WINDOW","Window or focus changed. Inspect again.");
            foreach (var page in s.Pages) {
                cancel.ThrowIfCancellationRequested();
                if (!InWindow(page.Element,s) || page.Element.Current.IsOffscreen ||
                    page.Element.Current.Name != page.Label) throw Changed();
                if (page.Value!=null && (!page.Element.TryGetCurrentPattern(ValuePattern.Pattern,out object pattern) ||
                    ((ValuePattern)pattern).Current.Value != page.Value)) throw Changed();
            }
            if (!s.Window.Front) throw Changed();
        }
        static Node Verify(Node old, Snapshot s, string expectedValue=null)
        {
            if (old.Secure || !old.Enabled || !InWindow(old.Element,s)) throw Changed();
            var n = s.TabsOnly ? TabInfo(old.Element.GetUpdatedCache(Metadata("tabs")),s) :
                Describe(old.Element.GetUpdatedCache(Metadata()),s,old.Web);
            if (n.Secure || !n.Enabled || !n.Visible || n.Label != old.Label || n.Frame != old.Frame ||
                n.Role != old.Role || n.Press != old.Press || n.Selected != old.Selected) throw Changed();
            if ((expectedValue ?? old.Value) != n.Value) throw new DeskError("FIELD_CHANGED","The field changed. Inspect before replacing or typing.");
            return n;
        }

        Map Inspect(Window w, Map args, CancellationToken cancel, out Snapshot observed)
        {
            if (!w.Front) throw new DeskError("FOCUS_CHANGED","Prompt the user to switch to this specific window during desk_focus, then inspect again.");
            string mode=args.ContainsKey("mode") ? (string)args["mode"] : "full";
            int limit = args.ContainsKey("limit") ? (int)args["limit"] : 180;
            if (mode=="read" || mode=="rows" || mode=="tabs") {
                // The renderer may replace the document during a tab transition.
                // Discard the entire partial read and retry only a cheap, read-only query.
                var clock=Stopwatch.StartNew();
                try { return CompactInspect(w,mode,limit,cancel,out observed); }
                catch (DeskError error) when (mode=="read" && clock.ElapsedMilliseconds<800 &&
                    (error.Code=="STALE_WINDOW" || error.Code=="TARGET_CHANGED") && w.Front) {
                    cancel.WaitHandle.WaitOne(100);
                    CheckPermission(cancel);
                    if (!w.Front) throw;
                    var fresh=CompactInspect(w,mode,limit,cancel,out observed);
                    fresh["retried"]=true;
                    fresh["elapsedMs"]=clock.ElapsedMilliseconds;
                    return fresh;
                }
            }
            bool preview = args.ContainsKey("previewNodes");
            bool searchOnly = mode=="search";
            bool early = searchOnly && !preview && !(args.ContainsKey("requireComplete") && (bool)args["requireComplete"]);
            bool fieldOnly=args.ContainsKey("fieldOnly") && (bool)args["fieldOnly"];
            int budget = preview ? (int)args["previewNodes"] : 1500;
            if (searchOnly) limit=Math.Min(limit,12);
            var s = new Snapshot { SearchOnly=searchOnly, Window=w, Frame=w.Frame, Title=w.Title, Root=Element.FromHandle(w.Handle), Focus=Element.FocusedElement };
            var metadata = Metadata();
            var walker = TreeWalker.ControlViewWalker;
            var queue = new Queue<Node>();
            var nodes = new List<Node>();
            queue.Enqueue(new Node { Element=s.Root });
            bool truncated = false, found = false;
            int visited = 0;
            while (queue.Count>0) {
                cancel.ThrowIfCancellationRequested();
                if (s.Age.ElapsedMilliseconds >= 5000) { truncated=true; break; }
                var parent = queue.Dequeue();
                try {
                    for (var child=walker.GetFirstChild(parent.Element,metadata); child!=null;
                         child=walker.GetNextSibling(child,metadata)) {
                        cancel.ThrowIfCancellationRequested();
                        if (visited>=budget || s.Age.ElapsedMilliseconds>=5000) { truncated=true; break; }
                        visited++;
                        Node n = Describe(child,s,parent.Web);
                        if (n.Secure) s.Protected.Add(n);
                        if (n.Web && n.Role==ControlType.Button) s.WebButton=true;
                        n.Parent = parent;
                        if (n.Visible) {
                            s.Layout.Add(n);
                            if (n.Role == ControlType.Document && !n.Editable && !n.Secure && n.Enabled && !parent.Web)
                                s.Pages.Add(n);
                        }
                        if (!preview) s.Search.Observe(n);
                        if (searchOnly ? SearchRole(n)!=null :
                            n.Label.Length>0 || n.Actions.Count>0 || n.Value!=null || Same(child,s.Focus)) nodes.Add(n);
                        if (!n.Secure) queue.Enqueue(n);
                        // Automatic selection needs a complete scan. On large pages
                        // stop at a useful pair and hand the decision to the caller.
                        if (searchOnly && !fieldOnly && visited>=(early ? 80 : 320) && s.Search.Find(s,cancel)) { found=true; break; }
                    }
                } catch (ElementNotAvailableException) { truncated=true; }
                  catch (InvalidOperationException) { truncated=true; }
                if (found || visited>=budget) { truncated=true; break; }
            }
            s.Incomplete=truncated;
            if (!preview) s.Search.Find(s,cancel);
            // Keep both halves of each verified pair together before applying
            // the output row limit. Only return IDs belonging to displayed rows.
            var paired=s.Search.Pairs.SelectMany(pair=>new[]{pair.Key,pair.Value});
            var ordered=paired.Concat(nodes.OrderBy(n => SearchRole(n)!=null ? -2 : Same(n.Element,s.Focus) ? -1 :
                (n.Visible ? 0 : 8) + (n.Web ? 0 : 4) + (n.Actions.Count>0 ? 0 : 1))).Distinct();
            var ids=new Dictionary<Node,string>();
            var rows = new List<Map>();
            foreach (var n in ordered.Take(limit)) {
                var row = Data("role",n.Role.ProgrammaticName.Replace("ControlType.",""),
                    "label",Clip(PublicText(n.Label),240),"enabled",n.Enabled,"secure",n.Secure,
                    "visible",n.Visible,"focused",Same(n.Element,s.Focus));
                if (!searchOnly && !n.Frame.IsEmpty) row["frame"]=Frame(n.Frame,s.Frame.Left,s.Frame.Top);
                if (n.Value!=null && (n.Role != ControlType.Document || n.Editable || IsUrl(n.Value))) {
                    string shown = PublicText(n.Value);
                    row["value"] = Clip(shown,512);
                    if (shown != n.Value) row["valueRedacted"]=true;
                    if (shown.Length>512) row["valueTruncated"]=true;
                }
                if (!preview) {
                    string id = Token();
                    row["id"]=id;
                    ids.Add(n,id);
                    if (!searchOnly) row["actions"]=n.Actions;
                    string role = SearchRole(n);
                    if (role!=null) {
                        row["searchRole"]=role;
                        if (role=="field" && n.Web) row["origin"]=FieldOrigin(n);
                        if (n.Parent?.Role!=ControlType.Document && !string.IsNullOrWhiteSpace(n.Parent?.Label))
                            row["group"]=Clip(PublicText(n.Parent.Label),80);
                    }
                    if (n.Actions.Count>0) s.Controls.Add(id,n);
                }
                rows.Add(row);
            }
            Validate(s,cancel);
            observed=s;
            var pairs=s.Search.Pairs.Where(pair=>ids.ContainsKey(pair.Key) && ids.ContainsKey(pair.Value))
                .Select(pair=>Data("field",ids[pair.Key],"button",ids[pair.Value])).ToArray();
            var result = Data("mode",searchOnly ? "search" : "full","searchPairs",pairs,
                "searchPairCount",s.Search.Pairs.Count,"searchAmbiguous",preview || truncated || s.Search.Ambiguous,
                "window",w.Id,"pid",w.Pid,"title",Clip(PublicText(s.Title),512),"frame",Frame(s.Frame),
                "controls",rows,"truncated",truncated || rows.Count<nodes.Count,"traversalTruncated",truncated,
                "visitedNodes",visited,"elapsedMs",s.Age.ElapsedMilliseconds,"preview",preview);
            var page=s.Pages.Count==1 && IsUrl(s.Pages[0].Value) ? s.Pages[0] : null;
            result["pageIdentity"] = s.Pages.Count>1 ? "ambiguous" : page==null ? "unavailable" : "observed";
            if (page!=null) result["url"]=Clip(PublicText(page.Value),1024);
            if (!preview) {
                latest=s;
                result["snapshot"]=s.Id;
            }
            return result;
        }

        Map Act(Snapshot s, Map args, CancellationToken cancel)
        {
            string id = (string)args["id"], action = (string)args["action"];
            if (!s.Controls.TryGetValue(id,out Node old) || !old.Actions.Contains(action)) throw Unavailable();
            var n = Verify(old,s);
            if (!n.Actions.Contains(action)) throw Unavailable();
            var e = n.Element;
            Action send;
            if (action=="focus") send=e.SetFocus;
            else if (action=="setValue") {
                var value = (ValuePattern)e.GetCurrentPattern(ValuePattern.Pattern);
                if (value.Current.IsReadOnly || value.Current.Value != old.Value) throw Changed();
                send=() => value.SetValue((string)args["text"]);
            }
            else if (n.Press=="invoke") send=((InvokePattern)e.GetCurrentPattern(InvokePattern.Pattern)).Invoke;
            else if (n.Press=="toggle") send=((TogglePattern)e.GetCurrentPattern(TogglePattern.Pattern)).Toggle;
            else if (n.Press=="select") send=((SelectionItemPattern)e.GetCurrentPattern(SelectionItemPattern.Pattern)).Select;
            else throw Unavailable();
            Validate(s,cancel);
            if (e.Current.IsPassword || !s.Window.Front) throw Changed();
            CheckPermission(cancel);
            try { send(); }
            catch (Exception) { throw new DeskError("ACTION_FAILED","The application did not confirm the action. Inspect before retrying.","unknown"); }
            return Data("accepted",true,"action",action,"id",id);
        }
    }
}

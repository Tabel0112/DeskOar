"""Offline UIA fixtures for the actual MCP, dispatch and search code.
Run python3 -B tests/forms.py [path-to-mono]. Uses the compiler settings of build.py.
No native windows, keyboard, network traffic, config or installed service are used.
"""
import json
import os
import subprocess
import sys
import tempfile
from contextlib import contextmanager
from pathlib import Path
from protocol import server

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from toolchain import compiler
QUERY = "星空"
ORIGIN = "https://example.invalid"

# Only OS-facing boundaries are replaced. Fail loudly on an unexpected fallback.
SHIM = r"""
using System;
using System.Linq;
using System.IO;
using System.Drawing;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;
namespace DeskOar {

class Rect {
    public double X,Y,Width=50,Height=24;
    public bool IsEmpty=>false;
    public double Left=>X;
    public double Top=>Y;
    public bool IntersectsWith(Rect r)=>X<=r.X+r.Width && Y<=r.Y+r.Height &&
        r.X<=X+Width && r.Y<=Y+Height;
}
class ControlType {
    public string ProgrammaticName;
    ControlType(string type){ ProgrammaticName="ControlType."+type; }
    public static ControlType Edit=new ControlType("Edit"), ComboBox=new ControlType("ComboBox"),
        Button=new ControlType("Button"), Document=new ControlType("Document"), Pane=new ControlType("Pane"),
        Hyperlink=new ControlType("Hyperlink"), Text=new ControlType("Text"), ListItem=new ControlType("ListItem"),
        DataItem=new ControlType("DataItem"), TabItem=new ControlType("TabItem");
}
class ValuePattern {
    public static object Pattern=new object();
    public string Value;
    public bool IsReadOnly;
    string pending;
    int delay;
    public ValuePattern Current {
        get {
            if (pending!=null && --delay==0) { Value=pending; pending=null; }
            return this;
        }
    }
    public void SetValue(string v) {
        Fixture.writes++;
        if (Fixture.mode=="delayedEcho" || Fixture.mode=="noEcho") {
            pending=v; delay=Fixture.mode=="noEcho" ? 1000 : 3;
            return;
        }
        Value=v;
        if(Fixture.mode=="newButton") Fixture.group.Add(ControlType.Button,"搜索");
        if(Fixture.mode=="focusStolen") Element.FocusedElement=Fixture.doc;
        if(Fixture.mode=="rewritten") Value=v+"!";
        if(Fixture.mode=="navigated") Fixture.doc.value.Value+="other";
    }
}
class TextPattern {
    public static object Pattern=new object(),IsReadOnlyAttribute=new object();
    public TextPattern DocumentRange=>this;
    public object GetAttributeValue(object key)=>true;
}
enum ToggleState {On,Off}
class TogglePattern {
    public static object Pattern=new object();
    public TogglePattern Current=>this;
    public ToggleState ToggleState=>ToggleState.Off;
    public void Toggle(){ throw new Exception(); }
}
class SelectionItemPattern {
    public static object Pattern=new object();
    public SelectionItemPattern Current=>this;
    public static int IsSelectedProperty=4;
    public Element element;
    public void Select(){ element.selected=true; Fixture.selections++; }
}
class InvokePattern {
    public static object Pattern=new object();
    public void Invoke() {
        Fixture.invokes++;
        string title=Fixture.field.value.Value+" 观测指南";
        var doc=Fixture.doc;
        switch(Fixture.mode) {
            case "titleAfter": doc.value.Value="https://example.invalid/after"; goto case "result";
            case "providerTransient": case "providerPermanent":
            case "result": doc.Add(ControlType.Hyperlink,title); break;
            case "native": doc.Add(ControlType.ListItem,title); break;
            case "replaced": doc.IsOffscreen=true; break;
            case "delayed": case "loading": Fixture.StartLoading(title); break;
            case "rootChanged": Element.root=new Element(); break;
            case "sameOrigin": doc.value.Value="https://EXAMPLE.invalid:443/results?q=test"; goto case "result";
            case "foreign": doc.value.Value="https://example.invalid.other.invalid/"; goto case "result";
            case "scheme": doc.value.Value="http://example.invalid/"; goto case "result";
            case "port": doc.value.Value="https://example.invalid:444/"; goto case "result";
            case "credentials": doc.value.Value="https://user@example.invalid/"; goto case "result";
            case "twoPages":
                Element.root.Add(ControlType.Document,"Other","https://example.invalid/other");
                goto case "result";
            case "frame":
                doc.Add(ControlType.Document,"Frame","https://other.invalid/").Add(ControlType.Hyperlink,title+" secret");
                break;

            case "lost": Fixture.front=false; break;
            case "cancelWait": Console.Error.WriteLine("invoked"); break;
            case "privateResult":
                var secret=Fixture.doc.Add(ControlType.Edit,"secret login","secret");
                secret.IsPassword=true;
                secret.Add(ControlType.Hyperlink,title+" secret");
                break;
            case "unknown": throw new Exception("secret");
        }
    }
}
class Element {
    public static Element root,FocusedElement;
    public static Element FromHandle(IntPtr hwnd){
        if (Fixture.invokes>0 && Fixture.mode.StartsWith("provider") &&
            (Fixture.slowScans==0 || Fixture.mode=="providerPermanent")) {
            Fixture.slowScans++;
            throw new ElementNotAvailableException();
        }
        return root;
    }
    public Element first,last,next,parent;
    public Rect BoundingRectangle=new Rect();
    public ControlType ControlType;
    public bool selected,IsPassword,IsEnabled=true,IsOffscreen,IsKeyboardFocusable=true;
    public string Name;
    public ValuePattern value;
    public Element Cached=>this;
    public Element Current=>this;
    public Element GetUpdatedCache(int m)=>this;
    public void SetFocus(){ FocusedElement=this; }
    public Element Add(ControlType type,string name,string val=null) {
        var e=new Element{ControlType=type,Name=name,parent=this};
        if(val!=null)e.value=new ValuePattern{Value=val,IsReadOnly=type==ControlType.Document};
        if(first==null)first=e; else last.next=e;
        last=e;
        return e;
    }
    public object GetCurrentPattern(object type){
        if(type==SelectionItemPattern.Pattern) return new SelectionItemPattern{element=this};
        if(type==InvokePattern.Pattern) return new InvokePattern();
        if(ControlType!=ControlType.Document) Fixture.valueRequests++;
        return value;
    }
    public bool TryGetCurrentPattern(object key,out object result){result=GetCurrentPattern(key);return result!=null;}
    public static int IsInvokePatternAvailableProperty=1,IsTogglePatternAvailableProperty=2,IsSelectionItemPatternAvailableProperty=3;
    public object GetCachedPropertyValue(int key,bool ignoreDefault=false){
        if(key==4)return selected;
        if(key==3)return ControlType==ControlType.TabItem;
        return key==1 && (ControlType==ControlType.Button || ControlType==ControlType.Hyperlink);
    }
}
class ElementNotAvailableException:Exception{}
class TreeWalker {
    public static TreeWalker ControlViewWalker=new TreeWalker(),RawViewWalker=new TreeWalker();
    public Element GetFirstChild(Element e,int m){
        Fixture.steps++;
        if(e==Element.root && Fixture.mode=="slowRead"){
            Fixture.slowScans++;
            Thread.Sleep(160);
        }
        if(e==Element.root && Fixture.mode=="replaced" && Fixture.doc.IsOffscreen) {
            if(++Fixture.emptyPasses==2) {
                Fixture.doc=e.Add(ControlType.Document,"Results","https://example.invalid/results");
                Fixture.doc.Add(ControlType.DataItem,Fixture.field.value.Value+" 观测指南");
            }
        }
        if(e==Fixture.doc) Fixture.Refresh();
        return e.first;
    }
    public Element GetNextSibling(Element e,int m){
        Fixture.steps++;return e.next;
    }
    public Element GetParent(Element e,int metadata){Fixture.cachedParents++;return GetParent(e);}
    public Element GetParent(Element e){Fixture.parents++;return e.parent;}
}
class Fixture:IDesktop {
    public static int steps,parents,cachedParents,slowScans,writes,invokes,enters,fallbacks,emptyPasses,selections,valueRequests;
    public static string mode;
    public static int titleReads;
    public static bool front=true;
    public static Element doc,group,field,tab;
    static Element loading,placeholder;
    static int reads;
    internal static void StartLoading(string title){
        placeholder=doc.Add(ControlType.Hyperlink,title+" secret");
        loading=doc.Add(ControlType.Text,mode=="delayed" ? "正在加载…" : "Loading results...");
    }
    internal static void Refresh(){
        if(loading==null || mode!="delayed" || ++reads<3) return;
        loading.IsOffscreen=true;
        placeholder.Name=field.value.Value+" 观测指南";
    }

    internal WindowsDesktop desktop;
    public Map Call(string name,Map args,CancellationToken cancel) {
        var result=desktop.Call(name,args,cancel);
        if(name=="status") {
            result["slowScans"]=slowScans; result["cachedParents"]=cachedParents; result["steps"]=steps; result["parents"]=parents; result["writes"]=writes;
            result["enters"]=enters; result["invokes"]=invokes; result["fallbacks"]=fallbacks;
            result["selections"]=selections; result["valueRequests"]=valueRequests;
        }
        if(name=="desk_inspect" && mode=="protectedParent") group.IsPassword=true;
        if(name=="desk_inspect" && mode=="beforeCapture") field.IsPassword=true;
        if(name=="desk_inspect" && mode=="changed") field.value.Value="user draft";
        if(name=="desk_inspect" && mode=="tabSelected") tab.selected=true;
        if(name=="desk_inspect" && mode=="tabChanged") tab.Name="different";
        if(name=="desk_inspect" && mode=="stalePage") doc.value.Value+="other";

        return result;
    }
    internal static void Create(string scenario) {
        mode=scenario;
        var root=Element.root=new Element{ControlType=ControlType.Pane,Name="Browser"};
        doc=mode=="native" ? root : root.Add(ControlType.Document,"Library","https://example.invalid/");
        if(mode=="protectedRoot")root.IsPassword=true;
        if(mode=="offscreenSecret"){
            var hidden=doc.Add(ControlType.Edit,"password");
            hidden.IsPassword=true; hidden.IsOffscreen=true;
        }
        if(mode=="read"){
            doc.value.Value="https://example.invalid/page?secret=a#secret";
            root.Add(ControlType.Text,"Browser chrome");
            doc.Add(ControlType.Text,"  标题  ");
            doc.Add(ControlType.Hyperlink,"标题");
            doc.Add(ControlType.Text,"https://example.invalid/article?secret=b");
            doc.Add(ControlType.Text,"example.invalid/other#secret");
            doc.Add(ControlType.Text,"详情(https://someone:secret@example.invalid/detail?secret=a) and https://example.invalid/#secret");
            doc.Add(ControlType.Text,"secret hidden").IsOffscreen=true;
            doc.Add(ControlType.Edit,"secret input","secret value").Add(ControlType.Text,"secret child");
            var secure=doc.Add(ControlType.Pane,"secret pane");
            secure.IsPassword=true;
            secure.Add(ControlType.Text,"secret protected");
        }
        if(mode=="outside"){
            var wrapper=doc.Add(ControlType.Pane,"secret");
            wrapper.BoundingRectangle.X=1800;
            wrapper.Add(ControlType.Text,"Visible child");
            doc.Add(ControlType.Text,"secret").BoundingRectangle.Width=0;
            return;
        }
        if(mode=="wideRow"){
            for(int i=0;i<4;i++) doc.Add(ControlType.Text,new string('a',500));
            return;
        }
        if(mode=="rows"){
            doc.Add(ControlType.Text,"$20").BoundingRectangle=new Rect{X=250,Y=40};
            doc.Add(ControlType.Text,"Package").BoundingRectangle=new Rect{X=7,Y=10};
            doc.Add(ControlType.Text,"$10").BoundingRectangle=new Rect{X=250,Y=8};
            doc.Add(ControlType.Text,"Package").BoundingRectangle=new Rect{X=7,Y=43};
            doc.Add(ControlType.Edit,"secret","secret").Add(ControlType.Text,"secret");
            doc.Add(ControlType.Text,"secret").IsPassword=true;
            return;
        }
        if(mode=="long")doc.Add(ControlType.Text,new string('a',511)+"😀");
        if(mode=="tabs" || mode=="tabChanged" || mode=="tabSelected" || mode=="stalePage") {
            var bar=root.Add(ControlType.Pane,"Tab strip");
            bar.Add(ControlType.TabItem,"初始页面").selected=true;
            tab=bar.Add(ControlType.TabItem,"https://example.invalid/next?secret=1");
            bar.Add(ControlType.TabItem,"secret hidden").IsOffscreen=true;
            bar.Add(ControlType.TabItem,"secret password").IsPassword=true;
            bar.Add(ControlType.TabItem,"Unavailable").IsEnabled=false;
            doc.Add(ControlType.TabItem,"secret web widget");
            if(mode=="tabs")for(int i=0;i<1500;i++) doc.Add(ControlType.Text,"Body"+i);
        }
        if(mode=="late") for(int i=0;i<190;i++) doc.Add(ControlType.Button,"项目"+i);
        group=doc.Add(ControlType.Pane,"Search group");
        var left=mode=="split" || mode=="wrapped" ? group.Add(ControlType.Pane,"Left") : group;
        var right=mode=="split" ? group.Add(ControlType.Pane,"Right") : group;
        field=left.Add(ControlType.Edit,mode=="placeholder"?"请输入搜索内容":"搜索框",
            mode=="prior"?"旧搜索词":mode=="same"?"星空":"");
        if(mode=="fieldOnly") return;
        if(mode=="outsideSubmit"){doc.Add(ControlType.Button,"Delete");return;}
        var button=right.Add(ControlType.Button,"搜索");
        if(mode=="danger") button.Name="Delete search history";
        if(mode=="masked" || mode=="duringCapture" || mode=="noBounds"){
            field.IsPassword=true;
            field.BoundingRectangle=new Rect{X=11.5,Y=15.25,Width=mode=="noBounds"?0:50,Height=30};
        }
        if(mode=="native"){field.Name="Search field";button.Name="Find";}
        if(mode=="noUrl")doc.value=null;
        if(mode=="redacted")field.value.Value="example.invalid/?token=fixture";
        if(mode=="sameTitle")doc.value.Value="https://example.invalid.other.invalid/search";
        if(mode=="multipleOrigins"){
            doc.value.Value="https://other.invalid/";
            var other=root.Add(ControlType.Document,"Library","https://example.invalid/");
            // The first document has the expected origin but no form.
            root.first=other;other.next=doc;doc.next=null;root.last=doc;
        }
        if(mode=="pageCredentials")doc.value.Value="https://user@example.invalid/";
        if(mode=="customPort")doc.value.Value="https://example.invalid:8443/index?section=maps";
        if(mode=="disabled")button.IsEnabled=false;
        if(mode=="hidden")group.Add(ControlType.Edit,"Hidden","").IsOffscreen=true;
        if(mode=="password")field.IsPassword=true;
        if(mode=="twoInputs")group.Add(ControlType.Edit,"搜索框","");
        if(mode=="duplicate")group.Add(ControlType.Button,"Search");
        if(mode=="oversize")for(int i=0;i<63;i++)group.Add(ControlType.Pane,"Item");
        if(mode=="twoForms"){
            var form=doc.Add(ControlType.Pane,"Other");
            form.Add(ControlType.Edit,"Search box","");
            form.Add(ControlType.Button,"Search");
        }
        if(mode=="oldResult")doc.Add(ControlType.Hyperlink,"星空 观测指南");
        if(mode=="dense")for(int i=0;i<160;i++){
            var card=doc.Add(ControlType.Pane,"Card"+i);
            for(int j=0;j<11;j++)card.Add(ControlType.Button,"项目 "+i+"-"+j);
        }
    }
}
internal sealed partial class WindowsDesktop:IDesktop {
    class Window {
        public bool Front=>Fixture.front && GetForegroundWindow()==Handle;
        public string Title=>(Fixture.mode=="transition" && ++Fixture.titleReads>1) ||
            (Fixture.mode=="titleAfter" && Fixture.invokes>0) ? "New tab" :
            Fixture.mode=="switched" ? "另一个标签页" : "模拟网页";
        public string ListedTitle="模拟网页";
        public Stopwatch ListedAge=Stopwatch.StartNew();
        public int Thread=1;
        public Rect Frame=new Rect{Width=1600,Height=900};
        public IntPtr Handle=new IntPtr(1);
        public int Pid=1;
        public string Id=Token();
    }
    static int Metadata(string mode="full")=>1;
    static void Ready(Snapshot s,CancellationToken c)=>c.ThrowIfCancellationRequested();
    static bool Same(Element a,Element b)=>a!=null && a==b;
    static Map Unexpected() { Fixture.fallbacks++; throw new DeskError("UNEXPECTED","Native fallback attempted"); }
    static string Folder(Environment.SpecialFolder folder)=>Fixture.mode=="unc" ? @"\\host\share" : @"C:\Program Files";
    static bool Exists(string path)=>path.EndsWith(Fixture.mode=="legacy" ? @"Tencent\WeChat\WeChat.exe" : @"Tencent\Weixin\Weixin.exe");
    static Map Launch(Map a,CancellationToken c){
        var start=PrepareLaunch(a,out string app);
        return Data("file",start.FileName,"args",start.Arguments,"shell",start.UseShellExecute);
    }

    static Map Focus(Window w,CancellationToken c)=>Unexpected();
    static IntPtr GetForegroundWindow()=>Fixture.mode.StartsWith("background")?IntPtr.Zero:new IntPtr(1);
    static int GetWindowThreadProcessId(IntPtr hwnd,out int pid){pid=Process.GetCurrentProcess().Id;return 1;}
    static bool PrivateWindow(IntPtr hwnd)=>false;
    static bool IsWindowVisible(IntPtr hwnd)=>true;
    static bool IsIconic(IntPtr hwnd)=>false;
    static int DwmGetWindowAttribute(IntPtr hwnd,int attr,out int cloaked,int size){cloaked=0;return 0;}
    static void EnumWindows(Func<IntPtr,IntPtr,bool> f,IntPtr state){
        f(new IntPtr(1),state);
        if(Fixture.mode.EndsWith("Many"))f(new IntPtr(2),state);
    }
    static Map Pointer(Snapshot s,Map a,CancellationToken c)=>Unexpected();
    static Map Keyboard(Snapshot s,Map a,CancellationToken c)=>Unexpected();
    static int Key(ushort vk,bool up=false)=>up ? -vk : vk;
    static void Post(int[] keys){
        if(!keys.SequenceEqual(new[]{13,-13}) || Element.FocusedElement!=Fixture.field) throw new Exception();
        Fixture.enters++;
    }
    Map Screenshot(Snapshot s,Map a,CancellationToken c){
        var region=a.ContainsKey("x") ? new Rectangle((int)a["x"],(int)a["y"],(int)a["width"],(int)a["height"]) :
            new Rectangle(0,0,1600,900);
        var masks=CaptureMasks(s,region,c);
        if(Fixture.mode=="duringCapture") Fixture.field.BoundingRectangle=new Rect{X=26};
        if(Fixture.mode=="newSecret") Fixture.field.IsPassword=true;
        CaptureMasks(s,region,c);
        return Data("redactedRegions",masks.Count,"masks",
            masks.Select(m=>new[]{m.Left,m.Top,m.Right,m.Bottom}).ToArray());
    }
    static void Main(string[] args) {
        Fixture.Create(args[0]);
        var desktop=new WindowsDesktop(()=>Fixture.mode!="revoked" || Fixture.invokes==0);
        desktop.windows.Add("w",new Window{Id="w"});
        Protocol.Run(new Fixture{ desktop=desktop });
    }
"""

def compile_fixture(directory):
    src = ROOT / "src"
    native = (src / "WindowsDesktop.cs").read_text(encoding="utf-8")
    # Keep the real snapshot lifecycle, dispatch, validation and inspection.
    section = native[native.index("        sealed class Node"):native.index("        internal static string Executable(")]
    launch = native[native.index("        internal static string Executable("):native.index("        Map Launch(")]
    section += launch.replace("Environment.GetFolderPath(", "Folder(").replace("File.Exists(", "Exists(")
    section += native[native.index("        static bool InWindow("):native.rindex("    }")]

    fixture = directory / "Fixture.cs"
    fixture.write_text(SHIM + section + "}}", encoding="utf-8")
    sources = [fixture, ROOT / "tests" / "DomStub.cs", src / "Protocol.cs", src / "SearchPolicy.cs", src / "Binding.cs"]
    for name in ["WindowSearch.cs", "SearchFlow.cs", "CompactInspect.cs", "Observation.cs", "CaptureMask.cs"]:
        code = (src / name).read_text(encoding="utf-8")
        code = code.replace("using System.Windows.Automation;", "").replace("using System.Windows;", "")
        code = code.replace("using Element = System.Windows.Automation.AutomationElement;", "")

        (directory / name).write_text(code, encoding="utf-8")
        sources.append(directory / name)

    exe = directory / "Forms.exe"
    refs, command = compiler()
    command += ["-noconfig", "-nostdlib+", "-langversion:7.3", "-nologo", "-optimize+", "-codepage:65001",
                "-nowarn:0649", "-out:" + str(exe)]
    command += ["-r:" + str(refs / (name + ".dll")) for name in
                ("mscorlib", "System", "System.Core", "System.Web.Extensions", "System.Web",
                 "System.Xml", "System.Runtime.Serialization", "System.Drawing")]
    subprocess.run(command + sources, check=True, timeout=60)
    return exe

@contextmanager
def session(command, scenario):
    with server(command + [scenario]) as c:
        c.rpc("initialize", dict(protocolVersion="2025-11-25", capabilities={},
                                 clientInfo=dict(name="fixture", version="1")))
        c.send("notifications/initialized", {})
        yield c
        assert c.call("status")["fallbacks"] == 0, scenario

def counts(c, writes, invokes):
    state = c.call("status")
    assert (state["writes"], state["invokes"]) == (writes, invokes), state

def inspect(c, mode="search", **kwargs):
    d = c.call("desk_inspect", window="w", mode=mode, **kwargs)
    assert d["mode"] == mode
    if mode == "search":
        assert len(d["controls"]) <= 12
        assert all("actions" not in row and row["searchRole"] in ("field", "button") for row in d["controls"])
    ids = {row["id"]: row for row in d["controls"]}
    for pair in d["searchPairs"]:
        assert ids[pair["field"]]["searchRole"] == "field"
        assert ids[pair["button"]]["searchRole"] == "button"
    return d

def submit(c, view=None, error=None, wait=0, origin=ORIGIN, **extra):
    target = dict(window="w") if view is None else dict(snapshot=view["snapshot"], **view["searchPairs"][0])
    if view is None and origin is not None:
        target["expectedOrigin"] = origin
    return c.call("desk_search", error, query=QUERY, waitMs=wait, **target, **extra)

def check_compact(command):
    with session(command, "outside") as c:
        for mode in ("read","rows"):
            d=c.call("desk_inspect",window="w",mode=mode)
            assert d.get("text", d.get("rows"))==["Visible child"] and not d["truncated"], d
    with session(command, "protectedParent") as c:
        d=inspect(c, "full")
        c.call("desk_action","TARGET_CHANGED",snapshot=d["snapshot"],id=d["searchPairs"][0]["button"],action="press")
        assert c.call("status")["cachedParents"]>0
        counts(c,0,0)
    with session(command, "slowRead") as c:
        d=c.call("desk_inspect",window="w",mode="read",waitFor="absent",waitMs=250)
        assert not d["matched"] and c.call("status")["slowScans"]==1
    print("PASS off-window parent, protected ancestor, no rescan beyond remaining budget")
    with session(command, "transition") as c:
        d=c.call("desk_inspect",window="w",mode="read")
        assert d["retried"] and d["title"]=="New tab" and "snapshot" not in d
        counts(c,0,0)
    with session(command, "read") as c:
        d = c.call("desk_inspect", window="w", mode="read")
        assert d["text"][:2] == ["标题", ORIGIN + "/article"] and "secret" not in str(d), d
        assert "Browser chrome" not in d["text"] and d["url"] == ORIGIN + "/page"
        assert not d["truncated"] and not {"snapshot", "controls", "id"} & d.keys()
        assert c.call("status")["valueRequests"] == 0
        full = inspect(c, "full")
        d = c.call("desk_inspect", window="w", mode="read", limit=1)
        assert d["text"] == ["标题"] and d["truncated"]
        c.call("desk_screenshot", "STALE_SNAPSHOT", snapshot=full["snapshot"])
    with session(command, "offscreenSecret") as c:
        d=c.call("desk_inspect",window="w")
        assert c.call("desk_screenshot",snapshot=d["snapshot"],x=0,y=0,width=10,height=10)["redactedRegions"]==0
    with session(command, "protectedRoot") as c:
        c.call("desk_inspect", "STALE_WINDOW", window="w", mode="read")
    with session(command, "long") as c:
        d = c.call("desk_inspect", window="w", mode="read")
        assert d["truncated"] and not d["traversalTruncated"] and d["text"][0] == "a"*511
    with session(command, "native") as c:
        d = c.call("desk_inspect", window="w", mode="read")
        assert "Find" in d["text"] and "Search field" not in d["text"]
    with session(command, "dense") as c:
        d = c.call("desk_inspect", window="w", mode="read", limit=15)
        assert len(d["text"]) == 15 and d["traversalTruncated"] and d["visitedNodes"] < 25
        assert c.call("status")["valueRequests"] == 0
        print("Dense fixture read:", d["visitedNodes"], "visited nodes for 15 labels")
    with session(command, "tabs") as c:
        tabs = lambda: c.call("desk_inspect", window="w", mode="tabs")
        d = tabs()
        assert not d["truncated"] and len(d["controls"]) == 3 and d["visitedNodes"] < 10, d
        assert "secret" not in str(d)
        initial, target, disabled = d["controls"]
        assert initial["selected"] and not target["selected"]
        assert target["actions"] == ["press"] and disabled["actions"] == []
        args = dict(snapshot=d["snapshot"], id=target["id"], action="press")
        assert c.call("desk_action", **args)["accepted"]
        c.call("desk_action", "STALE_SNAPSHOT", **args)
        assert tabs()["controls"][1]["selected"]
        c.call("desk_screenshot", "STALE_SNAPSHOT", snapshot=tabs()["snapshot"])
        d = tabs()
        c.call("desk_action", "ACTION_UNAVAILABLE", snapshot=d["snapshot"], id=d["controls"][0]["id"], action="focus")
        d = c.call("desk_inspect", window="w", mode="tabs", limit=1)
        assert d["truncated"] and len(d["controls"]) == 1
        assert c.call("status")["selections"] == 1
        counts(c, 0, 0)
    for mode in ("tabChanged", "tabSelected", "stalePage"):
        with session(command, mode) as c:
            d = c.call("desk_inspect", window="w", mode="tabs")
            c.call("desk_action", "TARGET_CHANGED", snapshot=d["snapshot"], id=d["controls"][1]["id"], action="press")
            assert c.call("status")["selections"] == 0
    print("PASS visible UIA labels, protected subtrees, tab-only selection, stale tab and document")

def check_apps(command):
    for mode in ("background", "backgroundMany", "activeMany"):
        with session(command, mode) as c:
            app, = c.call("desk_apps")["apps"]
            assert app["active"] == (mode == "activeMany")
            if mode == "backgroundMany":
                assert not {"window", "title"} & app.keys()
            else:
                assert app["window"] == c.call("desk_apps")["apps"][0]["window"]
                assert app.get("title") == ("模拟网页" if app["active"] else None)
            listing = c.call("desk_windows", pid=app["pid"])
            assert len(listing["windows"]) == (2 if mode.endswith("Many") else 1)
            if "window" in app:
                c.call("desk_inspect", "STALE_WINDOW", window=app["window"])
    for mode, filename in (("plain", "Weixin.exe"), ("legacy", "WeChat.exe")):
        with session(command, mode) as c:
            launch = c.call("desk_open_app", app="wechat")
            assert launch["file"].endswith(filename) and not launch["shell"] and launch["args"] == ""
    with session(command, "unc") as c:
        c.call("desk_open_app", "ACTION_UNAVAILABLE", app="wechat")
    print("PASS active and sole background window IDs, ambiguity, fixed WeChat launch paths")

def check_discovery(command):
    with session(command, "redacted") as c:
        d = inspect(c, "full")
        field = next(row for row in d["controls"] if row["role"] == "Edit")
        assert "token=fixture" not in str(d) and "setValue" not in field["actions"]
        assert not d["searchPairs"]
        counts(c, 0, 0)
    with session(command, "dense") as c:
        full = inspect(c, "full")
        compact = inspect(c)
        assert full["visitedNodes"] == 1500 and 80 <= compact["visitedNodes"] < full["visitedNodes"]
        for d in (full, compact):
            assert len(d["searchPairs"]) == 1 and d["traversalTruncated"] and d["searchAmbiguous"]
        size = lambda d: len(json.dumps(d, ensure_ascii=False, separators=(",", ":")).encode())
        assert size(compact) < size(full) // 10
        print("Dense fixture full / compact:", full["visitedNodes"], "/", compact["visitedNodes"],
              "visited nodes,", size(full), "/", size(compact), "JSON bytes")
        pending = submit(c)
        assert not pending["accepted"] and pending["resultState"] == "not_submitted"
        assert pending["visitedNodes"] == 320
        counts(c, 0, 0)
        assert submit(c, pending)["accepted"]
        counts(c, 1, 1)
    with session(command, "late") as c:
        assert not inspect(c, "full", limit=1)["searchPairs"]
        d = inspect(c, "full", limit=2)
        assert d["visitedNodes"] > 190 and len(d["searchPairs"]) == 1
        assert submit(c, d)["accepted"]
        submit(c, d, "STALE_SNAPSHOT")
        counts(c, 1, 1)
    with session(command, "plain") as c:
        d = inspect(c)
        c.call("desk_screenshot", "STALE_SNAPSHOT", snapshot=d["snapshot"])
        c.call("desk_action", "STALE_SNAPSHOT", snapshot=d["snapshot"],
               id=d["searchPairs"][0]["field"], action="setValue", text="not allowed")
        counts(c, 0, 0)
        d = inspect(c)
        assert submit(c, d)["resultState"] == "not_requested"
        counts(c, 1, 1)
    with session(command, "twoForms") as c:
        d = submit(c)
        assert not d["accepted"] and d["searchPairCount"] == len(d["searchPairs"]) == 2
        a, b = d["searchPairs"]
        c.call("desk_search", "SEARCH_UNAVAILABLE", snapshot=d["snapshot"],
               field=a["field"], button=b["button"], query=QUERY)
        counts(c, 0, 0)
        assert submit(c, inspect(c))["accepted"]
        counts(c, 1, 1)
    for scenario in ("hidden", "split", "password", "disabled", "noUrl", "pageCredentials", "twoInputs", "duplicate", "oversize"):
        with session(command, scenario) as c:
            d = submit(c)
            assert not d["accepted"] and not d["searchPairs"], (scenario, d)
            roles = {row["searchRole"]: row["id"] for row in d["controls"]}
            if "field" in roles and "button" in roles:
                c.call("desk_search", "SEARCH_UNAVAILABLE", snapshot=d["snapshot"], query=QUERY, **roles)
            counts(c, 0, 0)
    print("PASS pair selection, truncation, scoped handles, replay protection and ambiguous forms")

def check_origins(command):
    with session(command, "plain") as c:
        pending = submit(c, origin=None)
        assert pending["resultState"] == "not_submitted" and pending["code"] == "ORIGIN_REQUIRED"
        assert next(row for row in pending["controls"] if row["searchRole"] == "field")["origin"] == ORIGIN
        counts(c, 0, 0)
        assert submit(c, pending)["accepted"]
        submit(c, pending, "STALE_SNAPSHOT")
        counts(c, 1, 1)
    for scenario in ("sameTitle", "multipleOrigins", "customPort", "native"):
        with session(command, scenario) as c:
            pending = submit(c)
            assert not pending["accepted"] and pending["code"] == "ORIGIN_MISMATCH", pending
            assert pending["resultState"] == "not_submitted" and len(pending["searchPairs"]) == 1
            counts(c, 0, 0)
            if scenario == "multipleOrigins":
                assert pending["pageIdentity"]=="ambiguous" and "url" not in pending
                assert any(row.get("origin") == "https://other.invalid" for row in pending["controls"])
            if scenario == "customPort":
                assert submit(c, origin=ORIGIN + ":8443")["accepted"]
                counts(c, 1, 1)
    with session(command, "same") as c:
        for origin in ("http://example.invalid:443", ORIGIN + ":444", "https://other.invalid"):
            assert submit(c, origin=origin)["code"] == "ORIGIN_MISMATCH"
            counts(c, 0, 0)
        assert submit(c, origin="https://EXAMPLE.invalid:443/")["accepted"]
        counts(c, 0, 1)
    print("PASS explicit web origins, same-title tab switch, native isolation and snapshot selection")

def check_actions(command):
    with session(command, "switched") as c:
        submit(c, error="STALE_WINDOW")
        counts(c, 0, 0)
    for scenario in ("wrapped", "placeholder", "same"):
        with session(command, scenario) as c:
            d = submit(c)
            assert d["accepted"] and d["valueWritten"] == (scenario != "same")
            counts(c, int(scenario != "same"), 1)
    with session(command, "prior") as c:
        pending=submit(c)
        assert not pending["accepted"] and pending["code"]=="FIELD_NOT_EMPTY"
        assert any(row.get("value")=="旧搜索词" for row in pending["controls"])
        submit(c, pending, error="FIELD_NOT_EMPTY")
        submit(c, error="FIELD_CHANGED", expectedPrevious="旧搜索")
        counts(c, 0, 0)
        pending=submit(c)
        assert submit(c, pending, expectedPrevious="旧搜索词")["accepted"]
        counts(c, 1, 1)
    with session(command, "changed") as c:
        submit(c, inspect(c), "FIELD_CHANGED")
        counts(c, 0, 0)
    with session(command,"delayedEcho") as c:
        assert submit(c)["submitted"]
        counts(c,1,1)
    for scenario in ("newButton", "rewritten", "noEcho"):
        with session(command, scenario) as c:
            assert submit(c, error="SEARCH_PARTIAL")["outcome"] == "partial"
            counts(c, 1, 0)
    with session(command, "unknown") as c:
        d = submit(c, error="SEARCH_INVOKE_UNKNOWN")
        assert d["outcome"] == "unknown" and "secret" not in str(d)
        counts(c, 1, 1)
    print("PASS exact previous value, stale input, changed controls, partial and unknown outcomes")

def check_observation(command):
    # 120ms allows the first scan, but not an 80ms sleep plus a new scan.
    with session(command, "loading") as c:
        d=submit(c, wait=120)
        assert d["resultState"]=="loading" and not d["observationTruncated"], d
        counts(c,1,1)
    scenarios = {
        "native": "matches_visible", "replaced": "matches_visible",
        "result": "matches_visible", "delayed": "matches_visible", "sameOrigin": "matches_visible",
        "plain": "no_match_observed", "oldResult": "no_match_observed", "privateResult": "no_match_observed",
        "frame": "no_match_observed", "lost": "unconfirmed", "foreign": "unconfirmed",
        "scheme": "unconfirmed", "port": "unconfirmed", "credentials": "unconfirmed",
        "twoPages": "unconfirmed", "loading": "loading", "rootChanged": "observation_interrupted",
    }
    for scenario, expected in scenarios.items():
        with session(command, scenario) as c:
            d = submit(c, origin=None if scenario == "native" else ORIGIN,
                       wait=1200 if scenario in ("delayed", "replaced") else 300)
            assert d["accepted"] and not d["resultsVerified"] and d["resultState"] == expected, (scenario, d)
            assert d.get("items", []) == ([QUERY + " 观测指南"] if expected == "matches_visible" else []), d
            assert "secret" not in str(d)
            counts(c, 1, 1)
    with session(command, "stalePage") as c:
        view = inspect(c)
        submit(c, view, "TARGET_CHANGED")
        submit(c, view, "STALE_SNAPSHOT")
        counts(c, 0, 0)
    with session(command, "navigated") as c:
        submit(c, error="SEARCH_PARTIAL")
        counts(c, 1, 0)
    print("PASS delayed refresh, origin and document isolation, stale navigation, loading and one-shot dispatch")

def check_rows_and_capture(command):
    with session(command,"wideRow") as c:
        d=c.call("desk_inspect",window="w",mode="rows",limit=1)
        assert d["truncated"] and len(d["rows"][0])==1024
    with session(command, "rows") as c:
        view = c.call("desk_inspect", window="w", mode="rows", waitFor="PACKAGE | $20", waitMs=0)
        assert view["matched"] and view["rows"] == ["Package | $10", "Package | $20"], view
        one=c.call("desk_inspect",window="w",mode="rows",waitFor="Package | $10",limit=1,waitMs=0)
        assert one["rows"]==["Package | $10"] and one["matched"] and one["truncated"]
        assert not {"controls", "snapshot", "id"} & view.keys() and "secret" not in str(view)
        assert c.call("status")["valueRequests"] == 0
        read = c.call("desk_inspect", window="w", mode="read", waitFor="secret", waitMs=0)
        assert not read["matched"] and read["text"].count("Package") == 1
    with session(command, "masked") as c:
        snapshot = inspect(c, "full")["snapshot"]
        def masks(**kwargs):
            return c.call("desk_screenshot", snapshot=snapshot, **kwargs)["masks"]
        assert masks() == [[11,15,62,46]]
        assert masks(x=0,y=0,width=40,height=45) == [[11,15,40,45]]
        assert masks(x=62,y=15,width=50,height=40) == []
    for scenario in ("noBounds","beforeCapture","duringCapture","newSecret","dense"):
        with session(command, scenario) as c:
            snapshot = inspect(c, "full")["snapshot"]
            c.call("desk_screenshot","CAPTURE_UNAVAILABLE",snapshot=snapshot)
    print("PASS spatial rows, repeated labels, clipped masks, changed and uncertain capture protection")

def check_after(command):
    with session(command,"titleAfter") as c:
        view=inspect(c,"full")
        result=c.call("desk_action",snapshot=view["snapshot"],id=view["searchPairs"][0]["button"],
                      action="press",after="read",waitFor="观测指南",waitMs=0)
        assert result["matched"] and result["view"]["title"]=="New tab"
        assert result["view"]["url"]==ORIGIN+"/after"
        submit(c,error="STALE_WINDOW")
        counts(c,0,1)
    with session(command,"delayed") as c:
        d=submit(c,after="rows",waitFor="观测指南",wait=1200)
        assert d["matched"] and any("观测指南" in row for row in d["view"]["rows"])
        counts(c,1,1)
    for scenario,code in (("lost","FOCUS_CHANGED"),("revoked","PAUSED"),("foreign","TARGET_CHANGED")):
        with session(command,scenario) as c:
            d=submit(c,after="read",waitFor="观测指南")
            assert d["accepted"] and not d["matched"] and "view" not in d and d["observationError"]==code, d
            counts(c,1,1)
    for scenario,budget,failures in [("providerTransient",1200,1),("providerPermanent",1200,2),("providerTransient",0,1)]:
        with session(command,scenario) as c:
            view=inspect(c,"full")
            d=c.call("desk_action",snapshot=view["snapshot"],id=view["searchPairs"][0]["button"],
                     action="press",after="full",waitFor="观测指南",waitMs=budget)
            if scenario=="providerTransient" and budget:
                assert d["matched"] and d["view"]["retried"],d
            else:
                assert not d["matched"] and d["observationError"]=="DESKTOP_UNAVAILABLE" and "view" not in d,d
            assert c.call("status")["slowScans"]==failures,scenario
            counts(c,0,1)
    print("PASS bounded read recovery after UIA provider failure without replay")
    with session(command,"plain") as c:
        view=inspect(c,"full")
        action=dict(snapshot=view["snapshot"],id=view["searchPairs"][0]["button"],action="press")
        d=c.call("desk_action",**action,after="full",waitFor="missing",waitMs=0)
        assert not d["matched"] and d["view"]["snapshot"]!=view["snapshot"]
        fresh=d["view"]
        d=c.call("desk_action",snapshot=fresh["snapshot"],id=fresh["searchPairs"][0]["field"],
                 action="focus",after="read")
        assert "snapshot" not in d["view"]
        c.call("desk_action","STALE_SNAPSHOT",**action)
        counts(c,0,1)
    with session(command,"cancelWait") as c:
        c.send("tools/call",dict(name="desk_search",arguments=dict(window="w",expectedOrigin=ORIGIN,
               query=QUERY,after="read",waitFor="never",waitMs=5000)),999)
        assert c.err.get(timeout=5).strip()=="invoked"
        c.send("notifications/cancelled",dict(requestId=999))
        d=c.check(c.recv(999))
        assert d["accepted"] and d["observationError"]=="CANCELLED" and not d["matched"]
        counts(c,1,1)
    print("PASS fresh after handles, wait match and timeout, focus loss, revocation, foreign origin and cancellation")

def check_modes(command):
    for mode in ("live","enter"):
        for scenario in ("native","fieldOnly","prior"):
            with session(command,scenario) as c:
                options=dict(expectedPrevious="旧搜索词") if scenario=="prior" else {}
                d=submit(c,submit=mode,origin=None if scenario=="native" else ORIGIN,**options)
                assert d["accepted"] and d["submit"]==mode and d["submitted"]==(mode=="enter")
                assert c.call("status")["enters"]==int(mode=="enter")
                counts(c,1,0)
        for scenario in ("password","twoForms","duplicate","noUrl","multipleOrigins"):
            with session(command,scenario) as c:
                assert not submit(c,submit=mode)["accepted"]
                counts(c,0,0)
        with session(command,"fieldOnly") as c:
            assert submit(c,submit=mode,origin=None)["code"]=="ORIGIN_REQUIRED"
            assert submit(c,submit=mode,origin="https://other.invalid")["code"]=="ORIGIN_MISMATCH"
            counts(c,0,0)
        with session(command,"rewritten") as c:
            submit(c,submit=mode,error="SEARCH_PARTIAL")
            counts(c,1,0)
            assert c.call("status")["enters"]==0
    with session(command,"outsideSubmit") as c:
        submit(c,submit="enter",error="SEARCH_UNAVAILABLE")
        counts(c,0,0)
        assert c.call("status")["enters"]==0
    with session(command,"danger") as c:
        submit(c,submit="enter",error="SEARCH_UNAVAILABLE")
        counts(c,0,0)
    with session(command,"focusStolen") as c:
        submit(c,submit="enter",error="SEARCH_PARTIAL")
        counts(c,1,0)
        assert c.call("status")["enters"]==0
    print("PASS enter and live search, origin, readback, focus transfer and dangerous button rejection")

def check_batch(command):
    fill=dict(action="setValue",label="搜索框",text=QUERY)
    press=dict(action="press",label="搜索")
    focus=dict(action="focus",label="搜索框")
    with session(command,"native") as c:
        d=c.call("desk_batch",window="w",steps=[dict(action="press",label="Find")])
        assert d["completed"]==1
        counts(c,0,1)
    with session(command,"plain") as c:
        c.call("desk_batch","STALE_SNAPSHOT",window="w",steps=[press])
        for mode in ("tabs","search"):
            snap=c.call("desk_inspect",window="w",mode=mode)["snapshot"]
            c.call("desk_batch","STALE_SNAPSHOT",window="w",snapshot=snap,steps=[press])
        stale=inspect(c,"full")["snapshot"]
        inspect(c,"full")
        c.call("desk_batch","STALE_SNAPSHOT",window="w",snapshot=stale,steps=[press])
        counts(c,0,0)
    with session(command,"stalePage") as c:
        snap=inspect(c,"full")["snapshot"]
        d=c.call("desk_batch","TARGET_CHANGED",window="w",snapshot=snap,steps=[fill,press])
        assert d["completed"]==0 and "view" not in d
        c.call("desk_batch","STALE_SNAPSHOT",window="w",snapshot=snap,steps=[fill,press])
        counts(c,0,0)
    with session(command,"result") as c:
        snap=inspect(c,"full")["snapshot"]
        c.call("desk_batch","INVALID_ARGUMENT",window="w",snapshot=snap,steps=[fill,dict(press,extra=1)])
        counts(c,0,0)
        d=c.call("desk_batch",window="w",snapshot=snap,steps=[focus,fill,dict(press,waitFor="观测指南")])
        assert d["accepted"] and d["completed"]==3 and d["view"]["matched"] and "snapshot" not in d["view"]
        counts(c,1,1)
    cases=[
        ("prior",[fill],"FIELD_NOT_EMPTY",0,0,0),
        ("newButton",[fill,press],"ACTION_UNAVAILABLE",1,1,0),
        ("navigated",[fill,press],"TARGET_CHANGED",1,1,0),
        ("lost",[press,fill],"FOCUS_CHANGED",1,0,1),
        ("revoked",[press,fill],"PAUSED",1,0,1),
        ("unknown",[press,fill],"ACTION_FAILED",0,0,1),
        ("plain",[dict(press,waitFor="missing"),fill],"WAIT_TIMEOUT",1,0,1),
    ]
    for scenario,steps,code,done,writes,invokes in cases:
        with session(command,scenario) as c:
            snap=inspect(c,"full")["snapshot"]
            d=c.call("desk_batch",code,window="w",snapshot=snap,steps=steps)
            assert not d["accepted"] and d["completed"]==done and "secret" not in str(d)
            if done: assert d["outcome"]=="partial"
            if scenario=="unknown": assert d["outcome"]=="unknown"
            if scenario in ("navigated","lost","revoked"): assert "view" not in d
            counts(c,writes,invokes)
    print("PASS batch prevalidation, fresh resolution, empty-only writes, context changes and exact dispatch counts")

if __name__ == "__main__":
    codex = "--codex" in sys.argv
    if codex:
        sys.argv.remove("--codex")
    if not __debug__ or len(sys.argv) > 2:
        raise SystemExit(__doc__)
    runtime = sys.argv[1:]
    if not runtime and os.name != "nt":
        runtime = ["mono"]
    (ROOT / "build").mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="forms-", dir=ROOT / "build") as tmp:
        command = runtime + [str(compile_fixture(Path(tmp)))]
        check_rows_and_capture(command)
        check_after(command)
        check_modes(command)
        check_batch(command)
        check_compact(command)
        check_apps(command)
        check_discovery(command)
        check_origins(command)
        check_actions(command)
        check_observation(command)

        if codex:
            subprocess.run([sys.executable, "-B", ROOT/"tests/codex.py", *command, "result", "--fixture"],
                           timeout=75, check=True)

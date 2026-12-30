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
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;
namespace MacDesk {

class Rect {
    public double X,Y,Width=50,Height=24;
    public bool IsEmpty=>false;
    public double Left=>X;
    public double Top=>Y;
    public bool IntersectsWith(Rect r)=>true;
}
class ControlType {
    public string ProgrammaticName;
    ControlType(string type){ ProgrammaticName="ControlType."+type; }
    public static ControlType Edit=new ControlType("Edit"), ComboBox=new ControlType("ComboBox"),
        Button=new ControlType("Button"), Document=new ControlType("Document"), Pane=new ControlType("Pane"),
        Hyperlink=new ControlType("Hyperlink"), Text=new ControlType("Text"), ListItem=new ControlType("ListItem"),
        DataItem=new ControlType("DataItem");
}
class ValuePattern {
    public static object Pattern=new object();
    public string Value;
    public bool IsReadOnly;
    public ValuePattern Current=>this;
    public void SetValue(string v) {
        Value=v; Fixture.writes++;
        if(Fixture.mode=="newButton") Fixture.group.Add(ControlType.Button,"搜索");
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
    public bool IsSelected=>false;
    public void Select(){ throw new Exception(); }
}
class InvokePattern {
    public static object Pattern=new object();
    public void Invoke() {
        Fixture.invokes++;
        string title=Fixture.field.value.Value+" 观测指南";
        var doc=Fixture.doc;
        switch(Fixture.mode) {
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
    public static Element FromHandle(IntPtr hwnd)=>root;
    public Element first,last,next,parent;
    public Rect BoundingRectangle=new Rect();
    public ControlType ControlType;
    public bool IsPassword,IsEnabled=true,IsOffscreen,IsKeyboardFocusable=true;
    public string Name;
    public ValuePattern value;
    public Element Cached=>this;
    public Element Current=>this;
    public Element GetUpdatedCache(int m)=>this;
    public Element Add(ControlType type,string name,string val=null) {
        var e=new Element{ControlType=type,Name=name,parent=this};
        if(val!=null)e.value=new ValuePattern{Value=val,IsReadOnly=type==ControlType.Document};
        if(first==null)first=e; else last.next=e;
        last=e;
        return e;
    }
    public object GetCurrentPattern(object type)=>type==InvokePattern.Pattern?(object)new InvokePattern():value;
    public bool TryGetCurrentPattern(object key,out object result){result=GetCurrentPattern(key);return result!=null;}
    public static int IsInvokePatternAvailableProperty=1,IsTogglePatternAvailableProperty=2,IsSelectionItemPatternAvailableProperty=3;
    public bool GetCachedPropertyValue(int key)=>key==1 && (ControlType==ControlType.Button || ControlType==ControlType.Hyperlink);
}
class ElementNotAvailableException:Exception{}
class TreeWalker {
    public static TreeWalker ControlViewWalker=new TreeWalker(),RawViewWalker=new TreeWalker();
    public Element GetFirstChild(Element e,int m){
        Fixture.steps++;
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
    public Element GetParent(Element e){Fixture.parents++;return e.parent;}
}
class Fixture:IDesktop {
    public static int steps,parents,writes,invokes,fallbacks,emptyPasses;
    public static string mode;
    public static bool front=true;
    public static Element doc,group,field;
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
            result["steps"]=steps; result["parents"]=parents; result["writes"]=writes;
            result["invokes"]=invokes; result["fallbacks"]=fallbacks;
        }
        if(name=="desk_inspect" && mode=="changed") field.value.Value="user draft";
        if(name=="desk_inspect" && mode=="stalePage") doc.value.Value+="other";

        return result;
    }
    internal static void Create(string scenario) {
        mode=scenario;
        var root=Element.root=new Element{ControlType=ControlType.Pane,Name="Browser"};
        doc=mode=="native" ? root : root.Add(ControlType.Document,"Library","https://example.invalid/");
        if(mode=="late") for(int i=0;i<190;i++) doc.Add(ControlType.Button,"项目"+i);
        group=doc.Add(ControlType.Pane,"Search group");
        var left=mode=="split" || mode=="wrapped" ? group.Add(ControlType.Pane,"Left") : group;
        var right=mode=="split" ? group.Add(ControlType.Pane,"Right") : group;
        field=left.Add(ControlType.Edit,mode=="placeholder"?"请输入搜索内容":"搜索框",
            mode=="prior"?"旧搜索词":mode=="same"?"星空":"");
        var button=right.Add(ControlType.Button,"搜索");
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
        public bool Front=>Fixture.front;
        public string Title=>Fixture.mode=="switched" ? "另一个标签页" : "模拟网页";
        public string ListedTitle="模拟网页";
        public Stopwatch ListedAge=Stopwatch.StartNew();
        public int Thread=1;
        public Rect Frame=new Rect{Width=1600,Height=900};
        public IntPtr Handle=new IntPtr(1);
        public int Pid=1;
        public string Id="w";
    }
    static int Metadata()=>1;
    static void Ready(Snapshot s,CancellationToken c)=>c.ThrowIfCancellationRequested();
    static bool Same(Element a,Element b)=>a!=null && a==b;
    static Map Unexpected() { Fixture.fallbacks++; throw new DeskError("UNEXPECTED","Native fallback attempted"); }
    static Map Launch(Map a,CancellationToken c)=>Unexpected();

    static Map Focus(Window w,CancellationToken c)=>Unexpected();
    static IntPtr GetForegroundWindow()=>new IntPtr(1);
    static int GetWindowThreadProcessId(IntPtr hwnd,out int pid){pid=Process.GetCurrentProcess().Id;return 1;}
    static bool PrivateWindow(IntPtr hwnd)=>false;
    static bool IsWindowVisible(IntPtr hwnd)=>true;
    static bool IsIconic(IntPtr hwnd)=>false;
    static int DwmGetWindowAttribute(IntPtr hwnd,int attr,out int cloaked,int size){cloaked=0;return 0;}
    static void EnumWindows(Func<IntPtr,IntPtr,bool> f,IntPtr state){f(new IntPtr(1),state);}
    static Map Act(Snapshot s,Map a,CancellationToken c)=>Unexpected();
    static Map Pointer(Snapshot s,Map a,CancellationToken c)=>Unexpected();
    static Map Keyboard(Snapshot s,Map a,CancellationToken c)=>Unexpected();
    static Map Screenshot(Snapshot s,CancellationToken c)=>Unexpected();
    static void Main(string[] args) {
        Fixture.Create(args[0]);
        var desktop=new WindowsDesktop(()=>true);
        desktop.windows.Add("w",new Window());
        Protocol.Run(new Fixture{ desktop=desktop });
    }
"""

def compile_fixture(directory):
    src = ROOT / "src"
    native = (src / "WindowsDesktop.cs").read_text(encoding="utf-8")
    # Keep the real snapshot lifecycle, dispatch, validation and inspection.
    section = native[native.index("        sealed class Node"):native.index("        static string Executable(")]
    section += native[native.index("        static bool InWindow("):native.index("        static Map Act(")]

    fixture = directory / "Fixture.cs"
    fixture.write_text(SHIM + section + "}}", encoding="utf-8")
    sources = [fixture, src / "Protocol.cs", src / "SearchPolicy.cs", src / "Binding.cs"]
    for name in ["WindowSearch.cs", "SearchFlow.cs"]:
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
                 "System.Xml", "System.Runtime.Serialization")]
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
                assert pending["url"] == ORIGIN + "/"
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
    for scenario in ("newButton", "rewritten"):
        with session(command, scenario) as c:
            assert submit(c, error="SEARCH_PARTIAL")["outcome"] == "partial"
            counts(c, 1, 0)
    with session(command, "unknown") as c:
        d = submit(c, error="SEARCH_INVOKE_UNKNOWN")
        assert d["outcome"] == "unknown" and "secret" not in str(d)
        counts(c, 1, 1)
    print("PASS exact previous value, stale input, changed controls, partial and unknown outcomes")

def check_observation(command):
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
        check_discovery(command)
        check_origins(command)
        check_actions(command)
        check_observation(command)

        if codex:
            subprocess.run([sys.executable, "-B", ROOT/"tests/codex.py", *command, "result", "--fixture"],
                           timeout=75, check=True)

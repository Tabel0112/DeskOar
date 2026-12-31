"""Exercise the installed build on disposable Windows CI. No user profiles or remote pages."""
import base64
import faulthandler
import statistics
import sys
from contextlib import ExitStack
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import os
from pathlib import Path
import subprocess
import tempfile
import threading
import time

from protocol import server
sys.path.insert(0,str(Path(__file__).resolve().parents[2] / "benchmarks"))
from dom_flow import DEMO, exercise
from workflow import PAGES, advanced, benchmark

PAGE = """<!doctype html><meta charset="utf-8"><title>DeskOar {title}</title>
<style>
body{{height:2600px;font:22px sans-serif}}
main{{position:fixed;top:36px;left:40px}}
button{{display:block;width:220px;height:90px;background:#079e92;color:white;border:0}}
</style>
<main>
<h1>Desktop sample {title}</h1>
<button onclick="document.querySelector('p').textContent='Confirmed click'">Test color</button>
<p>Waiting for click</p>
<div>Top of page</div>
<input type="password" autocomplete="off" aria-label="Synthetic password"
       style="position:fixed;left:350px;top:216px;width:120px;height:36px;background:#ff8800">
</main>
<script>onscroll=()=>document.querySelector('div').textContent='Scrolled '+Math.round(scrollY)</script>
"""


class Page(BaseHTTPRequestHandler):
    def do_GET(self):
        path=self.path.split('?',1)[0]
        if path in PAGES:
            self.send_response(200)
            self.send_header('Content-Type','text/html;charset=utf-8')
            self.end_headers()
            self.wfile.write(('<!doctype html><meta charset=utf-8>'+PAGES[path]).encode())
            return
        if path in ('/controls','/history'):
            self.send_response(200)
            self.send_header("Content-Type", "text/html; charset=utf-8")
            self.end_headers()
            self.wfile.write(DEMO.encode())
            return
        if self.path == "/catalog":
            self.send_response(200)
            self.send_header("Content-Type", "text/html; charset=utf-8")
            self.end_headers()
            self.wfile.write((Path(__file__).resolve().parents[2] / "benchmarks/catalog.html").read_bytes())
            return
        if self.path not in ("/Alpha", "/Beta", "/Gamma"):
            self.send_error(404)
            return
        self.send_response(200)
        self.send_header("Content-Type", "text/html")
        self.end_headers()
        self.wfile.write(PAGE.format(title=self.path[1:]).encode())

    def log_message(self, *args):
        pass


def until(operation, predicate, purpose):
    deadline = time.monotonic() + 16
    while True:
        state = operation()
        if predicate(state):
            return state
        if time.monotonic() >= deadline:
            raise AssertionError(purpose + " failed: " + str(state)[:750])
        time.sleep(.18)


def visit(stack, client, browser, paths):
    suffix = {"chrome": "Google/Chrome/Application/chrome.exe",
              "edge": "Microsoft/Edge/Application/msedge.exe"}[browser]
    exe = next(Path(os.environ[root]) / suffix for root in ("ProgramFiles", "ProgramFiles(x86)")
               if (Path(os.environ[root]) / suffix).is_file())
    stack.callback(report, browser + " profile cleanup")
    folder = stack.enter_context(tempfile.TemporaryDirectory(ignore_cleanup_errors=True))
    proc = subprocess.Popen([exe, "--user-data-dir=" + folder, "--no-first-run", "--disable-sync",
                             "--no-default-browser-check", "--disable-background-networking",
                             "--window-size=1150,860" if paths[0].endswith("/catalog") else "--window-size=860,680", *paths], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    def stop():
        proc.terminate()
        proc.wait(timeout=8)
        report(browser + " exit")
    stack.callback(stop)
    marker = "Northlake Catalog Test" if paths[0].endswith("/catalog") else "DeskOar "
    rows = until(lambda: client.call("desk_windows", pid=proc.pid)["windows"],
                 lambda rows: any(marker in w["title"] for w in rows), browser + " startup")
    row = next(w for w in rows if marker in w["title"])
    if not row["focused"]:
        client.call("desk_focus", window=row["id"])
    return proc.pid, row["id"]


def catalog(c, window, url):
    def pick(view, label):
        matches = [r for r in view["controls"] if r["label"] == label and "press" in r["actions"]]
        assert len(matches) == 1, (label, len(matches))
        return dict(snapshot=view["snapshot"], id=matches[0]["id"], action="press")

    def observe(tool, marker, mode="full", **args):
        result = c.call(tool, after=mode, waitFor=marker, waitMs=3000, **args)
        assert result.get("matched"), str(result)[:650]
        return result["view"]

    until(lambda: c.call("desk_inspect", window=window, mode="read"),
          lambda v: "请输入商品关键词" in str(v), "catalog")
    elapsed = []
    for i in range(6):
        start = time.perf_counter()
        results = observe("desk_search", "USB 充电", window=window, query="骑行灯", expectedOrigin=url)
        filtered = observe("desk_action", "极光 600 详情", **pick(results, "USB 充电"))
        assert any("已选 USB 充电" in r["label"] for r in filtered["controls"])
        detail = observe("desk_action", "NL-6073", "read", **pick(filtered, "极光 600 详情"))
        assert "编号 NL-6073 · USB-C · 续航 8 小时" in detail["text"]
        elapsed.append(round(1000 * (time.perf_counter()-start)))
        full = c.call("desk_inspect", window=window)
        reset = c.call("desk_batch", window=window, snapshot=full["snapshot"],
                       steps=[dict(label="重置样本", action="press", waitFor="请输入商品关键词")])
        assert reset["completed"] == 1 and reset["view"]["matched"], str(reset)[:600]
    print("PASS Catalog 3 calls, warmup", elapsed[0], "samples", elapsed[1:],
          "median ms", statistics.median(elapsed[1:]), flush=True)


def run(stack, c, url):
    c.rpc("initialize", dict(protocolVersion="2025-11-25", capabilities={},
                             clientInfo=dict(name="hosted", version="1")))
    c.send("notifications/initialized", {})
    assert not c.call("status")["paused"]
    chrome, window = visit(stack, c, "chrome", [url + "/Alpha", url + "/Beta"])

    def inspect(mode):
        return c.call("desk_inspect", window=window, mode=mode)

    def read(needle):
        data = until(lambda: inspect("read"), lambda s: needle in "\n".join(s["text"]), needle)
        assert "snapshot" not in data and "controls" not in data
        return data

    def capture(snapshot, **area):
        response = c.rpc("tools/call", dict(name="desk_screenshot", arguments=dict(snapshot=snapshot, **area)))
        result = c.check(response)
        png = next(x for x in response["content"] if x["type"] == "image")
        assert png["mimeType"] == "image/png"
        return result, base64.b64decode(png["data"], validate=True)

    initial = read("Desktop sample")
    next_page = "Beta" if "Alpha" in initial["title"] else "Alpha"
    tabs = until(lambda: inspect("tabs"),
                 lambda s: any(next_page in t["label"] and "press" in t["actions"] for t in s["controls"]),
                 "browser tabs")
    tab = next(t for t in tabs["controls"] if next_page in t["label"] and "press" in t["actions"])
    switched = c.call("desk_action", snapshot=tabs["snapshot"], id=tab["id"], action="press",
                      after="read", waitFor="Desktop sample " + next_page, waitMs=3000)
    assert switched.get("matched"), switched
    read("Desktop sample " + next_page)
    c.call("desk_action", "STALE_SNAPSHOT", snapshot=tabs["snapshot"], id=tab["id"], action="press")
    print("PASS Chrome tab selection and independent text readback", flush=True)
    view = inspect("full")
    button = next(t for t in view["controls"] if t["label"] == "Test color" and t["role"] == "Button")
    f = button["frame"]
    x, y = round(f["x"] + f["width"]/2), round(f["y"] + f["height"]/2)
    snap = view["snapshot"]
    full, png = capture(snap)
    assert len(png)>1000 and full["offsetX"]==0 and full["offsetY"]==0
    area, detail = capture(snap, x=x-70, y=y-27, width=140, height=54)
    assert area["offsetX"]==x-70 and area["offsetY"]==y-27
    subprocess.run(["build/HostedPanel.exe","check-png"],input=detail,check=True,timeout=8)
    assert full["redactedRegions"] == 1 and area["redactedRegions"] == 0
    protected, = [r["frame"] for r in view["controls"] if r["secure"] and r["visible"]]
    masked, crop = capture(snap, x=round(protected["x"])-16, y=round(protected["y"])-16,
                           width=round(protected["width"])+32, height=round(protected["height"])+32)
    assert masked["redactedRegions"] == 1
    subprocess.run(["build/HostedPanel.exe", "check-mask"], input=crop, check=True, timeout=8)
    print("PASS protected field blacked out, neighboring pixels and disjoint crop preserved", flush=True)
    c.call("desk_screenshot","INVALID_ARGUMENT",snapshot=snap,x=65535,y=0,width=10,height=10)
    clicked = c.call("desk_click_at", snapshot=snap, x=x, y=y, after="rows", waitFor="Confirmed click")
    assert clicked.get("matched") and "snapshot" not in clicked["view"], clicked
    read("Confirmed click")
    moved = c.call("desk_scroll", snapshot=inspect("full")["snapshot"], x=x, y=y, pixels=360,
                   after="read", waitFor="Scrolled ")
    assert moved.get("matched"), moved
    read("Scrolled ")
    print("PASS screenshot, pixel-checked crop, pointer and scrolling",flush=True)
    keyed = c.call("desk_key", snapshot=inspect("full")["snapshot"], key="tab", modifiers="ctrl",
                   after="read", waitFor="Desktop sample " + ("Alpha" if next_page=="Beta" else "Beta"))
    assert keyed.get("matched"), keyed
    read("Desktop sample " + ("Alpha" if next_page=="Beta" else "Beta"))
    edge, window = visit(stack, c, "edge", [url + "/Gamma"])
    read("Desktop sample Gamma")
    windows = c.call("desk_windows",pid=chrome)["windows"]
    window = next(w["id"] for w in windows if "DeskOar " in w["title"])
    focused = c.call("desk_focus", window=window, after="read", waitFor="Desktop sample")
    assert focused.get("matched"), focused
    read("Desktop sample")
    print("PASS Ctrl+Tab, Edge reading and focus back to Chrome",flush=True)
    _, window = visit(stack, c, "chrome", [url + "/catalog"])
    # Match the macOS startup grace period before the untimed warmup.
    time.sleep(2.4)
    catalog(c, window, url)
    def reject(code, **args):
        return c.call("desk_dom", code, **args)
    benchmark(c, url)
    advanced(c,url,reject,persistent=True)
    failed=c.call('desk_route','ACTION_UNAVAILABLE',task='search',url=url+'/directory',query='missing')
    assert failed['opened'] and failed['outcome']=='partial'
    assert c.call('desk_dom',op='tabs')['tabs'][0]['tab']==failed['tab']
    c.call('desk_dom',op='close')
    advanced(c,url,reject,browser="edge",persistent=True)
    exercise(c, url, reject,sample=False)
    exercise(c, url, reject, browser="edge", sample=False)
    launch = c.call("desk_open_app", app="notepad")
    assert launch["launchRequested"]
    def notepad():
        return next((a for a in c.call("desk_apps")["apps"] if a["name"].lower()=="notepad"), None)
    app = until(notepad, lambda a: a and a.get("window"), "Notepad launch")
    if not app["active"]:
        c.call("desk_focus", window=app["window"])
    until(notepad, lambda a: a and a["active"], "Notepad activation")
    print("PASS open Notepad and verify active window", flush=True)
    c.call("desk_release")
    return app["pid"]


if __name__ == "__main__":
    if os.environ.get("RUNNER_ENVIRONMENT")!="github-hosted" or os.environ.get("RUNNER_OS")!="Windows":
        raise SystemExit("Requires a disposable GitHub Windows runner.")
    installed = Path(os.environ["LOCALAPPDATA"]) / "Programs/MacDesk/DeskOar-0.11.0.exe"
    if sys.argv[1:]==["--baseline"]:
        with ThreadingHTTPServer(("127.0.0.1",0),Page) as http, server([str(installed.with_name("DeskOar-0.10.0.exe")),"--mcp"]) as client:
            threading.Thread(target=http.serve_forever,daemon=True).start()
            init=client.rpc("initialize",dict(protocolVersion="2025-11-25",capabilities={},clientInfo=dict(name="baseline",version="1")))
            assert init["serverInfo"]["version"]=="0.10.0"
            client.send("notifications/initialized",{})
            benchmark(client,"http://127.0.0.1:%d"%http.server_port,legacy=True)
            http.shutdown()
        sys.exit(0)
    start = time.monotonic()

    def report(stage):
        print(f"{time.monotonic()-start:.2f}s {stage}", flush=True)

    with ExitStack() as stack:
        http = stack.enter_context(ThreadingHTTPServer(("127.0.0.1",0), Page))
        threading.Thread(target=http.serve_forever,daemon=True).start()
        stack.callback(http.shutdown)
        with server([str(installed),"--mcp"]) as client:
            pid = run(stack, client, "http://127.0.0.1:%d" % http.server_port)
            report("Checking MCP shutdown with Notepad still open")
            faulthandler.dump_traceback_later(35, exit=True)
        report("MCP exit and end of stream")
    report("Loopback server shutdown")
    faulthandler.cancel_dump_traceback_later()
    # server() requires both process exit and EOF on the protocol pipe.
    result = subprocess.check_output(["tasklist", "/FI", "PID eq %d" % pid, "/FO", "CSV", "/NH"], timeout=8)
    assert b"notepad.exe" in result.lower(), result
    print("PASS MCP disconnected while Notepad remained open", flush=True)

"""Exercise the installed build on disposable Windows CI. No user profiles or remote pages."""
import base64
import faulthandler
from contextlib import ExitStack
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import os
from pathlib import Path
import subprocess
import tempfile
import threading
import time

from protocol import server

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
</main>
<script>onscroll=()=>document.querySelector('div').textContent='Scrolled '+Math.round(scrollY)</script>
"""


class Page(BaseHTTPRequestHandler):
    def do_GET(self):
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
                             "--window-size=860,680", *paths], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    def stop():
        proc.terminate()
        proc.wait(timeout=8)
        report(browser + " exit")
    stack.callback(stop)
    rows = until(lambda: client.call("desk_windows", pid=proc.pid)["windows"],
                 lambda rows: any("DeskOar " in w["title"] for w in rows), browser + " startup")
    row = next(w for w in rows if "DeskOar " in w["title"])
    if not row["focused"]:
        client.call("desk_focus", window=row["id"])
    return proc.pid, row["id"]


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
    c.call("desk_action", snapshot=tabs["snapshot"], id=tab["id"], action="press")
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
    c.call("desk_screenshot","INVALID_ARGUMENT",snapshot=snap,x=65535,y=0,width=10,height=10)
    c.call("desk_click_at",snapshot=snap,x=x,y=y)
    read("Confirmed click")
    c.call("desk_scroll",snapshot=inspect("full")["snapshot"],x=x,y=y,pixels=360)
    read("Scrolled ")
    print("PASS screenshot, pixel-checked crop, pointer and scrolling",flush=True)
    c.call("desk_key",snapshot=inspect("full")["snapshot"],key="tab",modifiers="ctrl")
    read("Desktop sample " + ("Alpha" if next_page=="Beta" else "Beta"))
    edge, window = visit(stack, c, "edge", [url + "/Gamma"])
    read("Desktop sample Gamma")
    windows = c.call("desk_windows",pid=chrome)["windows"]
    window = next(w["id"] for w in windows if "DeskOar " in w["title"])
    c.call("desk_focus",window=window)
    read("Desktop sample")
    print("PASS Ctrl+Tab, Edge reading and focus back to Chrome",flush=True)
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
    installed = Path(os.environ["LOCALAPPDATA"]) / "Programs/MacDesk/DeskOar-0.7.1.exe"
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

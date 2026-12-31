"""Exercise a local stdio binary, or the same binary in a fresh Codex thread."""
import errno
import os
import tempfile
import argparse
import base64
import json
from pathlib import Path
from queue import Queue, Empty
import struct
import subprocess
import threading
import time

ROOT = Path(__file__).resolve().parents[1]
NAME = "deskoar"
BINARY = ROOT / "bin" / NAME
ALL_TOOLS = {"desk_route", "desk_dom", "desk_stop", "desk_resume", "desk_batch", "desk_search"} | set("desk_apps desk_open_app desk_open_url desk_windows desk_focus desk_inspect desk_action desk_screenshot desk_click_at desk_scroll desk_type desk_key desk_release status list_windows bind_textedit open_demo open_calculator inspect click type_text scroll drag screenshot web_open web_inspect web_click web_fill web_scroll web_back web_screenshot web_close".split())


CORE = {name for name in ALL_TOOLS if name.startswith("desk_") or name == "status"}
VERSION = "0.10.0"


class Rejection(str):
    def __new__(cls, state):
        obj = super().__new__(cls, state["message"])
        obj.state = state
        return obj


class Client:
    def __init__(self, codex, fixtures=False):
        self.fixtures = fixtures
        self.codex = codex
        self.seq = 0
        self.inbox = Queue()
        env = os.environ.copy()
        args = ["--fixtures"] if fixtures else []
        if codex:
            self.profile = tempfile.TemporaryDirectory()
            env["CODEX_HOME"] = self.profile.name
            command = ["codex", "app-server", "--stdio",
                       "-c", "mcp_servers.deskoar.command=" + json.dumps(str(BINARY), ensure_ascii=False),
                       "-c", "mcp_servers.deskoar.args=" + json.dumps(args)]
        else:
            command = [str(BINARY)] + args
        self.proc = subprocess.Popen(command, env=env, cwd=ROOT, stdout=subprocess.PIPE, stdin=subprocess.PIPE)
        threading.Thread(target=self.read, daemon=True).start()

    def read(self):
        for line in self.proc.stdout:
            self.inbox.put(line)
        self.inbox.put(None)

    def send(self, msg):
        self.proc.stdin.write(json.dumps(msg, ensure_ascii=False).encode() + b"\n")
        self.proc.stdin.flush()

    def request(self, method, params, expected_error=None):
        self.seq += 1
        req = {"id":self.seq,"method":method,"params":params}
        if not self.codex:
            req["jsonrpc"] = "2.0"
        self.send(req)
        deadline = time.monotonic() + 35
        while time.monotonic() < deadline:
            try:
                raw = self.inbox.get(timeout=max(0.1,deadline-time.monotonic()))
            except Empty:
                break
            if raw is None:
                raise RuntimeError(f"Unexpected EOF during {method}")
            msg = json.loads(raw)
            if "method" in msg:
                if "id" in msg:
                    raise RuntimeError(f"Requires manual interaction: {msg['method']}")
                continue
            assert msg["id"] == self.seq, f"Unexpected response to {method}"
            if expected_error is not None:
                assert msg["error"]["code"] == expected_error, msg
                return
            if "error" in msg:
                raise RuntimeError(f"{method}: {str(msg['error'])[:600]}")
            return msg["result"]
        raise TimeoutError(method)

    def connect(self):
        info = {"name":"deskoar_smoke","version":VERSION}
        if self.codex:
            self.request("initialize", {"clientInfo": info, "capabilities":{"experimentalApi": True}})
            self.send({"method":"initialized"})
            thread = self.request("thread/start", {"ephemeral":True, "cwd":str(ROOT)})
            self.thread = thread["thread"]["id"]
            servers = self.request("mcpServerStatus/list", {"threadId":self.thread, "serverName":NAME})["data"]
            entry = next(s for s in servers if s["name"] == NAME)
            assert entry["serverInfo"]["name"] == NAME, entry["serverInfo"]
            assert entry["serverInfo"]["version"] == VERSION, entry["serverInfo"]
            names = set(entry["tools"])
            print("Codex app-server:", entry.get("runtimeStatus"), entry.get("serverInfo"))
        else:
            self.request("tools/list", {}, -32002)
            init = self.request("initialize", {"protocolVersion":"2025-11-25","clientInfo":info,"capabilities":{}})
            assert init["serverInfo"]["name"] == NAME, init["serverInfo"]
            assert init["serverInfo"]["version"] == VERSION
            assert init["protocolVersion"] == "2025-11-25"
            self.send({"jsonrpc":"2.0","method":"notifications/initialized"})
            assert self.request("ping", {}) == {}
            schemas = self.request("tools/list", {})["tools"]
            names = {t["name"] for t in schemas}
            assert len(names) == len(schemas)
            print("Compact schemas", len(json.dumps(schemas,ensure_ascii=False,separators=(',',':')).encode()), "bytes")
            if not self.fixtures:
                self.request("tools/call", {"name":"open_demo"}, -32602)
            self.request("tools/call", {"name":"unknown"}, -32602)
            self.request("unsupported", {}, -32601)
        assert names == (ALL_TOOLS if self.fixtures else CORE), names
        print("PASS discovered", len(names), "tools")

    def call(self, name, *, reject=False, image=False, **kwargs):
        if self.codex:
            reply = self.request("mcpServer/tool/call", {"server":NAME, "threadId":self.thread,
                                                        "tool":name, "arguments":kwargs})
        else:
            reply = self.request("tools/call", {"name":name,"arguments":kwargs})
        contents = reply["content"]
        text = next(c["text"] for c in contents if c["type"] == "text")
        assert bool(reply.get("isError")) == reject, (name,text[:300])
        data = json.loads(text)
        if reply.get("structuredContent") is not None:
            assert reply["structuredContent"] == data
        else:
            assert self.codex, "Missing MCP structuredContent"
        if reject:
            assert data["code"] and data["outcome"] in {"failed","unknown","partial"}, data
            return Rejection(data)
        assert data["outcome"] in {"verified","dispatched"}, data
        if image:
            self.last_image = data
            c = next(c for c in contents if c["type"] == "image")
            assert c["mimeType"] == "image/png"
            png = base64.b64decode(c["data"], validate=True)
            assert png.startswith(b"\x89PNG\r\n\x1a\n")
            w, h = struct.unpack(">II", png[16:24])
            assert w > 100 and h > 100
            if name == "desk_screenshot":
                assert (data['width'],data['height']) == (w,h)
                assert (data['offsetX'],data['offsetY']) == (kwargs.get('x',0), kwargs.get('y',0))
                if "x" in kwargs:
                    assert (data['logicalWidth'], data['logicalHeight']) == (kwargs['width'],kwargs['height'])
                    assert abs(w / kwargs['width'] - h / kwargs['height']) < .02
            print("PNG", w, "x", h, len(png), "bytes")
            return png
        return data

    def close(self):
        self.proc.stdin.close()
        try:
            self.proc.wait(timeout=5)
        except subprocess.TimeoutExpired:
            self.proc.terminate()
            self.proc.wait(timeout=5)
        finally:
            if self.codex:
                # Codex can leave a plugin clone finishing after app-server exits.
                for attempt in range(6):
                    try:
                        self.profile.cleanup()
                        break
                    except OSError as exc:
                        if exc.errno != errno.ENOTEMPTY or attempt == 5:
                            raise
                        time.sleep(.1 * (attempt+1))


def run(client, output):
    client.connect()
    call = client.call
    status = call("status")
    print("status", status)
    assert status["version"] == VERSION and not status["paused"]
    assert status["profile"] == ("fixtures" if client.fixtures else "core")
    assert call("desk_stop",oops=True,reject=True).state["code"] == "INVALID_ARGUMENT"
    assert not call("status")["paused"]
    assert call("desk_stop")["paused"]
    assert call("status")["paused"]
    assert call("desk_apps",reject=True).state["code"] == "PAUSED"
    step = dict(action="press", label="Apply", waitFor="Done")
    for name,args in [
        ("desk_batch", dict(window="w", steps=[step] * 5)),
        ("desk_inspect", dict(window="w", mode="rows", waitFor="目标", waitMs=5000)),
        ("desk_search", dict(window="w",query="查询",expectedOrigin="https://example.invalid:443/",submit="live",after="rows")),
        ("desk_search", dict(window="w",query="查询",expectedPrevious="first",submit="enter",after="read",waitFor="Done",waitMs=0)),
        ("desk_focus", dict(window="w",after="full",waitMs=10)),
        ("desk_key", dict(snapshot="s",key="[",modifiers="cmd",after="tabs"))]:
        assert call(name,reject=True,**args).state["code"] == "PAUSED"
    for steps in [[], [step]*6, [step,None], [step,dict(step, extra=True)], [step,dict(step,label=" ")],
                  [step,dict(step,text="x")], [dict(step,action="setValue")], [dict(step,action="setValue",text="a\nb")],
                  [dict(step,action="delete")], [dict(step,action="setValue",text="a"*513)]]:
        assert call("desk_batch",window="w",steps=steps,reject=True).state["code"] == "INVALID_ARGUMENT"
    for changes in [dict(query=" "),dict(query="x"*257),dict(submit="auto"),dict(expectedPrevious="https://example.invalid"),
                    dict(waitFor="absent"),dict(after="read",waitMs=True),dict(after="read",waitMs=5001)] + [
            dict(expectedOrigin=value) for value in ["bad","file:///","https://example.org?x","http://user:pass@example.org",
                                                     "http://example.org/page","https://example.org:","https://example.org#x"]]:
        assert call("desk_search",reject=True,**dict(dict(window="w",query="term"),**changes)).state["code"] == "INVALID_ARGUMENT"
    assert not call("desk_resume")["paused"]
    print("PASS workflow validation before dispatch including invalid trailing steps")
    assert call("desk_scroll",snapshot="missing",x=1,y=1,pixels=1,reject=True).state["code"] == "STALE_SNAPSHOT"
    print("PASS structured errors, pause, status and resume")
    for url in ("file:///tmp/test", "javascript:void(0)", "https://user:pw@example.invalid", "data:,test", "https:///"):
        call("desk_open_url",url=url,reject=True)
    call("desk_open_app",bundleId="/tmp/invalid.app",reject=True)
    call("desk_windows",pid=True,reject=True)
    call("desk_inspect",window="expired",limit=501,reject=True)
    for args in (dict(mode="other"), dict(mode="tabs",previewNodes=40)):
        assert call("desk_inspect",window="expired",reject=True,**args).state["code"] == "INVALID_ARGUMENT"
    crop = dict(x=0,y=0,width=200,height=180)
    for args in (dict(x=1),dict(width=20,height=20),dict(crop,width=0),dict(crop,y=-1),dict(crop,height=True)):
        assert call("desk_screenshot",snapshot="expired",reject=True,**args).state["code"] == "INVALID_ARGUMENT"
    assert call("desk_screenshot",snapshot="expired",reject=True,**crop).state["code"] == "STALE_SNAPSHOT"
    for limit in (True, 0, 1501, 3.5):
        assert call("desk_inspect",window="expired",previewNodes=limit,reject=True).state["code"] == "INVALID_ARGUMENT"
    call("desk_action",snapshot="x",id="y",action="setValue",reject=True)
    call("desk_action",snapshot="x",id="y",action="press",text="extra",reject=True)
    call("desk_type",snapshot="x",text="two\nlines",reject=True)
    call("desk_key",snapshot="x",key="unrecognized",reject=True)
    call("desk_click_at",snapshot="x",x=-1,y=11,reject=True)
    call("desk_scroll",snapshot="x",pixels=200,x=123,y=45,reject=True)
    assert call("desk_release")["released"]
    print("PASS general desktop argument and handle validation")
    if not client.fixtures:
        return
    assert status["demoOpen"] is False
    call("screenshot", reject=True)
    call("inspect", target="browser", reject=True)
    call("inspect", target="textedit", reject=True)
    call("type_text", target="textedit", text="unbound", reject=True)
    call("scroll", target="textedit", pixels=150, reject=True)
    call("open_demo")
    windows = call("list_windows")["windows"]
    assert any(w["target"] == "demo" for w in windows)
    before = call("inspect", target="demo")
    assert {"apply","input","slider","scroll"} <= {c["id"] for c in before["controls"]}
    for name, args in [
        ("click", {"target":"demo","id":"missing"}),
        ("click", {"target":"demo","id":"apply","x":42}),
        ("type_text", {"text":"x"*513}), ("type_text", {"text":"a\nb"}),
        ("scroll", {"pixels":3.75}), ("scroll", {"pixels":True}),
        ("drag", {"fraction":1.1}), ("drag", {"fraction":False}),
        ("screenshot", {"target":"other"}),
    ]:
        call(name, reject=True, **args)
    assert call("inspect", target="demo") == before
    print("PASS invalid arguments rejected, demo unchanged")
    start = call("screenshot", image=True)
    sample = "Codex × DeskOar · 测试成功"
    call("type_text", text=sample)
    typed = call("inspect", target="demo")
    assert typed["input"] == sample and typed["applied"] != sample, typed
    call("click", target="demo", id="apply")
    call("drag", fraction=0.72)
    call("scroll", pixels=156)
    got = call("inspect", target="demo")
    assert got["applied"] == sample and abs(got["fraction"]-0.72) < 0.01, got
    assert got["scrollOffset"] > before["scrollOffset"], got
    print("PASS independent readback", {k: got[k] for k in ["applied","fraction","scrollOffset"]})
    final = call("screenshot", image=True)
    assert start != final
    if output:
        output.write_bytes(final)
    call("scroll", pixels=-4096)
    assert call("inspect", target="demo")["scrollOffset"] == 0
    if not status["accessibilityTrusted"]:
        print("AX access unavailable:", call("inspect", target="calculator", reject=True))
    print("PASS", "Codex → MCP → AppKit" if client.codex else "stdio → AppKit")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--codex", action="store_true")
    parser.add_argument("--fixtures", action="store_true")
    parser.add_argument("--png", type=Path, help="Save only the sample window content")
    opts = parser.parse_args()
    client = Client(opts.codex, opts.fixtures or bool(opts.png))
    try:
        run(client, opts.png)
    finally:
        client.close()

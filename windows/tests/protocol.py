"""Offline stdio checks. Run python tests/protocol.py DeskOar.exe --mcp
or python tests/protocol.py --fake FakeDesktop.exe for the isolated test build.
No valid desktop action is sent to the production executable.
"""
import json
import queue
import subprocess
import sys
import threading
from contextlib import contextmanager


def reader(stream):
    lines = queue.Queue()

    def drain():
        for line in stream:
            lines.put(line)
        lines.put(None)

    threading.Thread(target=drain, daemon=True).start()
    return lines


class Client:
    def __init__(self, proc):
        self.proc = proc
        self.out = reader(proc.stdout)
        self.err = reader(proc.stderr)
        self.counter = 0

    def send(self, method, params, rid=None):
        msg = dict(jsonrpc="2.0", method=method, params=params)
        if rid is not None:
            msg["id"] = rid
        self.proc.stdin.write(json.dumps(msg, ensure_ascii=False) + "\n")
        self.proc.stdin.flush()

    def recv(self, rid, error=None):
        line = self.out.get(timeout=25)
        assert line is not None, "MCP closed stdout"
        data = json.loads(line)
        assert data["jsonrpc"] == "2.0" and data["id"] == rid, data
        if error is not None:
            assert data["error"]["code"] == error, data
            return
        assert "result" in data, data
        return data["result"]

    def rpc(self, method, params=None, error=None):
        self.counter += 1
        self.send(method, {} if params is None else params, self.counter)
        return self.recv(self.counter, error)

    @staticmethod
    def check(result, error=None):
        assert result["isError"] is (error is not None), result
        state = result["structuredContent"]
        assert json.loads(result["content"][-1]["text"]) == state, result
        if error:
            assert state["code"] == error, state
        assert state["outcome"] in ("verified", "failed", "unknown", "partial", "dispatched"), state
        return state

    def call(self, name, error=None, **args):
        return self.check(self.rpc("tools/call", dict(name=name, arguments=args)), error)


@contextmanager
def server(command):
    with subprocess.Popen(command, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                          stderr=subprocess.PIPE, encoding="utf-8") as proc:
        try:
            client = Client(proc)
            yield client
            proc.stdin.close()
            assert proc.wait(timeout=10) == 0
            assert client.out.get(timeout=5) is None
        finally:
            if proc.poll() is None:
                proc.kill()


def protocol(c):
    c.proc.stdin.write('{\n{"jsonrpc":"2.0","method":"ping","id":1,"params":{}\n')
    c.proc.stdin.flush()
    c.recv(None, -32700)
    c.recv(None, -32700)
    c.rpc("tools/list", error=-32002)
    assert c.rpc("ping") == {}
    params = dict(protocolVersion="future", capabilities={}, clientInfo=dict(name="offline", version="1"))
    result = c.rpc("initialize", params)
    assert result["serverInfo"] == dict(name="deskoar-windows", version="0.11.0")
    assert result["protocolVersion"] == "2025-11-25"
    c.send("notifications/initialized", {})
    c.rpc("initialize", params, -32602)
    c.rpc("unknown", error=-32601)
    c.rpc("tools/call", dict(name="missing"), -32602)
    c.rpc("tools/call", dict(name="status", arguments=None), -32602)
    tools = c.rpc("tools/list")["tools"]
    expected = {"desk_" + k for k in "apps open_app open_url search windows focus inspect dom route action batch screenshot click_at scroll type key release stop resume".split()}
    assert len(tools) == 20 and {t["name"] for t in tools} == expected | {"status"}
    for t in tools:
        schema = t["inputSchema"]
        assert schema["additionalProperties"] is False and isinstance(schema["required"], list)
    schemas = {tool["name"]: tool["inputSchema"] for tool in tools}
    for action in ("action", "click_at", "type", "focus", "key", "search", "scroll"):
        schema = schemas["desk_" + action]
        assert {"after", "waitFor", "waitMs"} <= schema["properties"].keys()
        assert set(schema["properties"]["after"]["enum"]) == {"read", "full", "tabs", "rows"}
        assert not {"after", "waitFor", "waitMs"}.intersection(schema["required"])
    steps = schemas["desk_batch"]["properties"]["steps"]
    assert steps["minItems"] == 1 and steps["maxItems"] == 5
    assert steps["items"]["additionalProperties"] is False
    status = c.call("status")
    local = status.get("localPaused", False)
    assert status["version"] == "0.11.0" and status["profile"] == "core" and status["paused"] is local
    assert c.call("desk_stop")["paused"] and c.call("status")["paused"]
    c.call("desk_apps", "PAUSED")
    c.call("desk_dom", "PAUSED", op="tabs")
    c.call("desk_search", "PAUSED", window="w", query="星")
    c.call("desk_search", "PAUSED", snapshot="s", field="f", button="b", query="星")
    assert c.call("desk_release")["released"]
    resumed = c.call("desk_resume")
    assert resumed["paused"] is local and resumed["localPaused"] is local and c.call("status")["paused"] is local
    press = dict(action="press", label="Search")
    invalid = [
        ("desk_dom",dict(op="open",url="file:///C:/private")),
        ("desk_dom",dict(op="open",url="https://user:pass@example.invalid/")),
        ("desk_dom",dict(op="tabs",tab="t")),
        ("desk_dom",dict(op="read",tab="t",expectedOrigin="https://example.invalid/private")),
        ("desk_dom",dict(op="click",tab="t",expectedOrigin="https://example.invalid",id="b")),
        ("desk_dom",dict(op="fill",tab="t",snapshot="s",id="i",text="x")),
        ("desk_dom",dict(op="scroll",tab="t",snapshot="s",expectedOrigin="https://example.invalid",pixels=0)),
        ("desk_inspect",dict(window="w",mode="rows",waitMs=-1)),
        ("desk_inspect",dict(window="w",waitFor=" ")),
        ("desk_action",dict(snapshot="s",id="i",action="press",waitFor="x")),
        ("desk_focus",dict(window="w",waitMs=5)),
        ("desk_key",dict(snapshot="s",key="x",after="search")),
        ("desk_search",dict(window="w",query="q",submit="return")),
        ("desk_search",dict(window="w",query="q",waitFor="x")),
        ("desk_search",dict(snapshot="s",field="f",button="b",query="q",submit="enter")),
        ("desk_batch",dict(window="w",steps=press)),
        ("desk_batch",dict(window="w",steps=[])),
        ("desk_batch",dict(window="w",steps=[press]*6)),
        ("desk_inspect",dict(window="w",mode="search",previewNodes=60)),
        ("desk_inspect",dict(window="w",mode="unknown")),
        ("desk_inspect",dict(window="w",mode="tabs",previewNodes=100)),
        ("desk_inspect",dict(window="w",mode="read",previewNodes=100)),
        ("desk_screenshot",dict(snapshot="s",x=0,width=100,height=40)),
        ("desk_screenshot",dict(snapshot="s",x=-1,y=0,width=100,height=40)),
        ("desk_screenshot",dict(snapshot="s",x=0,y=0,width=0,height=40)),
        ("desk_screenshot",dict(snapshot="s",x=0,y=0,width=100,height=True)),
        ("desk_inspect",dict(window="w",mode="search",requireComplete=True)),
        ("desk_search",dict(query="test")),
        ("desk_search",dict(window="w",query="test",snapshot="s")),
        ("desk_search",dict(window="w",query="test",field="f",button="b",snapshot="s")),
        ("desk_search",dict(window="w",query="test",waitMs=5001)),
        ("desk_search",dict(window="w",query="test",expectedPrevious=" ")),
        ("desk_search",dict(window="w",query="test",expectedPrevious="https://example.org/")),
        ("desk_search",dict(window="w",query="test",waitMs=-1)),
        ("desk_search",dict(window="w",query="   ")),
        ("desk_search",dict(window="w",query="a\nb")),
        ("desk_search",dict(window="w",query="x"*257)),
        ("desk_search",dict(window="w",query="test",url="https://example.org")),
        ("desk_open_url",dict(url="https://example.org",skipValidation=True)),
        ("desk_search",dict(snapshot="s",field="f",button="f",query="test")),
        ("desk_search",dict(snapshot="s",field="f",button="b",query="test\r")),
        ("desk_search",dict(snapshot="s",field="f",query="test")),
        ("desk_stop", dict(extra=True)),
        ("desk_windows", dict(pid=True)), ("desk_windows", dict(pid=2.5)),
        ("desk_windows", dict(pid=2147483648)), ("desk_windows", dict(pid=0)),
        ("desk_inspect", dict(window="x", limit=501)),
        ("desk_action", dict(snapshot="s", id="i", action="setValue")),
        ("desk_action", dict(snapshot="s", id="i", action="press", text="")),
        ("desk_scroll", dict(snapshot="s", x=1, y=1, pixels=0)),
        ("desk_click_at", dict(snapshot="s", x=-1, y=0)),
        ("desk_type", dict(snapshot="s", text="a\nb")),
        ("desk_type", dict(snapshot="s", text="a" * 513)),
        ("desk_key", dict(snapshot="s", key="b", modifiers="ctrl+ctrl")),
        ("desk_key", dict(snapshot="s", key="b", modifiers="cmd")),
        ("desk_key", dict(snapshot="s", key="F1")),
        ("desk_open_app", dict(app="invalid/application")),
        ("desk_open_url", dict(url="invalid")),
    ]
    invalid.append(("desk_search", dict(snapshot="s", field="f", button="b", query="test",
                                        expectedOrigin="https://example.org")))
    for origin in ("example.org", "file:///tmp", "https://user@example.org", "https://@example.org",
                   "https://example.org:65536", "https://example.org:", "https://example.org/path",
                   "https://example.org/..", "https://example.org?q=1", "https://example.org#frag"):
        invalid.append(("desk_search", dict(window="w", query="test", expectedOrigin=origin)))
    for step in [None, "press", {}, dict(action="focus",label=" "), dict(press, text="x"),
                 dict(press, extra=1), dict(press, waitFor=" "), dict(press, action="click"),
                 dict(press, action="setValue"), dict(press, action="setValue",text="a\u2028b"),
                 dict(press, action="setValue",text=" ")]:
        invalid.append(("desk_batch", dict(window="w",steps=[press,step])))
    for name, args in invalid:
        c.call(name, "INVALID_ARGUMENT", **args)
    assert c.call("status")["paused"] is local


def fake(c):
    dom=dict(op="search",tab="t",expectedOrigin="https://example.invalid",snapshot="s",query="星空",waitMs=0)
    assert c.call("desk_dom",**dom)["args"]==dom
    for query in ["星空", "Sky & stars # +?%", "🙂" * 256]:
        res = c.call("desk_search", snapshot="s", field="f", button="b", query=query, waitMs=5000)
        assert res["args"] == dict(snapshot="s", field="f", button="b", query=query, waitMs=5000, submit="button")
    assert c.call("desk_search",window="w",query="星")["args"]["waitMs"]==1400
    assert c.call("desk_search",window="w",query="星",waitMs=0,expectedPrevious="银河")["args"]["waitMs"]==0
    steps = [dict(action="focus",label="Search"),dict(action="setValue",label="Search",text="星")]
    assert c.call("desk_batch", window="w",steps=steps)["args"]["steps"]==steps
    assert c.call("desk_key",snapshot="s",key="left",modifiers="alt",after="rows",waitFor="q",waitMs=0)["args"]["after"]=="rows"
    for mode in ("read","tabs","rows"):
        assert c.call("desk_inspect",window="w",mode=mode)["args"]["mode"]==mode
    assert c.call("desk_open_app",app="wechat")["args"]["app"]=="wechat"
    assert c.call("desk_inspect",window="w",mode="search")["args"]["mode"]=="search"
    print('PASS search schema, Unicode queries and observation bounds')
    assert c.call("desk_click_at", snapshot="s", x=0.0, y=65535)["args"]["button"] == "left"
    assert c.call("desk_inspect", window="w")["args"]["limit"] == 180
    assert c.call("desk_open_url", url="https://example.com/")["args"]["browser"] == "default"
    for bad in ("file:///C:/test", "https://user:pass@example.com/", "https://example.com/ a"):
        c.call("desk_open_url", "INVALID_ARGUMENT", url=bad)
    text = "中文\n\t🙂"
    assert c.call("desk_action", snapshot="s", id="i", action="setValue", text=text)["args"]["text"] == text
    error = c.call("desk_type", "CANCELLED", snapshot="s", text="abc")
    assert error["postedCharacters"] == 2 and error["outcome"] == "partial"
    shot = c.rpc("tools/call", dict(name="desk_screenshot", arguments=dict(snapshot="s")))
    assert shot["content"][0] == dict(type="image", mimeType="image/png", data="iVBORw0KGgo=")
    assert "png" not in c.check(shot)
    c.send("tools/call", dict(name="desk_apps"), 1000)
    assert c.err.get(timeout=10).strip() == "waiting"
    c.send("tools/call", dict(name="desk_windows", arguments=dict(pid=1)), "1000")
    c.send("notifications/cancelled", dict(requestId=1000))
    c.check(c.recv(1000), "CANCELLED")
    c.check(c.recv("1000"))
    before = c.call("status")
    c.send("tools/call", dict(name="desk_apps"), "active")
    assert c.err.get(timeout=10).strip() == "waiting"
    c.send("tools/call", dict(name="desk_open_app", arguments=dict(app="paint")), "queued")
    c.send("tools/call", dict(name="desk_stop"), "stop")
    c.check(c.recv("active"), "CANCELLED")
    c.check(c.recv("queued"), "CANCELLED")
    assert c.check(c.recv("stop"))["paused"]
    c.call("desk_resume")
    after = c.call("status")
    assert after["visits"] == before["visits"] and after["releases"] == before["releases"] + 1


if __name__ == "__main__":
    args = sys.argv[1:]
    isolated = args[:1] == ["--fake"]
    if isolated:
        args = args[1:]
    if not args or not __debug__:
        raise SystemExit(__doc__)
    with server(args) as client:
        # Windows Process.Start can emit a UTF-8 BOM at the start of the pipe.
        client.proc.stdin.write("\ufeff")
        assert client.rpc("ping") == {}
        client.proc.stdin.write('\ufeff{"jsonrpc":"2.0","method":"ping","id":2}\n')
        client.proc.stdin.flush()
        client.recv(None, -32700)
    with server(args) as client:
        protocol(client)
        if isolated:
            fake(client)
    with server(args) as client:
        client.rpc("initialize", dict(protocolVersion="2024-11-05"))
        assert "structuredContent" not in client.rpc("tools/call", dict(name="status"))
    if isolated:
        with server(args + ["--locked"]) as client:
            protocol(client)
            assert client.call("status")["paused"]
    print("Offline MCP checks passed" + (" including mock desktop cancellation" if isolated else ""))

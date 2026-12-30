"""Interrupt real typing only after the disposable app has observed its first edit."""
import argparse
import json
from pathlib import Path
import select
import subprocess
import tempfile
import time
from smoke import Client, NAME, ROOT


def pipeline(client, ident, tool, **args):
    if client.codex:
        client.send({"id":ident, "method":"mcpServer/tool/call", "params":{
            "server":NAME, "threadId":client.thread, "tool":tool, "arguments":args}})
    else:
        client.send({"jsonrpc":"2.0", "id":ident, "method":"tools/call",
                     "params":{"name":tool, "arguments":args}})


def collect(client, ids):
    results = {}
    while ids:
        msg = json.loads(client.inbox.get(timeout=10))
        if "method" in msg:
            assert "id" not in msg, msg["method"]
            continue
        ident = msg["id"]
        ids.remove(ident)
        reply = msg["result"]
        content = next(c["text"] for c in reply["content"] if c["type"] == "text")
        results[ident] = json.loads(content)
    return results


def run(client, fixture):
    client.connect()
    call = client.call
    assert call("status")["accessibilityTrusted"]
    for _ in range(40):
        time.sleep(.1)
        if not any(app["pid"] == fixture.pid for app in call("desk_apps")["apps"]):
            continue
        windows = call("desk_windows", pid=fixture.pid)["windows"]
        if len(windows) == 2 and any(w["focused"] for w in windows):
            break
    else:
        raise RuntimeError("Fixture not ready")
    window = next(w["id"] for w in windows if w["focused"])
    call("desk_focus", window=window)

    def inspect():
        return call("desk_inspect", window=window)

    def field(state):
        return next(row for row in state["controls"] if row["role"] == "AXTextField" and not row["secure"])

    for stop in ([True] if client.codex else [False, True]):
        state = inspect()
        call("desk_action", snapshot=state["snapshot"], id=field(state)["id"], action="focus")
        time.sleep(.1)
        call("desk_key", snapshot=inspect()["snapshot"], key="a", modifiers="cmd")
        fixture.stdin.write(b"monitor\n")
        fixture.stdin.flush()
        time.sleep(.1)
        state = inspect()
        assert field(state)["focused"]
        char = "Y" if stop else "X"
        pipeline(client, 901, "desk_type", snapshot=state["snapshot"], text=char * 512)
        assert select.select([fixture.stdout], [], [], 5)[0], "Did not see typing"
        assert fixture.stdout.readline() == b"typing\n"
        if stop:
            ids = {901,903}
            if not client.codex:
                pipeline(client, 902, "desk_release")
                ids.add(902)
            pipeline(client, 903, "desk_stop")
        else:
            # Numeric and string IDs must not alias. Cancel a queued release too.
            ids = {901, "901", 902}
            pipeline(client, "901", "status")
            pipeline(client, 902, "desk_release")
            for ident in (902, 901):
                client.send({"jsonrpc":"2.0", "method":"notifications/cancelled",
                             "params":{"requestId":ident}})
        results = collect(client, ids)
        partial = results[901]
        assert partial["outcome"] == "partial" and partial["code"] == "CANCELLED", results
        assert 0 < partial["postedCharacters"] < 512, partial
        if not client.codex:
            assert results[902]["code"] == "CANCELLED" and results[902]["outcome"] == "failed", results
        if stop:
            assert results[903]["paused"] and call("status")["paused"]
            assert call("desk_apps", reject=True).state["code"] == "PAUSED"
            assert not call("desk_resume")["paused"]
            assert call("desk_inspect", window=window, reject=True).state["code"] == "STALE_WINDOW"
            window = next(w["id"] for w in call("desk_windows", pid=fixture.pid)["windows"] if w["focused"])
        else:
            assert not results["901"]["paused"]
        time.sleep(.15)
        observed = field(inspect())["value"]
        assert observed == char * partial["postedCharacters"], (len(observed), partial)
        time.sleep(.15)
        assert field(inspect())["value"] == observed
        print("PASS", "desk_stop" if stop else "notifications/cancelled",
              len(observed), "of 512 characters observed, no replay")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--codex", action="store_true")
    opts = parser.parse_args()
    with tempfile.TemporaryDirectory() as tmp:
        binary = Path(tmp) / "Fixture"
        subprocess.run(["xcrun","swiftc","-swift-version","5",str(ROOT/"Tests/Fixture.swift"),"-o",str(binary)], check=True)
        client = Client(opts.codex)
        try:
            with subprocess.Popen([binary],stdin=subprocess.PIPE,stdout=subprocess.PIPE) as fixture:
                run(client,fixture)
        finally:
            client.close()

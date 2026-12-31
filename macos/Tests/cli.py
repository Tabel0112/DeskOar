"""Exercise private local sessions without desktop access or browser launch."""
import hashlib
import json
import os
from pathlib import Path
import socket
import stat
import subprocess
import uuid
from concurrent.futures import ThreadPoolExecutor

from smoke import BINARY, CORE, VERSION


def invoke(name, *args, stdin=None, error=None):
    proc = subprocess.run([BINARY, "--cli", "--session", name, *args], input=stdin,
                          capture_output=True, timeout=12)
    assert len(proc.stdout.splitlines()) == 1, (args, proc.returncode, proc.stderr)
    result = json.loads(proc.stdout)
    if error:
        assert proc.returncode != 0 and result["code"] == error, (args, result)
    else:
        assert proc.returncode == 0, (args, result)
    return result


def endpoint(name):
    path = BINARY.resolve()
    key = f"{path}:{path.stat().st_ino}:{VERSION}:{name}"
    digest = hashlib.sha256(key.encode()).hexdigest()[:32]
    return Path(f"/private/tmp/deskoar-{os.geteuid()}-{digest}/cli")


def disconnect_before_dispatch(name):
    path = endpoint(name)
    assert stat.S_IMODE(path.parent.stat().st_mode) == 0o700
    assert stat.S_IMODE(path.stat().st_mode) == 0o600
    # Hold the receiver at the first connection until the second has hung up.
    with socket.socket(socket.AF_UNIX) as blocker:
        blocker.connect(str(path))
        with socket.socket(socket.AF_UNIX) as abandoned:
            abandoned.connect(str(path))
            abandoned.sendall(b'{"name":"desk_resume","arguments":{}}\n')
    assert invoke(name, "status")["paused"]


def main():
    first = "cli-" + uuid.uuid4().hex[:12]
    other = first.upper()
    invalid = "INVALID_ARGUMENT"
    invoke("../bad", "list", error=invalid)
    invoke(first, "schema", "unknown", error=invalid)
    invoke(first, "web_open", error=invalid)
    invoke(first, "status", "[]", error=invalid)
    invoke(first, "status", "-", stdin=b'{"bad":"\xff"}', error=invalid)
    invoke(first, "status", "-", stdin=b"{}" + b" " * 1048575, error=invalid)
    assert set(invoke(first, "list")) == CORE
    assert invoke(first, "schema", "desk_inspect")["inputSchema"]["required"] == ["window"]
    try:
        assert invoke(first, "desk_stop")["paused"]
        disconnect_before_dispatch(first)
        state = invoke(first, "status", "-", stdin=b"{}\n")
        assert state["version"] == VERSION and state["profile"] == "core" and state["paused"]
        invoke(first, "desk_dom", '{"op":"tabs"}', error="PAUSED")
        invoke(first, "desk_inspect", '{"window":"old","waitMs":true}', error=invalid)
        invoke(first, "desk_stop", '{"extra":1}', error=invalid)
        invoke(first, "desk_batch", '{"window":"w","steps":[{"action":"setValue","label":"a"}]}', error=invalid)
        with ThreadPoolExecutor(4) as pool:
            answers = list(pool.map(lambda _: invoke(other, "status"), range(8)))
            assert all(not item["paused"] for item in answers)
        assert invoke(first, "status")["paused"]
        assert not invoke(first, "desk_resume")["paused"]
        assert not invoke(first, "status")["paused"]
        assert invoke(first, "desk_stop")["paused"]
        assert invoke(first, "close")["closed"]
        assert not endpoint(first).exists()
        assert not invoke(first, "status")["paused"]
    finally:
        for name in (first, other):
            assert invoke(name, "close")["closed"]
            assert not endpoint(name).exists()
    print("PASS CLI discovery, validation, named session state, concurrent startup, pause/resume and close")


if __name__ == "__main__":
    main()

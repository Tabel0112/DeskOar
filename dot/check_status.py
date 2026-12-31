"""Read the installed server status in the disposable Windows UI test."""
from pathlib import Path
import os
import sys

if os.environ.get("RUNNER_ENVIRONMENT") != "github-hosted" or os.environ.get("RUNNER_OS") != "Windows":
    raise SystemExit("Requires a hosted Windows desktop.")
sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "windows/tests"))
from protocol import server

with server([sys.argv[1], "--mcp"]) as c:
    c.rpc("initialize", dict(protocolVersion="2025-11-25", capabilities={},
                              clientInfo=dict(name="dot-setup-test", version="1")))
    c.send("notifications/initialized", {})
    s = c.call("status")
    assert s["version"] == "0.10.0"
    assert s["paused"] == (sys.argv[2] == "paused")
    assert (s["localAccess"] == "enabled") == (not s["paused"])
    print("PASS installed MCP status", s["version"], s["localAccess"], s["paused"])

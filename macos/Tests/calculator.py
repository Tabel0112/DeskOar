"""Opt-in live test. Requires an idle Calculator showing 0. Leaves 42 displayed."""
import time
import unicodedata
from smoke import Client


def inspect(client):
    return client.call("inspect", target="calculator")["controls"]


def readings(controls):
    return ["".join(c for c in str(item["value"]) if unicodedata.category(c) != "Cf").strip()
            for item in controls if item["role"] in {"AXStaticText", "AXTextField"} and "value" in item]


def run(client):
    client.connect()
    if not client.call("status")["accessibilityTrusted"]:
        raise RuntimeError("Accessibility not available to this process.")
    client.call("open_calculator")
    deadline = time.monotonic() + 4
    while True:
        try:
            controls = inspect(client)
            if controls:
                break
        except AssertionError:
            if time.monotonic() >= deadline:
                raise
        if time.monotonic() >= deadline:
            raise RuntimeError("No Calculator controls")
        time.sleep(.15)
    if readings(controls) != ["0"]:
        raise RuntimeError("Expected only 0 in the display. Stopping without changing Calculator.")
    old = None
    for choices in [("7",), ("乘", "Multiply", "multiply", "×"), ("6",), ("等于", "Equals", "equals", "=")]:
        controls = inspect(client)
        ids = [item["id"] for item in controls if item["pressable"] and item["label"] in choices]
        assert len(ids) == 1, f"Expected one button for {choices}"
        if old:
            client.call("click",target="calculator",id=old,reject=True)
        assert client.call("click",target="calculator",id=ids[0])["pressed"]
        old = ids[0]
        print("Pressed",choices[0])
        time.sleep(.18)
    deadline = time.monotonic() + 3
    while True:
        values = readings(inspect(client))
        if "42" in values:
            break
        if time.monotonic() >= deadline:
            raise RuntimeError("Calculator did not expose 42 in the result.")
        time.sleep(.15)
    print("PASS Codex → deskoar → Apple Calculator: 7 × 6 = 42, old IDs rejected")


if __name__ == "__main__":
    client = Client(True, fixtures=True)
    try:
        run(client)
    finally:
        client.close()

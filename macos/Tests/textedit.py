"""Run only with a fresh, blank, unsaved TextEdit window. Do not edit concurrently."""
import time
from smoke import Client


def run(client):
    client.connect()
    call = client.call
    assert call("status")["accessibilityTrusted"]
    draft = call("bind_textedit")
    assert draft["text"] == ""
    print("Bound blank TextEdit document")
    sample = "\n".join(f"{i:03}   DeskOar · 滚动测试" for i in range(1, 151))
    call("type_text", target="textedit", text=sample)
    try:
        state = call("inspect", target="textedit")
        assert state["text"] == sample
        print("PASS multiline Unicode text readback", len(sample.splitlines()), "lines")
        time.sleep(.35)
        call("scroll", target="textedit", pixels=-4096)
        time.sleep(.25)
        before = call("inspect", target="textedit").get("scrollFraction")
        call("scroll", target="textedit", pixels=480)
        time.sleep(.25)
        after = call("inspect", target="textedit").get("scrollFraction")
        print("TextEdit scroll position", before, "→", after)
        assert before is not None and after is not None and 0 <= before < after <= 1
    finally:
        # Restore only our exact sample. Never delete anything edited by a person.
        if call("inspect", target="textedit")["text"] == sample:
            call("type_text", target="textedit", text="")
            assert call("inspect", target="textedit")["text"] == ""
            print("Restored initial empty draft")
    print("PASS Codex → deskoar → TextEdit")


if __name__ == "__main__":
    client = Client(True, fixtures=True)
    try:
        run(client)
    finally:
        client.close()

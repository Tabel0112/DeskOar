"""End-to-end checks on embedded pages. No external URLs are opened."""
import argparse
from pathlib import Path
from smoke import Client


def control(state, label):
    items = [c for c in state["controls"] if c["label"] == label]
    assert len(items) == 1, (label, state.get("page"), [c["label"] for c in state["controls"]])
    return items[0]


def run(client, screenshots=None):
    client.connect()
    call = client.call

    def inspect():
        return call("web_inspect")

    def action(label, text=None, reject=False):
        target = control(inspect(), label)
        if text is None:
            return call("web_click", id=target["id"], reject=reject)
        return call("web_fill", id=target["id"], text=text, reject=reject)

    def snapshot(name):
        data = call("web_screenshot", image=True)
        if screenshots:
            (screenshots / (name + ".png")).write_bytes(data)
        return data

    call("web_inspect", reject=True)
    for page in ["https://example.invalid/", "file:///nonexistent", "../catalog", "unknown"]:
        call("web_open", page=page, reject=True)
    call("web_open", page="catalog", url="unexpected", reject=True)
    call("web_open", page="catalog")
    assert call("status")["webOpen"]
    assert any(w["target"] == "web" for w in call("list_windows")["windows"])
    first = inspect()
    print("Loaded", first["title"], "scrollable", first["maxScroll"])
    assert first["page"] == "catalog" and "共 6 条路线" in first["text"], first
    catalog = snapshot("web-catalog")
    call("web_back", reject=True)
    call("web_scroll", pixels=290)
    assert inspect()["scrollY"] == min(290, first["maxScroll"]) > 0
    call("web_scroll", pixels=-4096)
    assert inspect()["scrollY"] == 0
    old_link = control(first,"查看松林湖环线")["id"]
    action("难度","medium")
    assert "共 3 条路线" in inspect()["text"]
    call("web_click", id=old_link, reject=True)
    action("难度","nonexistent",reject=True)
    assert control(inspect(),"难度")["value"] == "medium"
    action("搜索路线","松林湖")
    assert "没有匹配" in inspect()["text"]
    action("重置")
    action("搜索路线","松林湖")
    assert "共 1 条路线" in inspect()["text"]
    print("PASS scroll, filter, no results, hidden control, reset, search")
    action("查看松林湖环线")
    assert inspect()["page"] == "detail"
    call("web_click", id=old_link, reject=True)
    action("生成计划", reject=True)
    action("同行人","X" * 43, reject=True)
    action("同行人","小林")
    action("出发时间","pm")
    action("加上返程提醒")
    assert control(inspect(),"加上返程提醒")["checked"] is True
    literal = 'a"b\n<em>测试</em>'
    action("备忘",literal)
    assert control(inspect(),"备忘")["value"] == literal
    action("生成计划")
    assert "<em>测试</em>" in inspect()["text"]
    action("备忘","水壶、相机和雨衣")
    action("生成计划")
    plan = inspect()
    expected = "计划已生成 · 小林 · 14:30 · 含返程提醒 · 水壶、相机和雨衣"
    assert expected in plan["text"], plan["text"]
    assert snapshot("web-plan") != catalog
    print("PASS",expected)
    call("web_back")
    assert inspect()["page"] == "catalog"
    call("web_click", id=old_link, reject=True)
    call("web_back", reject=True)
    call("web_open", page="blocked")
    for label in ["外部链接","本地路径","未注册页面"]:
        assert "blocked" in action(label,reject=True).lower()
        assert inspect()["page"] == "blocked"
    removed = control(inspect(),"移除控件")["id"]
    call("web_click", id=removed)
    call("web_click", id=removed, reject=True)
    action("返回路线库")
    assert inspect()["page"] == "catalog"
    assert call("web_close")["closed"]
    call("web_inspect", reject=True)
    assert not call("status")["webOpen"]
    assert all(w["target"] != "web" for w in call("list_windows")["windows"])
    call("web_screenshot", reject=True)
    call("web_open", page="detail")
    assert control(inspect(),"同行人")["value"] == ""
    assert call("web_close")["closed"]
    print("PASS back, stale IDs, blocked links, close and fresh session")
    print("PASS", "Codex → DeskOar → WKWebView" if client.codex else "stdio → WKWebView")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--codex", action="store_true")
    parser.add_argument("--screenshots", type=Path, help="An existing directory for the two fixture images")
    args = parser.parse_args()
    c = Client(args.codex, fixtures=True)
    try:
        run(c, args.screenshots)
    finally:
        c.close()

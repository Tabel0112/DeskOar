"""Opt-in loopback Chrome benchmark. Uses a disposable profile and real foreground input."""
import argparse
import http.server
import json
from pathlib import Path
import statistics
import subprocess
import tempfile
import threading
import time
from browser import CHROME
from smoke import Client, ROOT


class Catalog(http.server.BaseHTTPRequestHandler):
    def do_GET(self):
        if self.path != '/':
            self.send_error(404)
            return
        self.send_response(200)
        self.send_header('Content-Type', 'text/html; charset=utf-8')
        self.end_headers()
        self.wfile.write((ROOT.parent / 'benchmarks/catalog.html').read_bytes())

    def log_message(self, *args):
        pass


def measure(c, chrome, url, individual):
    c.connect()
    assert c.call('status')['accessibilityTrusted']
    for _ in range(50):
        time.sleep(.2)
        if not any(a['pid'] == chrome.pid for a in c.call('desk_apps')['apps']):
            continue
        candidates = [w for w in c.call('desk_windows', pid=chrome.pid)['windows']
                      if 'Northlake Catalog Test' in w['title']]
        if len(candidates) == 1:
            break
    else:
        raise RuntimeError('No unique test window')
    window = candidates[0]['id']
    # A startup window can have the final title before Chrome exposes its actions.
    c.call('desk_focus', window=window)
    time.sleep(2.4)
    responses = []

    def call(tool, **args):
        state = c.call(tool, **args)
        responses.append(len(json.dumps(state, ensure_ascii=False, separators=(',', ':')).encode()))
        return state

    def find(view, label):
        rows = [r for r in view['controls'] if label in (r.get('label'), r.get('value'))]
        assert len(rows) <= 1
        return rows[0] if rows else None

    def wait(label):
        for _ in range(45):
            view = call('desk_inspect', window=window, limit=350)
            if view.get('url') == url and find(view, label):
                return view
            time.sleep(.015 if view.get('url') else .12)
        raise AssertionError((label,view.get('url'),view.get('visitedNodes'),view.get('pageIdentity')))

    def select(view, label):
        return dict(snapshot=view['snapshot'], id=find(view, label)['id'], action='press')

    def observe(tool, marker, mode='full', **args):
        state = call(tool, after=mode, waitFor=marker, waitMs=3000, **args)
        assert state.get('matched'), str(state)[:500]
        return state['view']

    item = '编号 NL-6073 · USB-C · 续航 8 小时'
    for _ in range(30):
        ready = call('desk_inspect', window=window, limit=350)
        if (ready.get('url') == url and 'press' in (find(ready, '重置样本') or {}).get('actions', [])
                and 'setValue' in (find(ready, '搜索框') or {}).get('actions', [])):
            break
        time.sleep(.12)
    else:
        raise AssertionError(('Chrome controls unavailable', ready.get('url'), ready.get('visitedNodes'),
                              find(ready, '重置样本'), find(ready, '搜索框')))
    elapsed = []
    for i in range(6):
        call('desk_action', **select(wait('重置样本'), '重置样本'))
        wait('请输入商品关键词')
        responses.clear()
        start = time.perf_counter()
        if individual:
            view = wait('搜索框')
            field = find(view, '搜索框')
            assert field['value'] == ''
            call('desk_action', action='setValue', snapshot=view['snapshot'], id=field['id'], text='骑行灯')
            view = wait('搜索')
            assert find(view, '搜索框')['value'] == '骑行灯'
            call('desk_action', **select(view, '搜索'))
            time.sleep(.12)
            call('desk_action', **select(wait('USB 充电'), 'USB 充电'))
            time.sleep(.14)
            view = wait('极光 600 详情')
            assert find(view, '已选 USB 充电')
            call('desk_action', **select(view, '极光 600 详情'))
            time.sleep(.08)
            wait(item)
        else:
            results = observe('desk_search', 'USB 充电', window=window, query='骑行灯', expectedOrigin=url.rstrip('/'))
            view = observe('desk_action', '极光 600 详情', **select(results, 'USB 充电'))
            assert find(view, '已选 USB 充电')
            detail = observe('desk_action', 'NL-6073', 'read', **select(view, '极光 600 详情'))
            assert item in detail['text']
        elapsed.append(round((time.perf_counter() - start)*1000, 1))
        print('warmup' if not i else i, elapsed[-1], 'ms', len(responses), 'calls', sum(responses), 'bytes', flush=True)
    print('PASS catalog median ms', statistics.median(elapsed[1:]))


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--codex', action='store_true')
    parser.add_argument('--individual', action='store_true')
    args = parser.parse_args()
    with tempfile.TemporaryDirectory() as profile, http.server.ThreadingHTTPServer(('127.0.0.1', 0), Catalog) as server:
        threading.Thread(target=server.serve_forever, daemon=True).start()
        url = 'http://127.0.0.1:%d/' % server.server_port
        chrome = subprocess.Popen([CHROME, '--user-data-dir='+profile, '--disable-background-networking',
                                   '--disable-sync', '--no-first-run', '--no-default-browser-check',
                                   '--window-size=1150,860', url], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        try:
            client = Client(args.codex)
            try:
                measure(client, chrome, url, args.individual)
            finally:
                client.close()
        finally:
            if chrome.poll() is None:
                chrome.terminate()
                chrome.wait(timeout=15)
            server.shutdown()

"""Opt-in. Local test page in a disposable Chrome profile, separate from personal tabs."""
import argparse
import http.server
import tempfile
import threading
import time
import subprocess
from smoke import Client
from desktop import center
from benchmark import benchmark

CHROME = '/Applications/Google Chrome.app/Contents/MacOS/Google Chrome'
PAGE = b'''<!doctype html><meta charset="utf-8"><title>DeskOar Browser Test</title>
<style>body{height:3000px;margin:40px;font:20px system-ui} input,button{font:inherit;padding:8px}
p{position:fixed;bottom:40px}</style>
<label>Sample <input aria-label="Test input" id="sample"></label>
<button onclick="result.textContent='Received '+sample.value">Check value</button>
<div id="result">Waiting</div>
<button onclick="location.href='/next'">Next page</button>
<p id="position">Top</p>
<script>onscroll=()=>position.textContent='Scrolled '+Math.round(scrollY)</script>'''


class Handler(http.server.BaseHTTPRequestHandler):
    def do_GET(self):
        self.send_response(200)
        self.send_header('Content-Type','text/html')
        self.end_headers()
        if self.path == "/other":
            self.wfile.write(b"<title>DeskOar Other</title><h1>Second tab marker</h1>")
            return
        self.wfile.write(PAGE)
        if self.path == "/next":
            self.wfile.write(b"""<button onclick="window.open('/other','_blank')">Open other tab</button>
                <div role="tablist"><button role="tab">Page-only tab</button></div>
                <span>Repeated sample</span><br><span>Repeated sample</span>""")
            self.wfile.write(b"<div style='margin-top:1800px'>")
            for n in range(220):
                self.wfile.write(f"<button>Item {n}</button>".encode())
            self.wfile.write(b"</div>")
    def log_message(self,*args):
        pass


def run(client, process, url, samples):
    client.connect()
    call = client.call
    window = None
    time.sleep(2)
    for _ in range(60):
        assert process.poll() is None
        time.sleep(.25)
        if not any(a['pid']==process.pid for a in call('desk_apps')['apps']):
            continue
        rows = call('desk_windows',pid=process.pid)['windows']
        for w in rows:
            if 'DeskOar Browser Test' in w['title']:
                window=w['id']
        if window:
            break
    assert window, 'Chrome test window unavailable'
    call('desk_focus',window=window)
    time.sleep(.6)

    def inspect():
        time.sleep(.2)
        return call('desk_inspect',window=window,limit=350)

    def find(data,label):
        rows = [c for c in data['controls'] if label in (c.get('label'),c.get('value'))]
        assert rows, (label,data.get('url'),len(data['controls']),[(c['role'],c['label']) for c in data['controls'][:16]])
        return rows[0]

    data = inspect()
    for _ in range(10):
        if data.get('url') == url:
            break
        data = inspect()
    assert data.get('url')==url, (data.get('url'),[(c['role'],c['label']) for c in data['controls']])
    assert data['pageIdentity'] == 'observed' and data['elapsedMs'] > 0
    if samples:
        benchmark(call, window, url, samples)
        data = inspect()
    if call('status')['screenRecordingPreflight']:
        full = call('desk_screenshot',snapshot=data['snapshot'],image=True)
        detail = call('desk_screenshot',snapshot=data['snapshot'],x=20,y=100,width=480,height=250,image=True)
        assert full != detail
        bad = call('desk_screenshot',snapshot=data['snapshot'],x=20,y=100,width=65535,height=250,reject=True)
        assert bad.state['code'] == 'INVALID_ARGUMENT'
    field = find(data,'Test input')
    sample = 'DeskOar 中文 42'
    call('desk_action',snapshot=data['snapshot'],id=field['id'],action='setValue',text=sample)
    data = inspect()
    assert find(data,'Test input')['value']==sample
    assert sample not in str(call('desk_inspect',window=window,mode='read'))
    data = inspect()
    call('desk_click_at',snapshot=data['snapshot'],**center(find(data,'Check value')))
    for _ in range(8):
        data = inspect()
        if any('Received '+sample in (c.get('label'),c.get('value')) for c in data['controls']):
            break
    print('Readback', [c.get('value') for c in data['controls'] if c['role']=='AXStaticText'][:4])
    find(data,'Received '+sample)
    print('PASS Chrome HTTP page, AX write and coordinate click verified via page output')
    call('desk_scroll',snapshot=data['snapshot'],x=250,y=340,pixels=200)
    data = inspect()
    assert any('Scrolled ' in str(c) for c in data['controls'])
    view = call('desk_inspect',window=window,mode='read')
    assert any('Scrolled ' in line for line in view['text']),view
    assert 'snapshot' not in view and 'controls' not in view
    data = inspect()
    print('PASS Chrome document scroll and readback')
    call('desk_scroll',snapshot=data['snapshot'],x=250,y=340,pixels=-500)
    data = inspect()
    call('desk_action',snapshot=data['snapshot'],id=find(data,'Next page')['id'],action='press')
    after=inspect()
    assert after.get('url')==url+'next',after.get('url')
    assert find(after,'Test input').get('value','')==''
    print('PASS Chrome AX button and same-title navigation to fresh document')
    limited = call('desk_inspect',window=window,limit=20,previewNodes=80)
    assert limited['truncated'] and limited['traversalTruncated'] and limited['visitedNodes'] <= 80
    assert limited['preview'] and 'snapshot' not in limited
    assert all('actions' not in row and 'id' not in row for row in limited['controls'])
    find(limited, 'Test input')
    find(limited, 'Waiting')
    expired = call('desk_action',snapshot=after['snapshot'],id=find(after,'Check value')['id'],
                   action='press',reject=True)
    assert expired.state['code'] == 'STALE_SNAPSHOT'
    print('PASS preview limits work and invalidates action handles',after['visitedNodes'],'to',limited['visitedNodes'])
    if samples:
        benchmark(call, window, url+'next', samples)

    view = call('desk_inspect',window=window,mode='read')
    assert 'Waiting' in view['text'] and view['text'].count('Repeated sample') == 1,view
    assert 'Item 0' not in view['text'] and 'Top' in view['text'],view
    assert call('desk_inspect',window=window,mode='read',previewNodes=80)['visitedNodes'] <= 80
    assert call('desk_inspect',window=window,mode='read',limit=1)['truncated']
    data = inspect()
    call('desk_action',snapshot=data['snapshot'],id=find(data,'Open other tab')['id'],action='press')
    def wait_page(path, marker):
        for _ in range(12):
            time.sleep(.22)
            view = call('desk_inspect',window=window,mode='read')
            if view.get('url') == url+path and marker in view['text']:
                return
        raise AssertionError((path,view))

    wait_page('other','Second tab marker')
    data = inspect()
    assert call('desk_key',snapshot=data['snapshot'],key='1',modifiers='cmd')['keySent']
    assert call('desk_key',snapshot=data['snapshot'],key='1',modifiers='cmd',reject=True).state['code']=='STALE_SNAPSHOT'
    wait_page('next','Waiting')
    print('PASS Chrome cmd+1 switch, page readback and stale handle rejection')
    tabs = call('desk_inspect',window=window,mode='tabs')
    assert 'Page-only tab' not in str(tabs) and 'Repeated sample' not in str(tabs),tabs
    assert call('desk_screenshot',snapshot=tabs['snapshot'],reject=True).state['code']=='ACTION_UNAVAILABLE'
    print('Chrome tabs',[(c['role'],c['label'],c['actions'],c.get('selected')) for c in tabs['controls']])
    target = next(c for c in tabs['controls'] if 'DeskOar Other' in c['label'])
    assert target['actions'] == ['press']
    call('desk_action',snapshot=tabs['snapshot'],id=target['id'],action='press')
    wait_page('other','Second tab marker')
    print('PASS native tab press and verified URL + visible page marker')


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--codex',action='store_true')
    parser.add_argument('--samples', type=int, default=0)
    opts = parser.parse_args()
    if not 0 <= opts.samples <= 200:
        parser.error('Choose 0–200 benchmark samples')
    with tempfile.TemporaryDirectory() as profile, http.server.ThreadingHTTPServer(('127.0.0.1',0), Handler) as server:
        threading.Thread(target=server.serve_forever,daemon=True).start()
        url = 'http://127.0.0.1:%d/' % server.server_port
        client = Client(opts.codex)
        chrome = subprocess.Popen([CHROME,'--user-data-dir='+profile,'--disable-background-networking','--disable-sync',
                                   '--no-first-run','--no-default-browser-check','--window-size=880,680',url],
                                  stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL)
        try:
            run(client,chrome,url,opts.samples)
        finally:
            if chrome.poll() is None:
                chrome.terminate()
                chrome.wait(timeout=15)
            server.shutdown()
            client.close()

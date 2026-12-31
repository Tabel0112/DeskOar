"""Each request is a new process. Only use the hosted Windows modes on disposable CI."""
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import os
from pathlib import Path
import secrets
import subprocess
import sys
import threading
import time

from workflow import STEPS, DIRECTORY

ROOT = Path(__file__).resolve().parents[1]
SESSION = 'trial_' + secrets.token_hex(6)
EXE = ROOT / 'macos/bin/deskoar'


def run(*args, data=None, reject=False, session=SESSION):
    text = json.dumps(data, ensure_ascii=False).encode() if data is not None else b''
    p = subprocess.run([str(EXE), '--cli', '--session', session, *args], input=text,
                       stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=30)
    assert (p.returncode != 0) == reject, (args, p.returncode, p.stdout[:450], p.stderr[:450])
    result = json.loads(p.stdout.decode('utf-8-sig'))
    if reject:
        assert result.get('code'), result
    return result


class Demo(BaseHTTPRequestHandler):
    def do_GET(self):
        if self.path == '/catalog':
            data = (ROOT/'benchmarks/catalog.html').read_bytes()
        elif self.path == '/counter':
            data = DIRECTORY.encode()
        else:
            self.send_error(404)
            return
        self.send_response(200)
        self.send_header('Content-Type','text/html;charset=utf-8')
        self.end_headers()
        self.wfile.write(data)

    def log_message(self, *args):
        pass


def browser(origin):
    def dom(**kw):
        return run('desk_dom', '-', data=kw)
    tab = dom(op='open', url=origin+'/catalog', browser='chrome')['tab']
    target = dict(tab=tab, expectedOrigin=origin)
    snapshot = dom(op='read', waitFor='请输入商品关键词', waitMs=3000, **target)['snapshot']
    start = time.monotonic()
    batch = dict(op='batch', steps=STEPS, snapshot=snapshot, **target)
    result = dom(**batch)
    assert result['completed'] == 3 and 'NL-6073' in str(result['items']), str(result)[:500]
    print('PASS fresh CLI processes share a browser, search and two clicks, ms',
          round(1000*(time.monotonic()-start)), flush=True)
    run('desk_dom','-',data=batch,reject=True)
    assert 'NL-6073' in str(dom(op='read', **target)['items'])
    counter = dom(op='open', url=origin+'/counter', browser='chrome')['tab']
    target['tab'] = counter
    page = dom(op='read', waitFor='Idle', waitMs=3000, **target)
    stop = dom(op='batch', snapshot=page['snapshot'], steps=[
        dict(op='click',label='Count',waitFor='clicked 1'),
        dict(op='click',label='Duplicate'),dict(op='click',label='Count')], **target)
    assert stop['partial'] and stop['completed']==1, str(stop)[:500]
    checked = str(dom(op='read', **target)['items'])
    assert 'clicked 1' in checked and 'clicked 2' not in checked
    assert dom(op='close')['closed']
    print('PASS rejected stale write, ambiguous middle step stopped without replay',flush=True)


def cancellation():
    """Interrupt a real caller during a delayed read. Confirm the same batch normally completes."""
    for interrupt in (False, True):
        app = subprocess.Popen(['build/HostedPanel.exe','cli-target'],stdout=subprocess.PIPE)
        try:
            assert app.stdout.readline().strip()==b'ready'
            win, = run('desk_windows','-',data={'pid':app.pid})['windows']
            assert win['title']=='CLI cancellation'
            run('desk_focus','-',data={'window':win['id']})
            args = dict(window=win['id'],steps=[
                dict(action='press',label='Start wait',waitFor='Ready now'),
                dict(action='press',label='Continue test',waitFor='Did continue')])
            with subprocess.Popen([str(EXE),'--cli','--session',SESSION,'desk_batch','-'],
                                  stdin=subprocess.PIPE,stdout=subprocess.PIPE) as client:
                client.stdin.write(json.dumps(args).encode())
                client.stdin.close()
                if interrupt:
                    assert app.stdout.readline().strip()==b'started'
                    client.kill()
                else:
                    out=client.stdout.read()
                    assert json.loads(out)['completed']==2, out[:450]
                client.wait(timeout=10)
            # A final read is serialized behind the batch and waits for the timer.
            expected = 'Ready now' if interrupt else 'Did continue'
            state = run('desk_inspect','-',data=dict(window=win['id'],mode='read',waitFor=expected,waitMs=2500))
            assert state['matched'] and expected in str(state['text']), str(state)[:350]
        finally:
            app.terminate()
            app.wait(timeout=6)
    print('PASS killed CLI client during first wait prevents second action, normal control completed',flush=True)


def main(mode):
    global EXE
    if mode.startswith('--windows'):
        assert os.environ.get('RUNNER_ENVIRONMENT')=='github-hosted' and os.name=='nt'
        EXE = Path(os.environ['LOCALAPPDATA']) / 'Programs/MacDesk/DeskOar-0.11.0.exe'
        skill = (Path.home()/'.agents/skills/deskoar-dot/SKILL.md').read_text('utf-8-sig')
        assert str(EXE) in skill and '__DESKOAR_BIN__' not in skill
    paused = mode == '--windows-paused'
    assert 'desk_route' in run('list')
    assert run('schema','desk_action')['inputSchema']['type']=='object'
    run('status', session='../bad', reject=True)
    run('status','{',reject=True)
    other = SESSION + '_b'
    try:
        s = run('status')
        assert s['version']=='0.11.0' and s['paused']==paused, s
        if paused:
            assert run('desk_apps',reject=True)['code']=='PAUSED'
            assert run('desk_resume')['paused']
            print('PASS panel pause enforced across CLI processes')
            return
        assert run('desk_stop')['paused']
        assert run('status')['paused'] and not run('status',session=other)['paused']
        assert run('desk_apps',reject=True)['code']=='PAUSED'
        assert not run('desk_resume')['paused']
        run('desk_windows','-',data={'pid':'invalid'},reject=True)
        print('PASS CLI discovery, errors, pause persistence, named session isolation',flush=True)
        if mode == '--windows-enabled':
            cancellation()
        if mode != '--basic':
            with ThreadingHTTPServer(('127.0.0.1',0),Demo) as http:
                threading.Thread(target=http.serve_forever,daemon=True).start()
                try:
                    browser('http://127.0.0.1:%d'%http.server_port)
                finally:
                    http.shutdown()
    finally:
        # Keep the paused process resident. The hosted uninstall must stop it.
        if not paused:
            run('close')
            run('close',session=other)


if __name__ == '__main__':
    assert len(sys.argv)==2 and sys.argv[1] in ('--windows-enabled','--windows-paused','--basic','--mac-browser')
    main(sys.argv[1])

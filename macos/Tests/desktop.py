"""Exercise desk_* against two disposable, identically titled windows in a separate process."""
import argparse
from pathlib import Path
import subprocess
import tempfile
import time
from smoke import Client, ROOT


def center(c):
    frame = c['frame']
    return {k: round(frame[k]+frame[size]/2) for k, size in [('x','width'), ('y','height')]}


def run(client, fixture):
    client.connect()
    call = client.call
    status = call('status')
    print('Permissions', status)
    assert status['accessibilityTrusted'], 'Accessibility required for the desktop test'
    for _ in range(40):
        if any(a['pid'] == fixture.pid for a in call('desk_apps')['apps']):
            break
        time.sleep(.1)
    else:
        raise RuntimeError("Test app unavailable")
    for _ in range(40):
        time.sleep(.15)
        windows = call('desk_windows',pid=fixture.pid)['windows']
        if len(windows) == 2 and any(w['focused'] for w in windows):
            break
    assert len(windows) == 2 and windows[0]['title'] == windows[1]['title'], windows
    active = next(w['id'] for w in windows if w['focused'])
    other = next(w['id'] for w in windows if not w['focused'])
    call('desk_inspect', window=other, reject=True)
    call('desk_focus', window=active)

    def inspect(**kwargs):
        time.sleep(.14)
        data = call('desk_inspect',window=active,**kwargs)
        assert 'fixture-private' not in str(data)
        assert data['outcome'] == 'verified' and data['pageIdentity'] == 'unavailable'
        assert 0 < data['visitedNodes'] <= 1500 and data['elapsedMs'] >= 0
        return data

    def one(data, role, label=None):
        matches = [c for c in data['controls'] if c['role'] == role and
                   (label is None or label == c['label'])]
        assert len(matches) == 1, (role,label,[(c['role'],c['label']) for c in data['controls']])
        return matches[0]

    def read(data):
        return [c.get('value') or c.get('label') for c in data['controls'] if c['role']=='AXStaticText']

    def send(stage, name, **kwargs):
        return call('desk_'+name, snapshot=stage['snapshot'], **kwargs)

    def control(stage, element, action, **kwargs):
        return send(stage, 'action', id=element['id'],action=action, **kwargs)

    def simulate(command):
        fixture.stdin.write((command+'\n').encode())
        fixture.stdin.flush()
        time.sleep(.2)

    assert inspect(limit=1)['truncated']
    limited = inspect(limit=1)
    assert send(limited,'screenshot',reject=True).state['code'] == 'ACTION_UNAVAILABLE'
    assert send(limited,'screenshot',x=0,y=0,width=125,height=125,reject=True).state['code'] == 'ACTION_UNAVAILABLE'
    view = inspect(mode='read')
    assert 'Idle' in view['text'] and 'controls' not in view and 'snapshot' not in view
    assert send(limited,'screenshot',reject=True).state['code'] == 'STALE_SNAPSHOT'
    for op in ('click_at', 'scroll'):
        stage = inspect()
        secure = next(c for c in stage['controls'] if c['secure'])
        assert not secure['actions'] and 'value' not in secure
        extra = {'pixels': 30} if op == 'scroll' else {}
        send(stage,op,**center(secure),**extra,reject=True)
    stage = inspect()
    send(stage,'click_at',**center(one(stage,'AXButton','Disabled')),reject=True)
    print('PASS protected window capture and protected or disabled pointer targets blocked')
    initial = inspect()
    field = next(c for c in initial['controls'] if c['role']=='AXTextField' and not c['secure'])
    sample = 'Local 中文'
    simulate('edit')
    assert control(initial,field,'setValue',text='stale',reject=True).state['code'] == 'FIELD_CHANGED'
    assert 'Parallel edit' not in str(inspect(mode='read'))
    for command, marker, shown in [('long','valueTruncated','x'*512),
                                   ('address','valueRedacted','https://example.invalid/page'),
                                   ('localized','valueRedacted','https://example.invalid/page')]:
        simulate(command)
        stage = inspect()
        assert 'hidden=fixture' not in str(stage) and 'unseen' not in str(stage)
        row = next(c for c in stage['controls'] if c.get(marker))
        assert row['value'] == shown and 'setValue' not in row['actions']
        error = control(stage,row,'setValue',text='forbidden',reject=True)
        assert error.state['code'] == 'ACTION_UNAVAILABLE'
        assert any(c.get(marker) and c['value'] == shown for c in inspect()['controls'])
    print('PASS truncated and redacted values cannot be overwritten with setValue')
    simulate('edit')
    initial = inspect()
    field = next(c for c in initial['controls'] if c.get('value') == 'Parallel edit')
    assert control(initial, field,'setValue', text=sample)['outcome'] == 'dispatched'
    assert control(initial, field,'setValue', text='stale', reject=True).state['code'] == 'STALE_SNAPSHOT'
    filled = inspect()
    assert any(c.get('value') == sample for c in filled['controls']), filled
    control(filled,one(filled,'AXButton','Apply'),'press')
    pressed = inspect()
    assert 'Done 1 '+sample in read(pressed), read(pressed)
    print('PASS AX setValue, press, expired snapshot and independent readback')
    control(pressed,one(pressed,'AXButton','Disabled'),'press', reject=True)
    for operation in ('press','click_at','scroll'):
        stage = inspect()
        button = one(stage,'AXButton','Apply')
        simulate('swap')
        if operation == 'press':
            error = control(stage,button,'press',reject=True)
        else:
            extra = {'pixels':100} if operation == 'scroll' else {}
            error = send(stage,operation,**center(button),**extra,reject=True)
        assert error.state['code'] == 'TARGET_CHANGED', error.state
        assert 'Done 1 '+sample in read(inspect())
        simulate('swap')
    print('PASS same-window layout shifts blocked for AX, pointer and scroll')
    stage = inspect()
    send(stage,'click_at',x=600,y=61,reject=True)
    stage = inspect()
    send(stage,'click_at',**center(one(stage,'AXButton','Apply')))
    clicked = inspect()
    assert 'Done 2 '+sample in read(clicked), read(clicked)
    send(clicked,'scroll',pixels=116,**center(one(clicked,'AXScrollArea')))
    time.sleep(.25)
    scrolled = inspect()
    assert any(str(v).startswith('Offset ') and int(v.split()[-1])>0 for v in read(scrolled)), read(scrolled)
    print('PASS coordinate click and scrolling',read(scrolled))
    field = next(c for c in scrolled['controls'] if c['role']=='AXTextField' and not c['secure'])
    control(scrolled,field,'focus')
    send(inspect(),'key',key='a',modifiers='cmd')
    typed = 'Text 你好 🌲'
    result = send(inspect(),'type',text=typed)
    assert result['outcome'] == 'dispatched' and result['postedCharacters'] == len(typed)
    state = inspect()
    assert any(c.get('value') == typed for c in state['controls']), [c.get('value') for c in state['controls']]
    print('PASS focus, cmd+a, Unicode input')
    simulate('interrupt')
    text = 'abcdef'*12
    stopped = send(inspect(),'type',text=text,reject=True).state
    assert stopped['code'] == 'PARTIAL_INPUT' and stopped['outcome'] == 'partial', stopped
    assert 0 < stopped['postedCharacters'] < len(text), stopped
    state = inspect()
    partial = next(c for c in state['controls'] if c['role']=='AXTextField' and not c['secure'])['value']
    assert partial and text.startswith(partial) and len(partial) <= stopped['postedCharacters'], (partial, stopped)
    assert send(state,'type',text='blocked',reject=True).state['code'] in ('ACTION_UNAVAILABLE','FOCUS_CHANGED')
    print('PASS focus changed after first edit', stopped['postedCharacters'], 'posted,', len(partial), 'observed')
    state = inspect()
    simulate('secure')
    send(state,'type',text='blocked',reject=True)
    send(inspect(),'type',text='blocked',reject=True)
    stage = inspect()
    simulate('switch')
    send(stage,'click_at',**center(one(stage,'AXButton','Apply')),reject=True)
    assert call('desk_focus',window=active)['focused']
    stage = inspect()
    simulate('move')
    send(stage,'click_at',**center(one(stage,'AXButton','Apply')),reject=True)
    restored = inspect()
    assert 'Done 2 '+sample in read(restored)
    call('desk_windows',pid=fixture.pid)
    call('desk_inspect',window=active,reject=True)
    call('desk_release')
    send(restored,'screenshot',reject=True)
    print('PASS secure focus, identical-title window switch, window move, relist, release')


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--codex',action='store_true')
    args = parser.parse_args()
    with tempfile.TemporaryDirectory() as tmp:
        binary = Path(tmp)/'Fixture'
        subprocess.run(['xcrun','swiftc','-swift-version','5',str(ROOT/'Tests/Fixture.swift'),'-o',str(binary)], check=True)
        client = Client(args.codex)
        try:
            with subprocess.Popen([binary],stdin=subprocess.PIPE) as fixture:
                run(client,fixture)
        finally:
            client.close()

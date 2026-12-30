"""Real browser integration via desk_dom. The server never sees a script from the test."""
from pathlib import Path
import statistics
import time

DEMO = """<!doctype html><html lang="zh"><meta charset="utf-8"><meta name="google" content="notranslate">
<title>DeskOar DOM</title>
<style>body{font:18px system-ui}button,input,select{margin:8px;padding:6px}</style>
<h1>DOM controls</h1>
<form id="f" onsubmit="event.preventDefault(); count++; msg.textContent='submitted '+count+' '+q.value">
<input aria-label="Search box" id="q" type="search" oninput="msg.textContent='typing '+this.value">
<button>Search</button></form><output id="msg">Ready</output>
<div><input id="draft" aria-label="Draft" oninput="other.textContent='typed '+this.value">
<select aria-label="Filter" onchange="other.textContent='filter '+this.value">
<option>Any</option><option>Small</option></select></div><p id="other">Idle</p>
<input type=password value="never-disclose"><textarea hidden>never-disclose</textarea>
<div data-private>never-disclose</div><div contenteditable>never-disclose</div>
<img alt="Image sample" width="140" height="35">
<table><tr><td>Pack</td><td>12</td></tr><tr><td>Pack</td><td>12</td></tr></table>
<button onclick="this.replaceWith(this.cloneNode(true));other.textContent='changed'">Replace</button>
<button onclick="count++;other.textContent='single '+count">Once</button>
<button onclick="setTimeout(()=>document.querySelector('#live').replaceWith(document.querySelector('#live').cloneNode(true)),150)">Delay</button>
<button id="live" onclick="other.textContent='unexpected'">Live control</button>
<button onclick="history.pushState({},'','/history');other.textContent='next marker'">Next</button>
<div style="margin-top:1500px">End marker</div><script>let count=0</script>"""


def pick(view, label):
    found = [r['id'] for r in view['items'] if r.get('text') == label and 'id' in r]
    assert len(found)==1, (label, str(view)[:650])
    return found[0]


def exercise(c, origin, reject, browser='chrome', sample=True):
    def do(op, **args):
        return c.call('desk_dom',op=op,**args)

    def read(tab, phrase):
        result = do('read',tab=tab,expectedOrigin=origin,waitFor=phrase,waitMs=3000)
        assert result['matched'], str(result)[:700]
        return result

    def act(view, op, phrase=None, label=None, **args):
        if label:
            args['id']=pick(view,label)
        if phrase:
            args.update(waitFor=phrase, waitMs=3000)
        result = do(op,tab=view['tab'],expectedOrigin=origin,snapshot=view['snapshot'],**args)
        assert not phrase or result['matched'], str(result)[:700]
        return result

    start=time.perf_counter()
    first=do('open',url=origin+'/catalog',browser=browser)['tab']
    page=read(first,'请输入商品关键词')
    print(browser,'DOM cold open + first read ms',round(1000*(time.perf_counter()-start)),flush=True)
    timings=[]
    for i in range(6 if sample else 1):
        start=time.perf_counter()
        result=act(page,'search','USB 充电',query='骑行灯')
        filtered=act(result,'click','极光 600 详情','USB 充电')
        assert any('已选 USB 充电' in r['text'] for r in filtered['items'])
        detail=act(filtered,'click','NL-6073','极光 600 详情')
        assert any(r['text']=='编号 NL-6073 · USB-C · 续航 8 小时' for r in detail['items'])
        timings.append(round(1000*(time.perf_counter()-start),1))
        page=act(detail,'click','请输入商品关键词','重置样本')
    if sample:
        print('PASS DOM catalog 3 calls from ready snapshot, warmup',timings[0], 'samples',timings[1:],
              'median ms',statistics.median(timings[1:]),flush=True)
    reject('STALE_SNAPSHOT',op='click',tab=first,expectedOrigin=origin,
           snapshot=detail['snapshot'],id=pick(detail,'重置样本'))
    reject('ORIGIN_MISMATCH',op='read',tab=first,expectedOrigin='https://wrong.invalid')
    second=do('open',url=origin+'/controls?hidden=never-disclose')['tab']
    tabs=do('tabs')['tabs']
    assert {first,second} <= {r['tab'] for r in tabs} and 'never-disclose' not in str(tabs)
    do('switch',tab=first)
    read(first,'请输入商品关键词')
    do('switch',tab=second)
    page=read(second,'DOM controls')
    assert 'never-disclose' not in str(page),page
    assert sum(row['kind']=='row' and row['text']=='Pack 12' for row in page['items'])==2,page
    assert any(row['kind']=='image' and row['text']=='Image sample' for row in page['items'])
    page=act(page,'fill','typed 中文','Draft',text='中文')
    page=act(page,'select','filter Small','Filter',text='Small')
    page=act(page,'search','typing 星',query='星',submit='live')
    page=act(page,'search','submitted 1 星空',query='星空',submit='enter',expectedPrevious='星')
    page=act(page,'click',label='Once',waitFor='never matches',waitMs=100)
    assert not page['matched'] and 'single 2' in str(page),page
    page=act(page,'click',label='Delay')
    time.sleep(.28)
    reject('TARGET_CHANGED',op='click',tab=second,expectedOrigin=origin,
           snapshot=page['snapshot'],id=pick(page,'Live control'))
    page=read(second,'single 2')
    page=act(page,'click','next marker','Next')
    assert act(page,'back')['navigated']
    page=read(second,'DOM controls')
    assert act(page,'forward')['navigated']
    page=read(second,'DOM controls')
    page=act(page,'scroll','End marker',pixels=2400)
    assert page['scrollY']>0
    assert do('close')['closed']
    reject('NO_SESSION',op='tabs')
    print('PASS',browser,'DOM fields, select, search, stale handles, tabs, privacy, history, scroll and close',flush=True)

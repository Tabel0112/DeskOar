"""Identical loopback catalog on both platforms. Timings exclude the model and browser startup."""
import statistics
import time

from dom_flow import pick

STEPS = [
    dict(op='search', query='骑行灯', waitFor='USB 充电', waitMs=3000),
    dict(op='click', label='USB 充电', waitFor='极光 600 详情', waitMs=3000),
    dict(op='click', label='极光 600 详情', waitFor='NL-6073', waitMs=3000),
]


def benchmark(c, origin, legacy=False):
    def call(op, **fields):
        return c.call('desk_dom', op=op, **fields)

    def act(view, op, **fields):
        if 'label' in fields:
            fields['id'] = pick(view, fields.pop('label'))
        return call(op, tab=tab, expectedOrigin=origin, snapshot=view['snapshot'], **fields)

    start = time.perf_counter()
    tab = call('open', url=origin+'/catalog', browser='chrome')['tab']
    ready = dict(tab=tab, expectedOrigin=origin, waitFor='请输入商品关键词', waitMs=3000)
    assert call('read', **ready)['matched']
    print('COLD Chrome ms', round((time.perf_counter()-start)*1000), flush=True)
    for mode in (['baseline-single'] if legacy else ['current-single','current-batch']):
        samples, server = [], []
        batch = mode.endswith('batch')
        for i in range(11):
            start = time.perf_counter()
            page = call('read', **ready)
            assert page['matched']
            if batch:
                page = act(page,'batch',steps=STEPS)
                assert page['completed']==3 and not page['partial'],str(page)[:650]
                server.append(page['serverMs'])
            else:
                for j,step in enumerate(STEPS):
                    page = act(page,**step)
                    assert page['matched'],str(page)[:600]
                    if j==1:
                        assert any('已选 USB 充电' in r['text'] for r in page['items'])
            assert any(r['text']=='编号 NL-6073 · USB-C · 续航 8 小时' for r in page['items'])
            samples.append(round((time.perf_counter()-start)*1000,1))
            page=act(page,'click',label='重置样本',waitFor='请输入商品关键词',waitMs=3000)
            assert page['matched']
        print('PASS workflow',mode,'10/10',2 if batch else 4,'calls, samples',samples[1:],
              'median ms',statistics.median(samples[1:]),'batch server ms',server[1:],flush=True)
    assert call('close')['closed']

DIRECTORY = """<!doctype html><meta charset=utf-8><meta name=google content=notranslate>
<title>Directory</title>
<style>body {font:16px system-ui}td,button,a{padding:5px}</style>
<h1>Directory</h1>
<table><thead><tr><th>Name</th><th>Price</th><th hidden>Private</th><th>City</th></tr></thead>
<tbody><tr><td><a href="/item/a?test=hidden-marker">Atlas</a></td><td>12</td><td hidden>hidden-marker</td><td>York</td></tr>
<tr><td><a target="_blank" href="/item/b">Beacon</a></td><td>14</td><td hidden>hidden-marker</td><td>Leeds</td></tr></tbody></table>
<button onclick="document.querySelector('tbody').firstElementChild.remove();
document.querySelector('tbody').insertAdjacentHTML('beforeend','<tr><td>Cedar</td><td>19</td><td hidden></td><td>Bath</td></tr>')">Next page</button>
<button onclick="document.getElementById('result').textContent='clicked '+(++n)">Count</button>
<output id="result">Idle</output>
<button>Duplicate</button><button>Duplicate</button>
<aside data-private>hidden-marker</aside>
<script>let n=0</script>"""

PAGES = {
    '/table':'<table><tr><th>Name</th><th>Price</th></tr>'+
             ''.join(f'<tr style="height:55px"><td>Entry {i}</td><td>{i+5}</td></tr>' for i in range(30))+
             '</table>',
    '/numbered':"""<ul><li>Entry 1</li></ul><span aria-current="page" aria-label="1">1</span>
        <button onclick="document.querySelector('li').textContent='Entry '+(++n);
        const counter=document.querySelector('span');counter.setAttribute('aria-label',n);counter.textContent=n">Next</button>
        <script>let n=1</script>""",
    '/replace':"""<ul><li>Atlas</li></ul><button onclick="document.querySelector('li').textContent='Loading '+(++n);
        setTimeout(()=>document.querySelector('li').textContent='Cedar',700)">Next</button>
        <script>let n=0</script>""",
    '/pending':"""<ul><li>Atlas</li></ul><button onclick="document.querySelector('ul').insertAdjacentHTML(
        'beforeend','<li>Loading '+(++n)+'</li>')">Next</button><script>let n=0</script>""",
    '/directory':DIRECTORY,
    '/item/a': '<h1>Atlas</h1><p>City: York</p><p>Code: A1</p>',
    '/item/b': '<h1>Beacon</h1><p>City: Leeds</p><p>Code: B2</p>',
    '/persist':"""<p id="marker"></p><script>
document.getElementById('marker').textContent=localStorage.getItem('workflow') || 'Empty demo';
localStorage.setItem('workflow','Returning demo')</script>""",
}


def advanced(c,origin,reject, browser='chrome', persistent=False):
    def dom(op,**args):
        return c.call('desk_dom',op=op,**args)

    def read(tab, marker):
        result=dom('read',tab=tab,expectedOrigin=origin,waitFor=marker,waitMs=2600)
        assert result['matched'],str(result)[:550]
        return result

    def action(page,op,**args):
        return dom(op,tab=page['tab'],expectedOrigin=origin,snapshot=page['snapshot'],**args)

    def directory():
        return c.call('desk_route',task='rows',url=origin+'/directory',browser=browser,
                      waitFor='Beacon',waitMs=2500)

    view=directory()
    assert view['backend']=='dom' and view['localCalls']==2 and view['matched'],str(view)[:550]
    assert 'hidden-marker' not in str(view)
    rows=view['records']
    assert [row['fields'] for row in rows]==[dict(Name='Atlas',Price='12',City='York'),
                                             dict(Name='Beacon',Price='14',City='Leeds')],rows
    ids=[row['linkIds'][0] for row in rows]
    tab=view['tab']
    result=action(view,'gather',ids=ids,columns=['Code','City'],waitFor='Code')
    assert result['completed']==2 and not result['partial'],str(result)[:650]
    assert [p['records'][0]['fields']['Code'] for p in result['pages']]==['A1','B2'],result
    assert 'hidden-marker' not in str(result) and 'linkIds' not in str(result)
    assert len(dom('tabs')['tabs'])==1
    view=read(tab,'Atlas')
    reject('INVALID_ARGUMENT',op='batch',tab=tab,expectedOrigin=origin,snapshot=view['snapshot'],
           steps=[dict(op='click',label='Count'),dict(op='fill',label='missing')])
    view=read(tab,'Idle')
    reject('ACTION_UNAVAILABLE',op='batch',tab=tab,expectedOrigin=origin,snapshot=view['snapshot'],
           steps=[dict(op='click',label='Duplicate')])
    view=read(tab,'Idle')
    batch=action(view,'batch',steps=[dict(op='click',label='Count',waitFor='clicked 1'),
                                     dict(op='click',label='Duplicate'),dict(op='click',label='Count')])
    assert batch['partial'] and batch['completed']==1 and batch['stopReason']=='ACTION_UNAVAILABLE',batch
    view=read(tab,'clicked 1')
    assert 'clicked 2' not in str(view)
    pages=action(view,'collect',nextLabel='Next page',columns=['Name','City'],maxPages=2,waitFor='Cedar')
    assert pages['pages']==2 and [row['fields']['Name'] for row in pages['records']]==['Atlas','Beacon','Cedar'],pages
    assert 'linkIds' not in str(pages) and 'hidden-marker' not in str(pages)
    print('PASS',browser,'extraction, 2 detail pages, duplicate row removal, ambiguous step and no replay',flush=True)

    table=c.call('desk_route',task='rows',url=origin+'/table',browser=browser)
    data=action(table,'collect',columns=['Name','Price'],maxPages=10)
    assert [r['fields'] for r in data['records']]==[
        {'Name':f'Entry {i}','Price':str(i+5)} for i in range(30)],str(data)[-600:]
    for path in ['/pending','/replace']:
        pending=c.call('desk_route',task='rows',url=origin+path,browser=browser)
        stalled=action(pending,'collect',nextLabel='Next',maxPages=4)
        assert stalled['stopReason']=='NO_PROGRESS' and stalled['partial'],stalled
        assert 'Loading 2' not in str(read(pending['tab'],'Loading 1'))
    numbered=c.call('desk_route',task='rows',url=origin+'/numbered',browser=browser)
    result=action(numbered,'collect',nextLabel='Next',maxPages=3)
    assert not result['partial'] and [r['text'] for r in result['records']]==[
        'Entry 1','Entry 2','Entry 3'],result
    print('PASS',browser,'offscreen headers, 30 rows and no repeated click during loading',flush=True)

    page=directory()
    for label,marker,newtab in [('Beacon','B2',True),('Atlas','A1',False)]:
        if not newtab:
            dom('switch',tab=page['tab'])
            page=read(page['tab'],'Atlas')
        target=action(page,'click',id=pick(page,label),follow=True,waitFor=marker,waitMs=2600)
        assert target.get('followed') and target['newTab']==newtab and target['matched'],str(target)[:640]
        assert (target['tab']!=page['tab'])==newtab
    print('PASS',browser,'automatic navigation same and new tab',flush=True)
    routed=c.call('desk_route',task='search',url=origin+'/catalog',browser=browser,query='骑行灯',
                  waitFor='USB 充电',waitMs=2600)
    assert routed['matched'] and routed['backend']=='dom' and routed['localCalls']==3
    assert 'scans' in routed and 'serverMs' in routed
    assert dom('close')['closed']
    if persistent:
        for mode,marker in [('persistent','Empty demo'),('persistent','Returning demo'),('temporary','Empty demo')]:
            opened=dom('open',url=origin+'/persist',browser=browser,profile=mode)
            assert opened['profile']==mode
            read(opened['tab'],marker)
            if mode=='persistent':
                before={t['tab'] for t in dom('tabs')['tabs']}
                reject('PROFILE_MISMATCH',op='open',url=origin+'/persist',browser=browser)
                assert {t['tab'] for t in dom('tabs')['tabs']}==before
            assert dom('close')['closed']
        print('PASS',browser,'dedicated persistent profile restart and temporary isolation',flush=True)

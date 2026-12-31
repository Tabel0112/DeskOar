"""Integration with an ephemeral Codex host, without touching its configuration.
    python tests/codex.py path/to/DeskOar.exe --mcp
On a non-Windows machine one may prefix the binary path with Mono for transport tests.
"""
import json, os, queue, subprocess, sys, tempfile, threading
from pathlib import Path

root=Path(__file__).resolve().parents[1]
fixture=sys.argv[-1]=="--fixture"
if fixture: sys.argv.pop()
expect_enabled=sys.argv[-1]=='--expect-enabled'
if expect_enabled: sys.argv.pop()
name='deskoar'
cmd=['codex','app-server','--stdio']
server={'command':str(Path(sys.argv[1]).resolve()),'args':sys.argv[2:]}
extra={k:os.environ[k] for k in ['MONO_CFG_DIR','MONO_PATH'] if k in os.environ}
if extra: server['env']=extra
for k,v in server.items():
    value=json.dumps(v,ensure_ascii=False)
    if k=='env':value='{ '+', '.join(a+'='+json.dumps(b) for a,b in v.items())+' }'
    cmd+=['-c',f'mcp_servers.{name}.{k}={value}']
with tempfile.TemporaryDirectory(prefix="deskoar-codex-") as profile:
    p=subprocess.Popen(cmd,stdin=subprocess.PIPE,stdout=subprocess.PIPE,env=dict(os.environ,CODEX_HOME=profile))
    q=queue.Queue()
    def read():
        for line in p.stdout:q.put(line)
        q.put(None)
    threading.Thread(target=read,daemon=True).start()
    def rpc(method,params,notify=False):
        packet={'method':method,'params':params}
        if not notify:packet['id']=1
        p.stdin.write(json.dumps(packet).encode()+b'\n')
        p.stdin.flush()
        if not notify:
            while True:
                msg=json.loads(q.get(timeout=45))
                if 'method' in msg:
                    if 'id' in msg:raise RuntimeError("unexpected client prompt")
                    continue
                assert 'result' in msg, msg.get('error',{}).get('message','unknown')
                return msg['result']
    try:
        rpc('initialize',{'clientInfo':{'name':'deskoar_test','version':'0.11.0'},'capabilities':{'experimentalApi':True}})
        rpc('initialized',{},True)
        tid=rpc('thread/start',{'ephemeral':True,'cwd':str(root)})['thread']['id']
        servers=rpc('mcpServerStatus/list',{'threadId':tid,'serverName':name})['data']
        service=next(s for s in servers if s['name']==name)
        print(service.get('runtimeStatus'),service.get('serverInfo'),len(service['tools']),flush=True)
        assert service['serverInfo']['name']=='deskoar-windows'
        assert service['serverInfo']['version']=='0.11.0'
        assert len(service['tools'])==20
        assert {'desk_search','desk_batch','desk_dom'} <= service['tools'].keys()
        def call(tool,**args):
            reply=rpc('mcpServer/tool/call',{'server':name,'threadId':tid,'tool':tool,'arguments':args})
            assert not reply.get('isError'),tool
            return json.loads(reply['content'][0]['text'])
        status=call('status')
        print('status',status,flush=True)
        assert status['version']=='0.11.0' and status['profile']=='core'
        if expect_enabled: assert status['localAccess']=='enabled' and not status['paused']
        if fixture:
            app=next(row for row in call("desk_apps")["apps"] if row["active"])
            assert app["title"]=="模拟网页"
            pending=call("desk_search",window=app["window"],query="星空")
            assert pending["resultState"]=="not_submitted" and pending["code"]=="ORIGIN_REQUIRED"
            result=call("desk_search",window=app["window"],expectedOrigin="https://example.invalid",query="星空")
            assert result["accepted"] and result["resultState"]=="matches_visible" and not result["resultsVerified"]
            assert result["items"]==["星空 观测指南"]
            rows=call("desk_inspect",window=app["window"],mode="rows",waitFor="观测指南",waitMs=0)
            assert rows["matched"] and "snapshot" not in rows
            snapshot=call("desk_inspect",window=app["window"],mode="full")["snapshot"]
            batch=call("desk_batch",window=app["window"],snapshot=snapshot,steps=[dict(action="focus",label="搜索框")])
            assert batch["accepted"] and batch["completed"]==1
            stats=call("status")
            assert stats["writes"]==stats["invokes"]==1 and stats["fallbacks"]==0
            print("PASS isolated Codex desk_apps -> desk_search, one write, one click, observed matching label")
        assert call('desk_stop')['paused'] and call('status')['paused']
        assert call('desk_resume')['paused']==status.get('localPaused',False)
        assert call('desk_release')['released']
        print('PASS Codex MCP discovery, status, stop, resume, release')
    finally:
        p.stdin.close()
        try:p.wait(timeout=6)
        except subprocess.TimeoutExpired:
            p.terminate()
            p.wait(timeout=6)

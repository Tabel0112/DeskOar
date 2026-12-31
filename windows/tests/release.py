"""Isolated Mono release matrix. Run after build.py release-test.
python3 -B tests/release.py /path/to/mono /path/to/new.exe [legacy_folder] [--codex]
Only supply a legacy folder containing trusted local releases. These binaries
will run in addition to the fresh installation test.
"""
import argparse,contextlib,json,os,pwd,shutil,subprocess,sys,tempfile,time,tomllib
from pathlib import Path
from protocol import server
assert __debug__ and os.name=='posix'
root=Path(__file__).resolve().parents[1]
parser=argparse.ArgumentParser(description=__doc__)
parser.add_argument('mono',type=Path)
parser.add_argument('exe',type=Path)
parser.add_argument('legacy_folder',type=Path,nargs='?',help='Optional folder with all 17 trusted legacy installers')
parser.add_argument('--codex',action='store_true',help='Check the new installation with an ephemeral Codex host')
args=parser.parse_args()
mono,exe=args.mono.resolve(),args.exe.resolve()
packages=args.legacy_folder
version='0.11.0'
legacy=['0.10.0','0.9.0','0.8.0','0.7.1','0.7.0','0.6.0','0.3.1','0.3.0','0.2.0','0.1.7','0.1.6','0.1.5','0.1.4','0.1.3','0.1.2','0.1.1','0.1.0']
os.environ['PATH']=str(mono.parent)+os.pathsep+os.environ['PATH']
def check(old,base):
    data=base/'本机'
    alternate=base/'重定向'
    home=data/'Programs/MacDesk'
    current=home/f'DeskOar-{version}.exe'
    permit=home/f'desktop-{version}.permit'
    config=base/'config/config.toml'
    os.environ.update(HOME=str(base),XDG_DATA_HOME=str(data),CODEX_HOME=str(config.parent))
    def panel(mode):
        os.environ['XDG_DATA_HOME']=str(data)
        subprocess.run([mono,root/'build/ReleaseProbe.exe',exe,base,mode],check=True,timeout=30)
    with contextlib.ExitStack() as stack:
        def start(file,profile=data):
            os.environ['XDG_DATA_HOME']=str(profile)
            c=stack.enter_context(server([str(mono),str(file),'--mcp']))
            c.rpc('initialize',dict(protocolVersion='2025-11-25',capabilities={},clientInfo=dict(name='release',version='1')))
            c.send('notifications/initialized',{})
            return c
        def enabled(c):
            s=c.call('status')
            assert s['version']==version and s['localAccess']=='enabled' and not s['localPaused'] and not s['connectionPaused'] and not s['paused'],s
            return s
        def blocked(c):
            s=c.call('status')
            assert s['paused'] and s['localPaused'],s
            assert c.call('desk_resume')['paused']
            c.call('desk_apps','PAUSED')
            c.call('desk_open_url','PAUSED',url='https://example.invalid/')
            if s['version'] in ('0.2.0','0.3.0','0.3.1','0.6.0','0.7.0','0.7.1','0.8.0','0.9.0','0.10.0',version):
                c.call('desk_search','PAUSED',query='notes',window='w')
                c.call('desk_search','PAUSED',query='笔记',snapshot='old',field='field',button='button')
            if s['version'] in ('0.8.0','0.9.0','0.10.0',version):
                c.call('desk_batch','PAUSED',window='w',steps=[dict(action='press',label='ok')])
            if s['version'] in ('0.9.0','0.10.0',version):
                c.call('desk_dom','PAUSED',op='tabs')
            return s
        if old:
            home.mkdir(parents=True)
            config.parent.mkdir()
            product='DeskOar' if old in ('0.7.1','0.8.0','0.9.0','0.10.0') else 'MacDesk'
            prior=home/(product+'-'+old+'.exe' if old>='0.1.3' else 'MacDesk.exe')
            previous=home/('desktop-'+old+'.permit' if old>='0.1.3' else 'desktop.permit')
            shutil.copyfile(packages/(product+'-Windows-'+old+'-Setup.exe'),prior)
            tag={'0.1.5':'v5','0.1.6':'v6','0.1.7':'v7','0.2.0':'v20','0.3.0':'v30','0.3.1':'v31','0.6.0':'v60','0.7.0':'v70','0.7.1':'v71','0.8.0':'v80','0.9.0':'v90','0.10.0':'v100'}.get(old)
            prefix=tag+'|'+pwd.getpwuid(os.getuid()).pw_name+'|'+str(previous)+'|' if tag else ''
            old_permit=prefix+str(621355968000000000+int((time.time()+1800)*10000000))
            previous.write_text(old_permit)
            content=(f'# keep\n# >>> {product} Windows (managed)\n[mcp_servers.{product.lower()}]\n'
                     f'command = {json.dumps(str(prior),ensure_ascii=False)}\nargs = ["--mcp"]\n'
                     f'startup_timeout_sec = 60\n# <<< {product} Windows (managed)\n[other]\nkey="keep"\n')
            if old=="0.1.7":
                content=content.split("[other]")[0].rstrip()
            config.write_text(content)
            c=start(prior)
            assert c.call('status')['version']==old and not c.call('status')['paused']
            if old=='0.1.4':
                assert blocked(start(prior,alternate))['version']==old
                print('REPRODUCED 0.1.4 redirected profile reports paused despite local authorization')
            # Keep the live server and an additional connection open through
            # the panel decision, upgrade and installed child verification.
            retained=start(prior)
            assert not retained.call('status')['paused']
            panel('upgrade')
            expected=content.replace(str(prior),str(current)).replace('MacDesk Windows (managed)','DeskOar Windows (managed)').replace('[mcp_servers.macdesk]','[mcp_servers.deskoar]')
            assert not previous.exists() and config.read_text()==expected
            blocked(c)
            blocked(retained)
        else:
            panel('install')
        skill=base/'.agents/skills/deskoar-dot/SKILL.md'
        assert skill.read_bytes()==(root.parent/'dot/deskoar-dot/SKILL.md').read_bytes().replace(b'__DESKOAR_BIN__',str(current).encode())
        servers=tomllib.loads(config.read_text())['mcp_servers']
        assert set(servers)=={'deskoar'}
        m=servers['deskoar']
        assert Path(m['command'])==current and m['args']==['--mcp']
        first=start(current)
        second=start(current,alternate)
        tools=first.rpc('tools/list')['tools']
        expected={'desk_'+k for k in 'apps batch open_app open_url search windows focus inspect dom route action screenshot click_at scroll type key release stop resume'.split()}
        assert len(tools)==20 and {tool['name'] for tool in tools}==expected | {'status'}
        for s in (first,second): enabled(s)
        assert first.call('desk_stop')['paused']
        first.call('desk_search','PAUSED',query='notes',window='w')
        st=first.call('status')
        assert not st['localPaused'] and st['connectionPaused']
        enabled(second)
        assert not first.call('desk_resume')['paused']
        enabled(first)
        if not old:
            other=alternate/'Programs/MacDesk'
            other.mkdir(parents=True,exist_ok=True)
            shutil.copyfile(permit,other/permit.name)
            shutil.copyfile(current,other/current.name)
            assert blocked(start(other/current.name,alternate))['localAccess']=='invalid'
            assert blocked(start(exe))['localAccess']=='unregistered_copy'
            text=permit.read_text()
            permit.write_text(text.replace('|'+str(permit)+'|','|'+str(other/permit.name)+'|'))
            assert blocked(second)['localAccess']=='invalid'
            permit.write_text(text)
            enabled(second)
            print('PASS wrong location, copied permit, and unregistered setup blocked')
        if not old and args.codex:
            os.environ['XDG_DATA_HOME']=str(alternate)
            os.environ['CODEX_HOME']=str(base/'ephemeral-codex')
            Path(os.environ['CODEX_HOME']).mkdir()
            subprocess.run([sys.executable,'-B',root/'tests/codex.py',mono,current,'--mcp','--expect-enabled'],check=True,timeout=75)
            os.environ['CODEX_HOME']=str(config.parent)
        if old:
            # A user can reopen the old panel after upgrading. Pause must
            # revoke both live versions even with only the new one registered.
            previous.write_text(old_permit)
            for s in (c,retained): assert not s.call('status')['paused']
        panel('pause')
        for s in (first,second): assert blocked(s)['localAccess']=='missing'
        if old:
            assert not previous.exists()
            for s in (c,retained): blocked(s)
        panel('timed')
        for s in (first,second): assert enabled(s)['allowedUntilUtc']
        if old:
            blocked(c)
            blocked(retained)
        panel('pause')
        for s in (first,second): blocked(s)
        print('PASS',old or 'fresh',f'-> {version}, 20 tools, child probe, same + redirected profiles, scoped stop/resume, global pause, timed re-enable')
for old in [None]+(legacy if packages else []):
    with tempfile.TemporaryDirectory(prefix='deskoar90-test-',dir=root/'build') as td:
        check(old,Path(td)/"测试 Demo's")

"""Build with Microsoft Roslyn + .NET Framework 4.8 reference assemblies. No NuGet packages at runtime."""
import os,sys,subprocess
from pathlib import Path
root=Path(__file__).resolve().parent
os.chdir(root)
from toolchain import compiler
refs,args=compiler()
out=root/'build'
out.mkdir(exist_ok=True)
mode=sys.argv[1] if len(sys.argv)>1 else 'setup'
common=['mscorlib','System','System.Core','System.Web.Extensions','System.Web','System.Xml','System.Runtime.Serialization','System.Drawing','System.Windows.Forms','WindowsBase','UIAutomationClient','UIAutomationTypes']
args+=['-noconfig','-nostdlib+','-langversion:7.3','-nologo','-warn:4','-deterministic+','-optimize+','-platform:anycpu','-codepage:65001','-utf8output','-pathmap:'+str(root)+'=DeskOar']
args+=['-r:'+str(refs/(r+'.dll')) for r in common]
if mode in ('setup','install-test'):
    args+=['-resource:../dot/deskoar-dot/SKILL.md,DeskOar.SKILL.md']
if mode=='fake':
    args+=['-out:build/Fake.exe','src/Protocol.cs','tests/FakeDesktop.cs']
elif mode=='config':
    args+=['-out:build/ConfigTests.exe','src/Registration.cs','tests/ConfigTests.cs']
elif mode=='install-test':
    args+=['-out:build/InstallTests.exe','src/Registration.cs','src/Installation.cs','src/CliShutdown.cs','src/DotSkill.cs','src/LocalGate.cs','src/Protocol.cs','tests/InstallTests.cs']
elif mode=='focus-test':
    args+=['-out:build/FocusTests.exe','src/Protocol.cs','src/Foreground.cs','tests/FocusTests.cs']
elif mode=='update-test':
    args+=['-out:build/UpdateTests.exe','src/ReleaseUpdate.cs','tests/UpdateTests.cs','tests/ReleaseFixture.cs']
elif mode=='panel-test':
    args+=['-out:build/HostedPanel.exe','tests/HostedPanel.cs','src/Registration.cs','src/ReleaseUpdate.cs','tests/ReleaseFixture.cs']
elif mode=='release-test':
    args+=['-out:build/ReleaseProbe.exe','tests/ReleaseProbe.cs']
elif mode=='search-test':
    args+=['-out:build/SearchTests.exe','src/Protocol.cs','src/SearchPolicy.cs','tests/SearchTests.cs']
elif mode=='setup':
    args+=['-resource:../dom/page.js,DeskOar.dom.js']
    args+=['-target:winexe','-out:build/DeskOar-Setup.exe','-win32manifest:app.manifest','-win32icon:DeskOar.ico']
    args+=sorted(str(f) for f in Path('src').glob('*.cs'))
else:
    sys.exit('Expected setup, config, focus-test, install-test, update-test, panel-test, search-test, release-test or fake')
subprocess.run(args,check=True)

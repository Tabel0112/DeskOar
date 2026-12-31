"""Build the Dot companion and offline checks using the existing Windows toolchain."""
import hashlib
import os
from pathlib import Path
import subprocess
import sys

root = Path(__file__).resolve().parent
os.chdir(root)
sys.path.insert(0, str(root.parent / 'windows'))
from toolchain import compiler

panel = Path('bin/DeskOar-Windows-0.10.0-Setup.exe')
digest = 'f81395d4cdc2436f1d2c0a24880d74345798dbb4fd222f82d8c399a372423647'
if not panel.is_file() or hashlib.sha256(panel.read_bytes()).hexdigest() != digest:
    raise SystemExit('Place the official DeskOar 0.10.0 Windows release in dot/bin first.')
refs, args = compiler()
args += ['-noconfig','-nostdlib+','-langversion:7.3','-nologo','-warn:4','-warnaserror+',
         '-deterministic+','-optimize+','-platform:anycpu','-codepage:65001','-utf8output',
         '-pathmap:'+str(root)+'=DeskOarDot']
args += ['-r:'+str(refs/(name+'.dll')) for name in
         ['mscorlib','System','System.Core','System.Drawing','System.Windows.Forms']]

exe = Path('bin/DeskOar-Dot-Setup.exe')
subprocess.run(args+['-target:winexe','-out:'+str(exe),'-win32manifest:app.manifest',
    '-win32icon:../windows/DeskOar.ico','-resource:'+str(panel)+',panel.exe',
    '-resource:deskoar-dot/SKILL.md,SKILL.md','-resource:deskoar-dot/agents/openai.yaml,openai.yaml',
    '-resource:prompt.txt,prompt.txt','Setup.cs','Installation.cs'],check=True)
print('Companion SHA256',hashlib.sha256(exe.read_bytes()).hexdigest(),flush=True)
subprocess.run(args+['-target:exe','-out:bin/DotTests.exe','-r:'+str(exe),'Tests.cs'],check=True)
if '--hosted' in sys.argv:
    ui = ['WindowsBase','UIAutomationClient','UIAutomationTypes']
    subprocess.run(args+['-r:'+str(refs/(name+'.dll')) for name in ui]+
                   ['-target:exe','-out:bin/HostedDot.exe','HostedDot.cs'],check=True)

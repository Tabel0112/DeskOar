"""Install the local routing guide only. Does not change MCP or OS permissions."""
import argparse
import json
import os
from pathlib import Path
import subprocess
import tempfile

base = Path(__file__).resolve().parent
binary = base.parent/'macos/bin/deskoar'
directory = Path.home()/'.agents/skills/deskoar-dot'
file = directory/'SKILL.md'
ap = argparse.ArgumentParser(description=__doc__)
ap.add_argument('--remove', action='store_true', help='remove only an exact match')
args = ap.parse_args()
for p in (directory.parent.parent, directory.parent, directory, file):
    if p.is_symlink():
        raise SystemExit(f'Unexpected symbolic link: {p}')
if any(ord(ch)<32 for ch in str(binary)):
    raise SystemExit('Choose a folder without control characters.')
content = (base/'deskoar-dot/SKILL.md').read_text(encoding='utf-8').replace(
    '__DESKOAR_BIN__', str(binary)).encode('utf-8')
if file.exists() and (not file.is_file() or file.read_bytes()!=content):
    raise SystemExit('Different existing skill. No changes made.')
if args.remove:
    if file.exists():
        file.unlink()
        try:
            directory.rmdir()
        except OSError:
            pass
    print('DeskOar skill removed')
else:
    tools = json.loads(subprocess.check_output([binary,'--cli','list'],timeout=10))
    if not {'status','desk_dom','desk_batch','desk_route'} <= set(tools):
        raise SystemExit('Missing tools. Build this version first.')
    directory.mkdir(mode=0o700,parents=True,exist_ok=True)
    if not file.exists():
        with tempfile.NamedTemporaryFile(dir=directory) as tmp:
            tmp.write(content)
            tmp.flush()
            os.link(tmp.name, file)
    if file.read_bytes()!=content:
        raise SystemExit('Could not verify skill.')
    print('DeskOar skill ready. Start a new local task.')

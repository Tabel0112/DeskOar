"""Build and test with isolated configuration directories. No real desktop input."""
import os
from pathlib import Path
import subprocess
import sys
import tempfile

root = Path(__file__).resolve().parent
os.chdir(root)
python = [sys.executable, "-B"]
runtime = [] if os.name == "nt" else [os.environ.get("MONO", "mono")]


def run(*args):
    subprocess.run(args, check=True, timeout=120)


for mode in ("setup", "config", "install-test", "update-test", "focus-test", "fake", "search-test", "release-test"):
    run(*python, "build.py", mode)
with tempfile.TemporaryDirectory(dir=root / "build") as temp:
    run(*runtime, "build/ConfigTests.exe", temp)
for suite in ("InstallTests", "UpdateTests", "FocusTests", "SearchTests"):
    run(*runtime, f"build/{suite}.exe")
run(*python, "tests/protocol.py", "--fake", *runtime, "build/Fake.exe")
run(*python, "tests/forms.py", *runtime)

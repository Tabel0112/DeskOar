"""Locate Roslyn and the .NET Framework 4.8 targeting pack without downloading tools."""
import os
from pathlib import Path
import subprocess


def compiler():
    base = Path(os.environ.get("ProgramFiles(x86)", "C:/Program Files (x86)"))
    refs = Path(os.environ.get("NET48_REFS", base / "Reference Assemblies/Microsoft/Framework/.NETFramework/v4.8"))
    if not (refs / "mscorlib.dll").is_file():
        raise SystemExit("Install the .NET Framework 4.8 targeting pack or set NET48_REFS.")
    dotnet = os.environ.get("DOTNET", "dotnet")
    if os.environ.get("CSC"):
        csc = Path(os.environ["CSC"])
    else:
        sdk = subprocess.check_output([dotnet, "--version"], text=True).strip()
        installed = subprocess.check_output([dotnet, "--list-sdks"], text=True).splitlines()
        home = next((line[len(sdk)+2:-1] for line in installed if line.startswith(sdk + " [")), None)
        if not home:
            raise SystemExit("Cannot locate the selected .NET SDK. Set CSC to csc.dll.")
        csc = Path(home) / sdk / "Roslyn/bincore/csc.dll"
    if not csc.is_file():
        raise SystemExit("Set CSC to the Roslyn csc.dll or csc.exe.")
    return refs, [dotnet, str(csc)] if csc.suffix.lower() == ".dll" else [str(csc)]

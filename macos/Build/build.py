"""Embed reviewed local fixtures in the executable. No runtime file or URL parameters."""
import base64
import os
from pathlib import Path
import re
import subprocess
import tempfile

root = Path(__file__).resolve().parents[1]
pages = {}
for path in sorted((root / "Pages").glob("*.html")):
    if path.is_symlink() or not path.is_file() or not re.fullmatch(r"[a-z][a-z0-9-]{0,39}", path.stem):
        raise ValueError(f"Invalid fixture: {path.name}")
    raw = path.read_bytes()
    # The loader installs its CSP immediately after <head>. Only inert markup
    # may precede it, even when another local test fixture is added.
    prefix = r'\s*<!doctype html>\s*<html(?: lang="[A-Za-z0-9-]+")?>\s*<head>'
    if len(raw) > 256 * 1024 or not re.match(prefix, raw.decode("utf-8")):
        raise ValueError(f"Expected a small UTF-8 page with <head>: {path.name}")
    pages[path.stem] = base64.b64encode(raw).decode("ascii")
if not pages:
    raise RuntimeError("At least one local page is required")

swift = """import Foundation
private let pages: [String:String] = [
"""
for name, encoded in pages.items():
    swift += f'    "{name}": "{encoded}",\n'
swift += """]
let localPageNames = pages.keys.sorted()
func localPageHTML(_ page: String) throws -> String {
    guard let content = pages[page], let data = Data(base64Encoded: content),
          let html = String(data: data, encoding: .utf8) else {
        throw NativeError("Unknown local test page.")
    }
    return html
}
"""
source = (root.parent/'dom/page.js').read_bytes()
swift += 'let domScript = String(data:Data(base64Encoded:"' + base64.b64encode(source).decode() + '")!, encoding:.utf8)!\n'
destination = root / "bin"
destination.mkdir(exist_ok=True)
with tempfile.TemporaryDirectory(dir=destination) as tmp:
    generated = Path(tmp) / "LocalPages.swift"
    generated.write_text(swift, encoding="utf-8")
    cache = Path(tempfile.gettempdir()) / f"deskoar-modules-{os.getuid()}"
    binary = Path(tmp) / "deskoar"
    subprocess.run(["xcrun", "swiftc", "-swift-version", "5", "-O", "-module-cache-path", str(cache),
                    *sorted((root / "Sources").glob("*.swift")), generated, "-o", binary], check=True)
    binary.replace(destination / "deskoar")
print("Built DeskOar with", ", ".join(pages))

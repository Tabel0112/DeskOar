![DeskOar • Local desktop control over MCP for macOS and Windows](docs/banner.svg)

<p align="center">
  <a href="README.zh-CN.md">简体中文</a> ·
  <a href="https://github.com/Tabel0112/DeskOar/releases/latest">Download</a> ·
  <a href="docs/tools.md">Tool guide</a> ·
  <a href="SECURITY.md">Security</a> ·
  <a href="CONTRIBUTING.md">Build &amp; test</a> ·
  <a href="LICENSE">MIT</a>
</p>

# DeskOar

## 0.11.0 preview · Dot and Codex

On Windows the installer includes the local Dot skill, CLI and MCP server. On Mac build first, then run `python3 dot/install-mac.py` from the checkout root to install the optional skill. In ChatGPT, connect the intended computer to your Dot, keep the desktop app open and start a new task. Try “Use DeskOar on my connected computer to check its version. Do not read any windows.”

The skill guides the client to use the local CLI when MCP tools are missing. The client must be allowed to start local programs. Keep a single session for related steps. Sessions exit after about five idle minutes. [Examples and recovery](docs/tools.md#cli-and-dot). The Windows preview installer is in the successful Windows workflow artifact. The stable release link still points to the previous version.

DeskOar (formerly MacDesk) lets an AI client like Codex work with apps already open on Windows or macOS. It connects over the **Model Context Protocol (MCP)** using standard input and output. It reads the controls exposed by macOS Accessibility or Windows UI Automation. When an app only exposes a canvas, the client can request a window screenshot and try a window-relative click.

> **Try it with a blank document.** “Use DeskOar to find my blank editor window. Enter ‘Hello, desktop’ once and read it back. Leave it unsaved. Stop if there’s more than one possible window.”

| | Windows | macOS |
|---|---|---|
| Get started | [Setup and control panel](https://github.com/Tabel0112/DeskOar/releases/latest) | [Build from source](#macos) |
| Tools | 18 desktop tools + `desk_dom` + `desk_route` | 18 desktop tools + `desk_dom` + `desk_route` |
| Local access | English and Chinese panel, optional two-hour access | System Settings → Privacy & Security |
| Pause | **Pause now** in the panel | `desk_stop` for one connection, revoke Accessibility for a longer stop |

## From a question to a result

“Compare the names and prices in this catalog. Check the first two details and stop if the page asks for a login.”

- **Choose a target.** Give `desk_route` a URL, a managed tab or an existing window. It can read, collect visible rows or search. Ask for a window image to judge a layout.
- **Reuse a page.** Run up to five in-page actions in a batch. Follow a link into the same tab or a new one. Compare visible rows across scrolls and read up to eight same-origin details with one request. Check the stop reason and partial results.
- **Choose what to keep.** A temporary profile is the default. With explicit permission, request a dedicated persistent profile for repeat visits. It can retain cookies and history on disk. [Data and cleanup](SECURITY.md#browser-profiles) · [Examples](docs/tools.md#web-workflows)

## Two ways to browse

**Start a new web task.** “Use DeskOar’s temporary Edge window to open https://example.org. Read the heading, then close the temporary session.” DeskOar can read the document structure (DOM) in a separate Chrome or Edge profile. It can search, fill fields, select options, follow links, scroll and switch tabs. Install one supported browser. No extension, Node.js or debugging port is required. The first request launches a browser. Reuse that window across steps.

**Work in a window you already have open.** Ask for the desktop tools by name if your task needs an existing login, a native app or a screenshot. The temporary profile starts without your usual cookies. Closing it removes the session, including other temporary tabs and unsaved work. See [examples and limits](docs/tools.md#temporary-browser).

## What to ask

| Goal | Example prompt |
|---|---|
| Search and filter | “Search the selected catalog for bike lights. Filter by USB, open the 600 model and read back its item number. Submit only once.” |
| Read a page | “Summarize the visible article in Edge. Scroll only if you need the next paragraph.” |
| Compare designs | “Look at the two photos on this page. Crop each one and compare lighting, legibility and layout.” |
| Switch tabs | “Switch to the Chrome tab called Catalog. Confirm the page heading before doing anything else.” |
| Switch apps | “Open Notepad, then return to the same Chrome window. Leave both open.” |

For a table or a list of products, ask for `rows` to preserve repeated labels and group nearby text. A plain `read` removes duplicates. Tab checks skip the contents of web pages. For design feedback, use a client and model that can see image results. A crop can show small details without sending a whole window to the client. Scrolling and capture run only on request.

## Windows

1. On Windows 10 or 11 with .NET Framework 4.8, download **DeskOar-Windows-0.11.0-Setup.exe** from the Windows artifact in [Verify](https://github.com/Tabel0112/DeskOar/actions/workflows/verify.yml?query=branch%3Apreview%2Fdesk-0.11.0). This build is unsigned. Compare `Get-FileHash .\DeskOar-Windows-0.11.0-Setup.exe` with the published SHA-256 before running it.
2. Open the installer as your usual Windows user. For a short session, check **Limit access to 2 hours**, then choose **Install and enable**. The panel adds a managed entry to your Codex configuration. Run **Self-test** and keep the test window in focus.
3. Restart your client, start a new chat and ask it to check DeskOar’s `status`. Confirm version **0.11.0** and `paused: false`.

Windows can start Chrome, Edge, WeChat, Notepad, Calculator, Paint and Explorer from supported locations. Other apps can be selected once open. If the taskbar flashes, select the intended window with Alt+Tab. If several windows match, choose by title before continuing.

**Updates.** For 0.9.0 or earlier, close the old panel and run this installer once. From 0.10.0 onward choose **Update** in the installed panel to check GitHub and install the latest stable version. An update pauses control. Choose **Enable**, run **Self-test** and restart Codex. No background polling.

**Upgrading from MacDesk?** Close the old panel and launch the DeskOar installer. Choose **Upgrade and enable** if offered, then restart Codex. The installer migrates supported managed entries to `deskoar`. It keeps the original `Programs\MacDesk` folder so it can find older versions and revoke access. If you edited your registration manually, review it before upgrading.

Closing the panel leaves access unchanged. Choose **Pause now** when finished. For removal, quit the client and choose **Uninstall** in the panel.

## macOS

Use a recent Xcode toolchain with the macOS 14 SDK or newer, Python 3 and the Codex CLI. From the [source archive](https://github.com/Tabel0112/DeskOar/archive/refs/heads/preview/desk-0.11.0.zip), move the extracted folder to a location you intend to keep. In that folder run

```sh
cd macos
make
python3 -B Tests/smoke.py
```

If you previously installed MacDesk, run `codex mcp get macdesk` to confirm it points to your old build. Remove that entry with `codex mcp remove macdesk` before adding DeskOar. For a fresh installation, go straight to registration.

```sh
codex mcp add deskoar -- "$PWD/bin/deskoar"
```

In **System Settings → Privacy & Security**, grant Accessibility to the process macOS identifies. Screen Recording is needed for window screenshots on macOS 14+. Restart the client and check `status`. The server starts unpaused. Remove the registration with `codex mcp remove deskoar` and revoke permissions when finished.

## Working with the desktop

- **Inspect before acting.** Select the intended window, inspect its controls and use the returned IDs. Reinspect after an action or when focus changes.
- **Search without repeating a submission.** Both platforms can find a uniquely labeled search form, verify the typed value and submit once. Supply the expected origin on the web. For live results, request `submit: "live"`. [See examples](docs/tools.md).
- **Read the result in the same call.** Request `after` and `waitFor` to watch for a result or the next control. For known steps on one page, `desk_batch` stops at the first mismatch.
- **Check the result.** An input event can reach the system while the app ignores it. Ask the client to read the updated control or view the resulting page.

DeskOar runs locally. Your AI client may send window contents or screenshots to its provider. Keep secrets out of view. Some apps hide controls, block capture or reject input. Read the [access and privacy notes](SECURITY.md) before enabling control.

[MIT license](LICENSE) · [Release notes](docs/release.md) · [Verification runs](https://github.com/Tabel0112/DeskOar/actions/workflows/verify.yml)

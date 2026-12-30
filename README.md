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

DeskOar (formerly MacDesk) lets an AI client like Codex work with apps already open on Windows or macOS. It connects over the **Model Context Protocol (MCP)** using standard input and output. It reads the controls exposed by macOS Accessibility or Windows UI Automation. When an app only exposes a canvas, the client can request a window screenshot and try a window-relative click.

> **Try it with a blank document.** “Use DeskOar to find my blank editor window. Enter ‘Hello, desktop’ once and read it back. Leave it unsaved. Stop if there’s more than one possible window.”

| | Windows | macOS |
|---|---|---|
| Get started | [Setup and control panel](https://github.com/Tabel0112/DeskOar/releases/latest) | [Build from source](#macos) |
| Desktop tools | 18, including search and batch | 18, including search and batch |
| Local access | English and Chinese panel, optional two-hour access | System Settings → Privacy & Security |
| Pause | **Pause now** in the panel | `desk_stop` for one connection, revoke Accessibility for a longer stop |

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

1. On Windows 10 or 11 with .NET Framework 4.8, download **DeskOar-Windows-0.8.0-Setup.exe** from [Releases](https://github.com/Tabel0112/DeskOar/releases/tag/v0.8.0). This build is unsigned. Compare `Get-FileHash .\DeskOar-Windows-0.8.0-Setup.exe` with the published SHA-256 before running it.
2. Open the installer as your usual Windows user. For a short session, check **Limit access to 2 hours**, then choose **Install and enable**. The panel adds a managed entry to your Codex configuration. Run **Self-test** and keep the test window in focus.
3. Restart your client, start a new chat and ask it to check DeskOar’s `status`. Confirm version **0.8.0** and `paused: false`.

Windows can start Chrome, Edge, WeChat, Notepad, Calculator, Paint and Explorer from supported locations. Other apps can be selected once open. If the taskbar flashes, select the intended window with Alt+Tab. If several windows match, choose by title before continuing.

**Upgrading from MacDesk?** Close the old panel and launch the DeskOar installer. Choose **Upgrade and enable** if offered, then restart Codex. The installer migrates supported managed entries to `deskoar`. It keeps the original `Programs\MacDesk` folder so it can find older versions and revoke access. If you edited your registration manually, review it before upgrading.

Closing the panel leaves access unchanged. Choose **Pause now** when finished. For removal, quit the client and choose **Uninstall** in the panel.

## macOS

Use a recent Xcode toolchain with the macOS 14 SDK or newer, Python 3 and the Codex CLI. From the [source archive](https://github.com/Tabel0112/DeskOar/archive/refs/tags/v0.8.0.zip), move the extracted folder to a location you intend to keep. In that folder run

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

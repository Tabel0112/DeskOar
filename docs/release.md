## MacDesk 0.7.0

[简体中文安装说明](https://github.com/Tabel0112/MacDesk/blob/v0.7.0/README.zh-CN.md) · [English guide](https://github.com/Tabel0112/MacDesk/tree/v0.7.0#readme)

**Windows** — Download **MacDesk-Windows-0.7.0-Setup.exe** below. Check its SHA-256 against **SHA256SUMS.txt**. The executable is unsigned. Open the panel, choose **Install and enable**, run **Self-test**, then restart Codex.

**macOS** — Download **Source code (zip)** below. Run `make` in the `macos` directory. The [setup guide](https://github.com/Tabel0112/MacDesk/tree/v0.7.0#macos) covers registration and permissions.

[MIT license](https://github.com/Tabel0112/MacDesk/blob/v0.7.0/LICENSE) · [Tool examples](https://github.com/Tabel0112/MacDesk/blob/v0.7.0/docs/tools.md)

### Highlights

- Read visible text without fetching the full control list. Select exposed native tabs by label and verify the resulting page.
- Capture a region for visual detail. Both platforms report its location in the window and reject blank captures.
- Windows can identify a single background window in the app list and launch WeChat from standard install locations. Focus still depends on Windows.
- Windows can repeat a short read during a tab transition without repeating the action. A new inspection invalidates old controls.
- Windows keeps the client connection private when launching an application so the connection can close while the app stays open.
- These changes fit the existing 17 Windows and 16 macOS tools.

### 升级提示

新版支持按需读取文字、按标题选标签页和局部截图。Windows 增加了从常见安装目录启动微信的支持。能读取哪些控件取决于应用本身。

Windows 用户先关闭旧版控制面板，再打开新版安装包。升级后重启客户端，新建对话确认版本。用完请点「立即暂停」。关闭面板不会暂停授权。Mac 版提供源码，安装步骤见上方中文说明。

Keep sensitive windows closed. An AI client can send tool results to its provider. A dispatched action still needs verification.

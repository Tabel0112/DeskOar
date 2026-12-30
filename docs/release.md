## DeskOar 0.9.0

Use a temporary Chrome or Edge window for a new web task, or keep working in your existing desktop windows. Windows and macOS each expose 19 tools.

- `desk_dom` reads visible text, headings, table rows and controls. Search, fill, select, click, scroll, switch tabs and navigate history. No extension or Node.js setup.
- The browser starts on first use with a separate profile. Reuse it across steps. Keep existing logins in the desktop workflow. Closing the temporary session discards all its tabs.
- Windows reuses control metadata during desktop inspection and accounts for inspection cost when waiting for a result.
- A page change can invalidate a control. Recheck the tab after navigation or an uncertain result before deciding what to do next.

See the [tool guide](https://github.com/Tabel0112/DeskOar/blob/v0.9.0/docs/tools.md) for examples and recovery steps.

[简体中文安装说明](https://github.com/Tabel0112/DeskOar/blob/v0.9.0/README.zh-CN.md) · [English guide](https://github.com/Tabel0112/DeskOar/tree/v0.9.0#readme) · [MIT license](https://github.com/Tabel0112/DeskOar/blob/v0.9.0/LICENSE)

### Windows

Download **DeskOar-Windows-0.9.0-Setup.exe** and compare its SHA-256 with **SHA256SUMS.txt**. The installer is unsigned.

Close the old panel, open the new installer and choose **Upgrade and enable** or **Install and enable**. Run **Self-test**, restart Codex and check that `deskoar` reports **0.9.0**. The installer migrates supported MacDesk registrations and retains the original installation directory for compatibility. If you customized the old entry, review it before upgrading.

### macOS

Download **Source code (zip)** and follow the [macOS build instructions](https://github.com/Tabel0112/DeskOar/tree/v0.9.0#macos). The new executable is `bin/deskoar`. If you registered MacDesk manually, replace the old registration to avoid duplicate tools.

### 中文升级说明

两端新增 `desk_dom`，可在临时 Chrome 或 Edge 窗口搜索、筛选、翻页和读取结果。无需另装扩展。要使用日常浏览器的登录状态，请指定用桌面工具操作原窗口。Windows 还优化了控件读取和等待结果的速度。Windows 用户关闭旧面板后，打开新安装包，按提示升级、自检，再重启 Codex。用完请点「立即暂停」。旧版安装目录保留，方便识别旧版本和管理权限。

Mac 用户请先编译新版，再按中文说明将旧服务换为 `deskoar`。请勿同时启用两个版本。

## DeskOar 0.8.0

Search, filter and read the result with fewer trips back to the client. Both platforms now expose 18 core tools.

- Ask for a fresh view after an action. Wait for visible text without repeating a click.
- Search a uniquely labeled form with its button, an explicit Enter or live results.
- Group visible text by row, preserving repeated prices. Run up to five checked actions on the same page.
- Mask detected password fields in screenshots. If protected bounds cannot be verified, capture fails. Keep sensitive content out of view.

See the [tool guide](https://github.com/Tabel0112/DeskOar/blob/v0.8.0/docs/tools.md) for examples and recovery steps.

[简体中文安装说明](https://github.com/Tabel0112/DeskOar/blob/v0.8.0/README.zh-CN.md) · [English guide](https://github.com/Tabel0112/DeskOar/tree/v0.8.0#readme) · [MIT license](https://github.com/Tabel0112/DeskOar/blob/v0.8.0/LICENSE)

### Windows

Download **DeskOar-Windows-0.8.0-Setup.exe** and compare its SHA-256 with **SHA256SUMS.txt**. The installer is unsigned.

Close the old panel, open the new installer and choose **Upgrade and enable** or **Install and enable**. Run **Self-test**, restart Codex and check that `deskoar` reports **0.8.0**. The installer migrates supported MacDesk registrations and retains the original installation directory for compatibility. If you customized the old entry, review it before upgrading.

### macOS

Download **Source code (zip)** and follow the [macOS build instructions](https://github.com/Tabel0112/DeskOar/tree/v0.8.0#macos). The new executable is `bin/deskoar`. If you registered MacDesk manually, replace the old registration to avoid duplicate tools.

### 中文升级说明

两端都支持一次搜索、等结果、按行读列表和同页批量操作。截图会遮挡能定位的密码框。Windows 用户关闭旧面板后，打开新安装包，按提示升级、自检，再重启 Codex。用完请点「立即暂停」。旧版安装目录保留，方便识别旧版本和管理权限。

Mac 用户请先编译新版，再按中文说明将旧服务换为 `deskoar`。请勿同时启用两个版本。

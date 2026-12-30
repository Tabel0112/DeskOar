## DeskOar 0.7.1

MacDesk is now **DeskOar**. The name covers both Windows and macOS. All `desk_*` tool names stay the same.

[简体中文安装说明](https://github.com/Tabel0112/DeskOar/blob/v0.7.1/README.zh-CN.md) · [English guide](https://github.com/Tabel0112/DeskOar/tree/v0.7.1#readme) · [MIT license](https://github.com/Tabel0112/DeskOar/blob/v0.7.1/LICENSE)

### Windows

Download **DeskOar-Windows-0.7.1-Setup.exe** and compare its SHA-256 with **SHA256SUMS.txt**. The installer is unsigned.

Close the old panel, open the new installer and choose **Upgrade and enable** or **Install and enable**. Run **Self-test**, restart Codex and check that `deskoar` reports **0.7.1**. The installer migrates supported MacDesk registrations and retains the original installation directory for compatibility. If you customized the old entry, review it before upgrading.

### macOS

Download **Source code (zip)** and follow the [macOS build instructions](https://github.com/Tabel0112/DeskOar/tree/v0.7.1#macos). The new executable is `bin/deskoar`. If you registered MacDesk manually, replace the old registration to avoid duplicate tools.

### 中文升级说明

MacDesk 更名为 **DeskOar**，原有工具名称保持不变。Windows 用户关闭旧面板后，打开新安装包，按提示升级、自检，再重启 Codex。用完请点「立即暂停」。旧版安装目录保留，方便识别旧版本和管理权限。

Mac 用户请先编译新版，再按中文说明将旧服务换为 `deskoar`。请勿同时启用两个版本。

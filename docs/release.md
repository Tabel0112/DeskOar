## DeskOar 0.10.0

[简体中文安装说明](https://github.com/Tabel0112/DeskOar/blob/v0.10.0/README.zh-CN.md) · [English guide](https://github.com/Tabel0112/DeskOar/blob/v0.10.0/README.md) · [Workflow examples](https://github.com/Tabel0112/DeskOar/blob/v0.10.0/docs/tools.md#web-workflows)

- Choose a URL, a managed tab or an existing desktop window with `desk_route`. Both platforms expose 20 core tools.
- Use `desk_dom` to batch up to five in-page steps, follow a link in the same or a new tab, extract visible records, collect across views and read up to eight selected same-origin details.
- Observe page changes while waiting. Check timings, completion counts and stop reasons. If a target changes, inspect again before sending input.
- Browser profiles are temporary by default. A dedicated persistent profile can retain logins on disk when explicitly requested. [Storage and cleanup](https://github.com/Tabel0112/DeskOar/blob/v0.10.0/SECURITY.md#browser-profiles)

### Windows

Download **DeskOar-Windows-0.10.0-Setup.exe**. The installer is unsigned. Check the file against **SHA256SUMS.txt**. Close the previous panel, choose **Upgrade and enable** or **Install and enable**, run **Self-test** and restart Codex. The installed panel can now check GitHub for stable updates. After an update, enable access explicitly.

### macOS

Build from the source archive using the [macOS instructions](https://github.com/Tabel0112/DeskOar/tree/v0.10.0#macos). Keep your installed source folder in place.

### 中文说明

新增按目标选择工具、批量操作、链接跟随、字段提取、滚动与翻页去重、同源详情页读取和耗时诊断。专用浏览器默认使用临时配置，按需保留登录状态。遇到登录、人机验证或不确定的操作结果时停下核对。

Windows 旧用户先关闭旧面板，下载本页的新版安装包，核对校验值后双击，选「升级并启用」，点「自检」，完全退出并重开 Codex。从本版起，后续版本可在面板点「一键更新」。更新后默认暂停，需要时再启用。Mac 版从源码构建。

![MacDesk 本机桌面控制工具](docs/banner.svg)

<p align="center">
  <a href="README.md">English</a> ·
  <a href="https://github.com/Tabel0112/MacDesk/releases/latest">下载最新版</a> ·
  <a href="docs/tools.md">工具示例</a> ·
  <a href="SECURITY.md">权限与隐私</a>
</p>

# MacDesk

MacDesk 让 Codex 等支持本机 MCP 的客户端操作已经打开的应用和网页。它用系统的辅助功能读取窗口和按钮，支持点击、输入中文、滚动、截图和按窗口坐标操作。无需给每个网站单独写脚本。

> 第一次可以新建一份空白文档，然后告诉 Codex「用 MacDesk 找到空白编辑窗口，输入一次『桌面测试』，读回来确认。不要保存。如果有多个可能的窗口，先停下来。」

## Windows 安装

适用于装有 .NET Framework 4.8 的 Windows 10 或 11。只需下载一个文件。

1. 在[发布页](https://github.com/Tabel0112/MacDesk/releases/tag/v0.6.0)下载 **MacDesk-Windows-0.6.0-Setup.exe**。程序未签名。可用 PowerShell 的 `Get-FileHash .\MacDesk-Windows-0.6.0-Setup.exe` 与同页的 SHA256SUMS.txt 核对。遇到安全拦截时请先确认来源，保留系统保护。
2. 双击打开。建议首次勾选 **仅开启 2 小时**，点 **安装并启用**。面板会把 MacDesk 加到当前用户的 Codex 配置里。
3. 点 **自检**，等测试窗口自动填完中文并完成搜索。期间不要切换窗口。
4. 完全退出并重新打开 Codex，新建对话，让它「用 MacDesk 检查状态」。确认版本为 **0.6.0**、`paused` 为 `false`。

**关掉面板后，权限仍会保持。** 用完点 **立即暂停**。可以用桌面快捷方式或重新打开安装包找回控制面板。切换语言只影响本次运行，少数底层错误会保留中文。

| 遇到的情况 | 处理办法 |
|---|---|
| 已经安装旧版 | 先关闭旧控制面板，再打开新版，选择「升级并启用」，重启客户端 |
| 提示无法把窗口切到前台 | 手动点一下目标窗口，重新读取窗口和控件，再核对目标 |
| 显示已暂停 | 先看控制面板。只有本机授权仍有效时，客户端才能恢复它自己暂停的连接 |
| 需要卸载 | 完全退出客户端，在控制面板点「卸载」。无法识别的文件和手工修改过的配置会保留 |

## macOS 安装

Mac 版从源码构建。准备好 Xcode 命令行工具、macOS 14 或更新的 SDK、Python 3 和 Codex CLI。下载[源码压缩包](https://github.com/Tabel0112/MacDesk/archive/refs/tags/v0.6.0.zip)，解压到准备长期保留的位置。在解压后的项目目录打开终端并运行

```sh
cd macos
make
python3 -B Tests/smoke.py
codex mcp add macdesk -- "$PWD/bin/macdesk"
```

在系统设置的「隐私与安全性」里为系统提示的进程授权「辅助功能」。需要窗口截图时，还需 macOS 14 或以上和屏幕录制权限。重启客户端检查 `status`。Mac 版启动后默认可用，`desk_stop` 仅暂停当前连接。停用时运行 `codex mcp remove macdesk`，并撤销系统权限。

## 使用边界

Windows 有 17 个默认工具，支持一次调用定位搜索框、填入文字、确认内容并提交一次。网页快速搜索需要核对网址来源。Mac 有 16 个默认工具，可以先预览窗口再选控件。两端都应在操作后重新读取结果。页面加载慢时不要反复提交。

服务运行在本机，客户端可能把窗口文字和截图发送给模型服务商。请避开密码、验证码、付款和私人内容。部分应用不会提供完整的控件信息，遇到人机验证请自行处理。详见[工具指南](docs/tools.md)和[安全说明](SECURITY.md)。

[MIT 开源许可](LICENSE) · [构建和测试](CONTRIBUTING.md)

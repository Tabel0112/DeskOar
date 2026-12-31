# DeskOar · Windows companion for Dot

This independent preview installs a local skill for tasks that a ChatGPT dot delegates to a connected Windows computer. The official DeskOar 0.10.0 panel handles MCP registration, upgrades and access. The companion has no account access and opens no listening port.

1. Save work and exit the ChatGPT desktop app, Codex and any previous panel. Open the companion and choose **安装助手并打开控制台**. It installs the skill under `%USERPROFILE%\.agents\skills\deskoar-dot` and opens the verified panel. If a newer managed version exists, open that version manually.
2. Use the panel to install or upgrade, enable access for the desired time and run **Self-test**. Reopen ChatGPT. In your dot's profile open **Computers**, choose this PC and review **Allow** and **Allow access**. This is a separate, persistent permission. Keep the app open and the PC online.
3. Choose **复制测试消息** to copy a status-only request, review it and send it to your dot. Check the local Codex task for the actual DeskOar status. If local tasks are unavailable on your account, this companion cannot add that capability.

Choose **立即暂停** in the panel to pause DeskOar. **移除助手** removes the unmodified companion skill only. Revoking your dot's computer access is a separate action. DeskOar's updater manages the core program. It does not update the skill.

## 中文快速说明

在 Windows 上打开设置程序，点「安装助手并打开控制台」，启用后完成自检。重新打开 ChatGPT，在 Dot 资料的 Computers 中连接这台电脑。回到设置程序点「复制测试消息」，粘贴到 Dot 对话中核对后发送。查看本地任务返回的真实版本和授权状态。云端环境无法直接读取本机已登录的窗口。

## Build and verification

Use the existing [Windows build environment](../CONTRIBUTING.md). Place the [official 0.10.0 setup](https://github.com/Tabel0112/DeskOar/releases/download/v0.10.0/DeskOar-Windows-0.10.0-Setup.exe) under `dot/bin` without changing its name. Run `python -B build.py` from this folder, then run `bin/DotTests.exe`. The compiler embeds the pinned installer, skill and test message. The companion is unsigned.

The [preview workflow](../.github/workflows/dot-preview.yml) exercises the UI and real MCP status on a disposable hosted Windows desktop. No test signs in to ChatGPT or confirms an individual dot's ability to delegate to the computer.

[Connect a computer to your dot](https://learn.chatgpt.com/docs/dots/computers-and-apps) · [Local skills](https://learn.chatgpt.com/docs/build-skills) · [MIT License](../LICENSE)

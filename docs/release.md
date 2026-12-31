## DeskOar 0.11.0

[简体中文](https://github.com/Tabel0112/DeskOar/blob/v0.11.0/README.zh-CN.md) · [English](https://github.com/Tabel0112/DeskOar/blob/v0.11.0/README.md) · [CLI and Dot](https://github.com/Tabel0112/DeskOar/blob/v0.11.0/docs/tools.md#cli-and-dot)

The Windows installer now includes the local Dot skill, the desktop panel and the MCP server in one file. Open the installer as your normal user. Close an older panel before upgrading. Run **Self-test** and check the version. The executable is unsigned. Verify it against the matching SHA-256 checksum before running it.

- The same 20 desktop and web tools are available over MCP and through a native CLI. A named CLI session keeps window references and browser tabs across calls. It exits after about five minutes without requests.
- The local skill guides the client to use MCP when available and the CLI when the necessary tools are missing. Dot needs access to the intended computer and permission to start local programs. The installer cannot grant this access.
- Check a result before acting again after an interruption. DeskOar never resends an action on a lost connection. Already delivered actions cannot be undone.
- On macOS build from source. Run `python3 dot/install-mac.py` from the repository root to add the optional user skill. Grant Accessibility only to the intended process.

The stable updater checks published releases only.

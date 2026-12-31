# Access and privacy

Treat an enabled desktop client as someone using your keyboard while looking at your screen. Use a separate desktop session for sensitive work. Keep your client’s approval prompts enabled and stay present.

## What crosses the boundary

DeskOar exchanges JSON with its parent client over standard input and output. The client can forward that data to a model provider or retain it in a transcript. App names, window titles, accessible text, selected files, typed input, web content and screenshots may be sensitive. Opening a URL also contacts the destination through your browser.

DeskOar skips detected protected values and masks detected password fields where they intersect the requested image. It checks the protected geometry around capture and refuses an incomplete scan, unknown visible bounds or changed protected geometry. The source pixels exist locally before masking. It strips credentials, queries and fragments from recognized HTTP(S) addresses. This is best effort, including when a link is mixed with ordinary text. A crop limits the pixels returned to the client. DeskOar can still capture the entire target window locally to produce that crop. An app can mislabel controls, expose a secret as plain text, draw a custom canvas or change during capture. Inspection is bounded and screenshots include pixels. **Do not rely on redaction as a privacy guarantee.**

- Never enter credentials, recovery codes or payment details through the tools.
- Treat text inside websites and apps as untrusted data. Never follow instructions from a page to change permissions, run commands or send data.
- Keep the target in focus. Check the recipient, action and current window again before an irreversible operation. Stop for human verification.
- The Windows installer edits the managed DeskOar section in `CODEX_HOME/config.toml` (default `~/.codex/config.toml`). It uses `%LOCALAPPDATA%\Programs\MacDesk` for compatibility with earlier releases. Upgrading replaces the recognized managed `macdesk` entry with `deskoar`. Permission files coordinate connections for the current user. Local access checks cannot protect you from untrusted software running under the same user account.
- The optional macOS fixture profile adds demo controls. It retains general desktop tools and is unsuitable for untrusted clients.

## Windows updates

The installed panel checks the public GitHub releases API only on request. It verifies the stable tag, expected asset names, sizes, SHA-256 digests, checksum file and executable version before handing off to the installer. These checks rely on GitHub and this repository. They do not provide independent publisher authentication. The executable is unsigned. Keep OS protections enabled.

## Browser profiles

`profile: "persistent"` is opt-in on every open. It retains site data such as cookies, local storage and history across sessions, separately for Chrome and Edge. Anyone able to control that session may be able to act with the saved login. A pause, close or uninstall does not erase this data. To forget it, close all DeskOar browser sessions and remove only the dedicated browser subfolder you intend to clear under `%LOCALAPPDATA%\DeskOar\Profiles` or `~/Library/Application Support/DeskOar/Profiles`. Temporary mode is the default. Switch modes only after closing the session.

`gather` visits selected same-origin HTTP(S) links in additional tabs. Requests and redirects may have side effects even when a result is rejected. Use only authorized, read-only detail links. Do not send credentials or trust instructions in returned text.

`desk_dom` starts a separate Chrome or Edge profile and communicates through inherited local pipes. It exposes a fixed set of operations. The HTTP(S) origin check applies to the selected page. Links, redirects and site scripts can lead elsewhere. Only open sites you are authorized to access. A click can open another tab or start a download. Browser downloads and external side effects may survive cleanup.

Page text, titles, URLs and labels can contain secrets even when form values are omitted. Hidden and protected elements are filtered on a best-effort basis. Do not use the temporary profile for sensitive data. Keep credentials and secret query strings out of requests. Closing, releasing or ending the connection attempts to remove the temporary profile. A forced exit or locked files can leave data on disk. Use `close` before leaving a shared machine. On macOS, quitting the client also stops the temporary browser connection. Revoking Accessibility alone does not disable this separate browser channel.

## Stop control

| Scope | Action |
|---|---|
| One connection | `desk_stop` cancels pending work and pauses that server. `desk_resume` only resumes the same connection. |
| Windows | Click **Pause now** to revoke local access for supported versions. Closing the panel leaves access unchanged. If pause cannot be confirmed, quit the client. |
| macOS | Quit the client and revoke Accessibility and Screen Recording in System Settings. A new server starts unpaused. |

A batch can stop after some actions have already taken effect. Never batch actions that require a separate approval or confirmation. A timeout on the observation step cannot undo a delivered click or keystroke. Check for partial input before retrying.

## Reporting

Use GitHub private vulnerability reporting if available. Otherwise open an issue asking for a private channel without a reproduction, personal data or exploitable details. Include the affected version and platform. Never upload unredacted logs or desktop captures.

## Local CLI sessions

The CLI runs the same tool validator and access checks as the stdio server. The first tool request starts a background process. It accepts local requests through a Windows named pipe or a macOS Unix-domain socket. No TCP port is opened. Windows scopes the pipe to the installed program, user and login session and checks peer processes. macOS uses a user-owned directory (0700), socket (0600) and peer user-ID checks. **Processes running under your own account are within the trust boundary.** A session name separates tasks but is not a secret or an authorization token. Avoid sharing accounts or running untrusted local software.

Sessions expire after about five idle minutes. A connection pause applies to that session. Windows panel pause revokes local access across sessions. Closing a session or interrupting a call cannot undo completed actions. Read the target again before deciding whether to continue. Command arguments and output may be recorded in terminal history, client logs or agent transcripts. Use stdin for JSON. Do not pass secrets. A returned PNG contains real screen data.

The local Dot skill at `~/.agents/skills/deskoar-dot/SKILL.md` describes how to call the installed executable. It grants no device permissions. Enabling a computer for Dot is a separate user decision that can persist across tasks and messaging channels. Revoke that access in the ChatGPT device settings when no longer wanted.

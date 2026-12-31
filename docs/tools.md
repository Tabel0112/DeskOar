# From intent to evidence

Ask the client to call `status` first. Read the tool schema from the running server. Parameters, coordinate units and modifiers vary by OS.

| Stage | Tools | Check |
|---|---|---|
| Route a single task | `desk_route` | Choose a URL, managed tab or desktop window. |
| Start a fresh web task | `desk_dom` | Select Chrome or Edge and use the separate profile. |
| Choose an app | `desk_apps`, `desk_open_app`, `desk_open_url` | Confirm the app and PID. Windows launch names are limited to Notepad, Calculator, Paint, Explorer, Edge, Chrome and WeChat (standard Tencent WeChat or Weixin folders). macOS uses bundle IDs. Other running apps can be discovered. |
| Choose a window | `desk_windows`, `desk_focus` | Match the intended title and window. Relisting can invalidate previous IDs. |
| Read it | `desk_inspect`, `desk_screenshot` | Prefer the control list. For a screenshot, check the image scale and window bounds. |
| Use a control | `desk_action`, `desk_type`, `desk_key` | Only use listed actions. Whole-field replacement can remove existing text. Check focus before typing. |
| Use a point | `desk_click_at`, `desk_scroll` | Use coordinates relative to the inspected window. A changed layout requires a new inspection. |
| End or pause | `desk_release`, `desk_stop`, `desk_resume` | Release forgets handles. Stop pauses this connection. Both end its managed browser session. Resume cannot grant local permissions. |

A snapshot identifies one inspection and expires after 120 seconds at most. Take a fresh one after each write. A new inspection invalidates the previous snapshot, including a read-only inspection. Use the latest window ID. Windows can include one in `desk_apps` for the active window or a single unambiguous background window. For multiple candidates, use `desk_windows` with the process ID. On macOS, always list the app’s windows.

## Web workflows

Use `desk_route` for a single task. Choose exactly one target. A `url` opens a separate page, a `tab` with `expectedOrigin` reuses a managed page, and a `window` uses the desktop backend. Choose `read`, `rows` or `search`. Supply a query for search and an expected origin when searching an existing web window. Use `look` with a window for an image. Check `backend` and `localCalls`. A failed second step can return an already opened tab. Check it before opening another.

```json
{"task":"rows","url":"https://example.org/catalog","browser":"edge","waitFor":"Price","waitMs":2500}
```

For more control use `desk_dom`. The examples below are independent. Read the selected page before each action and replace placeholder IDs and labels with current evidence.

```json
{"op":"batch","tab":"TAB","expectedOrigin":"https://example.org","snapshot":"CURRENT","steps":[{"op":"search","query":"bike light","waitFor":"USB"},{"op":"click","label":"USB","waitFor":"Selected USB"}]}
```

Run one to five steps on the same document. Choose exact unique visible labels for click, fill and select. Search and scroll may omit a label. Each step can wait for its own visible result. Inspect `completed`, `partial` and `stopReason`. A step can send input before its wait times out. Read the result before proceeding. Keep link navigation, destructive actions and anything needing further approval separate.

```json
{"op":"click","tab":"TAB","expectedOrigin":"https://example.org","snapshot":"CURRENT","id":"LINK_ID","follow":true,"waitFor":"Specifications"}
```

`follow` observes a link click once. It expects a navigation in the current tab or one identifiable new tab. Specify `destinationOrigin` for a known different destination. Check `followed`, `newTab`, the returned tab and the matching text. For ambiguous or interrupted navigation, list tabs without repeating the click.

```json
{"op":"extract","tab":"TAB","expectedOrigin":"https://example.org","columns":["Name","Price"],"limit":25}
```

`records` groups visible table rows, list items, cards and simple labeled text. Field names depend on headers or labels the page actually exposes. Up to 12 column names can filter fields. Check the original text, missing fields and `truncated`. Only use `linkIds` from a current extraction.

```json
{"op":"collect","tab":"TAB","expectedOrigin":"https://example.org","snapshot":"CURRENT","maxPages":3,"nextLabel":"Next","columns":["Name","Price"]}
```

Collect up to ten views on the same document. Omit `nextLabel` to scroll the viewport. Overlapping records are deduplicated by content, so identical items may merge. A loading indicator alone cannot prove that a page changed. Check for `NO_PROGRESS`. Automatic repeated button clicks require a visible numeric `aria-current="page"` counter advancing by one. Otherwise review `UNCONFIRMED_PAGE` and inspect before continuing. Use explicit link navigation for pages that replace the document.

```json
{"op":"gather","tab":"TAB","expectedOrigin":"https://example.org","snapshot":"CURRENT","ids":["LINK_ID_1","LINK_ID_2"],"columns":["City","Code"],"waitFor":"Code"}
```

Gather reads up to eight selected, same-origin detail links sequentially in temporary tabs, with up to 25 records per detail. It attempts to close the created tabs and restore the source. Check each page and the completion count. Choose read-only links. A redirect can make requests even when the destination cannot be read.

`serverMs` measures successful local tool processing including waits. Where present, `elapsedMs` and `scans` measure work inside the page. These timers overlap. Neither includes model deliberation. Prefer a specific result marker to a fixed sleep.

## Temporary browser

Every open defaults to a fresh or already active temporary profile. To keep a dedicated login, explicitly request `"profile":"persistent"` on each open with user permission. Close the session to change modes. [Storage and cleanup](../SECURITY.md#browser-profiles).

Call `desk_dom` with one JSON object at a time. These examples show the arguments for a hypothetical catalog. Replace the URL and all placeholder values with the authorized site and the latest returned identifiers.

```json
{"op":"open","url":"https://example.org/catalog","browser":"edge"}
```

```json
{"op":"read","tab":"TAB","expectedOrigin":"https://example.org","waitFor":"Search"}
```

```json
{"op":"search","tab":"TAB","expectedOrigin":"https://example.org","snapshot":"FROM_READ","query":"bike light","waitFor":"USB","waitMs":3000}
```

```json
{"op":"click","tab":"TAB","expectedOrigin":"https://example.org","snapshot":"FROM_SEARCH","id":"USB_ID","waitFor":"Details"}
```

| Operation | How to use the result |
|---|---|
| `open` | Supply a complete HTTP(S) URL without credentials. Chrome is the initial default. Further opens create tabs in the same browser. Close the session before changing browsers. |
| `tabs`, `switch` | List managed tabs, then switch by `tab`. Check the origin after redirects. Read again after switching. |
| `read` | Supply `tab` and `expectedOrigin` (scheme, host and non-default port). Check the visible `items`, their `actions` and `truncated`. The default item limit is 100, adjustable from 1 to 250. |
| `search` | Use a unique search field or specify its `id`. Default `button` requires a recognized search button in a form or search region. Use `live` for input only. `enter` activates a recognized button or requests submission on a simple single-field search form. It sends no physical keystroke. |
| `fill`, `select` | Give an `id` and `text`. Replacing existing input requires the known `expectedPrevious` value for fill and search. For a single-choice select, use an exact, unique listed option label. Up to 20 options are inspected. |
| `click`, `scroll` | Click a listed control by `id`. Scroll by signed vertical `pixels` up to 5,000 in either direction, optionally specifying a scrollable pane ID. |
| `back`, `forward` | Move through HTTP(S) history. Confirm the destination with `tabs` and `read`. |
| `close` | End the entire managed session. Save any work first. |

Search, fill, select, click, scroll and history changes require the tab, expected origin and latest snapshot. IDs are local to that snapshot, which expires after two minutes and is consumed on use. A read or document change can invalidate it. For in-page updates, `waitFor` checks visible text, ignoring case, for up to `waitMs` (0–5,000). Only reads repeat. Check `matched` and verify the intended result. Without `follow`, a dispatched link returns `linkDispatched` immediately even with a wait condition. List tabs to find the destination and read it separately. If a navigation interrupted the reply, inspect before acting. Never repeat an uncertain submission automatically.

Only visible main-document content is scanned. Frames, shadow trees, browser dialogs, canvas pixels and trusted hardware events need other approaches. Use the desktop tools for existing profiles or visual inspection. Stop for login and human verification. Pages may react to synthetic events differently, intercept submissions or change asynchronously. A successful dispatch alone cannot prove that a task succeeded.

## Choosing an inspection

| `desk_inspect` mode | Result | Next step |
|---|---|---|
| `read` | Visible accessible text in `text`, with duplicate lines removed and no snapshot | Summarize the current view or look for evidence that an action worked |
| `rows` | Text grouped by vertical proximity in `rows`, including repeats, without a snapshot | Compare list entries. Check visually when columns wrap or overlap |
| `tabs` | Native tabs outside the page, plus selection state when available | Use `desk_action` with `press` only if offered, then check the new page |
| `full` (default) | Controls, available actions, geometry and a snapshot | Use one control, capture the window or send one input action |
| `search` (Windows) | Candidate pairs for a search | Verify the intended pair before submitting |

Set `limit` to bound the result. A `truncated` response may omit text or controls. For a bounded preview, supply `previewNodes` in full mode (also supported in macOS read mode). A preview does not issue action handles. Windows may retry a fast read once if a page changes mid-read while its window stays in front. It never repeats the key or click that triggered the change.

A visible document can supply a sanitized URL. If `pageIdentity` is `ambiguous` or `unavailable`, do not infer an origin from the title. Canvas content, virtualized rows and some custom tabs may be missing. When browser controls are absent, check the focused window again. On macOS, `desk_focus` can request Chromium accessibility even on an already focused window.

## Looking at pictures and long pages

For a visual comparison, first inspect in full mode. Call `desk_screenshot` with that snapshot. To look closer, include all four bounds in window coordinates, measured from the top left.

```json
{"snapshot":"<full snapshot>","x":120,"y":90,"width":320,"height":240}
```

A pixel at `(u, v)` in the returned PNG maps to the window at `(offsetX + u × logicalWidth / width, offsetY + v × logicalHeight / height)`. Use the actual PNG dimensions, round for integer inputs and check the target before clicking. A blank or single-color crop may be rejected. Choose a wider area if safe. A text read alone cannot establish color, layout or image quality.

Scroll only when more content is needed. Use a fresh full snapshot and point inside the intended scrollable pane. Positive `pixels` requests downward movement. Apps choose the actual distance. Read again and compare a visible heading or row. Stop if nothing changes or the target becomes unclear.

## Read the result with the action

On `desk_focus`, `desk_action`, `desk_click_at`, `desk_key`, `desk_scroll`, `desk_type` and `desk_search`, set `after` to `full`, `read`, `rows` or `tabs`. The new inspection is in `view`. Only its fresh handles are usable. On macOS an action result can omit controls without a visible window intersection. Use a standalone full inspection for those controls. Use `full` when the next step needs a control.

```json
{"snapshot":"<tabs snapshot>","id":"<tab ID>","action":"press","after":"read","waitFor":"Catalog","waitMs":2000}
```

Use a distinctive visible label or phrase for `waitFor` on an observation or standalone inspection. Matching ignores case and accepts a substring, including text already present. The default wait with a target is 1,400 ms. A budget of 0–5,000 ms bounds polling. An OS read may take longer. There is no polling between requests. Verify the URL or window and the result itself. A false `matched` or an `observationError` can follow a successful action. Inspect again without replaying it. If a link opened a separate window, list the app’s windows and select the intended one.

## Search on both platforms

For a native window with a single labeled search field and button, call `desk_search` with its window ID and query. For a web form, include the authorized origin. This illustrative origin is reserved for examples.

```json
{
  "window": "<focused window ID>",
  "query": "blue notebook",
  "expectedOrigin": "https://example.org",
  "submit": "button",
  "after": "full",
  "waitFor": "Filter",
  "waitMs": 2000
}
```

An origin includes the scheme, host and effective port. Paths, credentials, fragments and query strings are rejected here. The check binds the field to its document. It cannot constrain where a website sends a submitted form.

Use the default `button` for a labeled field and search button. Only choose `enter` for a known Enter-to-search form. A buttonless field can be refused if other web buttons are present. Accessibility cannot reliably expose external form associations or custom key handlers. When in doubt use `live` and inspect the result. For suggestions and live filtering, `live` does not send a submit action. Apps can react to typing. Search expects recognizable English or Chinese search labels. If the form is ambiguous, inspect and choose individual controls. A text match cannot prove the search results are correct.

On Windows, when selection is necessary, inspect with `mode: "search"`. Review the page, group and origin of the intended field, then choose **one** entry in `searchPairs`.

```json
{
  "snapshot": "<fresh snapshot>",
  "field": "<field ID>",
  "button": "<button ID>",
  "query": "blue notebook"
}
```

Only provide `expectedPrevious` if replacing the exact existing query is authorized. On Windows, if `resultState` is `not_submitted`, resolve the ambiguity before continuing. If the request was dispatched, inspect again without submitting a second time. `matches_visible` means matching labels were observed. It cannot establish that the results are correct. The client must verify the outcome independently.

## Short sequences on one page

Use `desk_batch` with 1–5 steps when the labels and intent are already known. Use the current full snapshot for web content. A native window can also be selected directly. A new inspection, expired handle or changed document can invalidate a snapshot.

```json
{
  "window": "<window ID>",
  "snapshot": "<full snapshot>",
  "steps": [
    {"action":"press","label":"USB","waitFor":"Aurora 600 details"},
    {"action":"press","label":"Aurora 600 details","waitFor":"Item number"}
  ]
}
```

Each step needs a unique exact label and a supported action (`press`, `focus` or `setValue`). Only `setValue` takes `text`, for an empty field. Use single actions for navigation and any decision requiring confirmation. A batch cannot roll back. On a stop, check `completed`, the error and the latest safe view. An uncertain action may have reached the application.

## Recovery

On a stale handle, reselect the target. On partial typing, read the field and use the reported character count before deciding how to continue. On lost focus, restore it manually if required. If a control is missing, try a fuller inspection. Stop if the target remains ambiguous.

## CLI and Dot

Use a connected local task on the intended computer. The [skill](../dot/deskoar-dot/SKILL.md) describes the interface. The Windows setup installs it with the executable. On macOS run `python3 dot/install-mac.py` after building, keeping the checkout in place. To remove that exact skill, run the same command with `--remove` before moving the build. The helper leaves custom skills alone. New tasks may require restarting the client.

A client can choose MCP if it exposes the required tools. If the tools are absent or the server could not start, the client can use the CLI. This decision is made by the client. Keep a task on one interface. The CLI cannot reuse an MCP handle. A timeout or denied action is never a reason to resend the command through another interface.

On macOS from the checkout root, try

```sh
macos/bin/deskoar --cli list
macos/bin/deskoar --cli schema desk_route
macos/bin/deskoar --cli --session demo status
macos/bin/deskoar --cli --session demo close
```

In Windows PowerShell, pipe output from the installed GUI executable. For non-ASCII JSON set the pipeline encoding to UTF-8. Pass one JSON object through stdin with `-` to avoid shell quoting.

```powershell
$exe = Join-Path $env:LOCALAPPDATA 'Programs\MacDesk\DeskOar-0.11.0.exe'
$OutputEncoding = [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
& $exe --cli schema desk_windows | Out-String
'{}' | & $exe --cli --session demo status - | Out-String
& $exe --cli --session demo close | Out-String
```

Each call returns a JSON value on stdout. The `list` and `schema` commands describe the actual executable. A tool accepts an optional JSON object of up to 1 MiB. An argument of `-` reads to EOF. Errors return a nonzero exit code. Also check successful results for partial progress, unmatched waits and truncation. Screenshot results include a Base64 `png` field. Use an image-aware viewer and avoid logging that field.

Choose a unique session name per task (1–32 ASCII letters, digits, underscore or hyphen). Omitting it uses `default`. The first tool starts a local process. Reuse the name for later calls. A session preserves pause state, current handles and managed tabs until close or about five idle minutes. Snapshots can expire sooner. `close` releases that session and its managed browser. Save any work before closing. A new session starts with fresh handles. Windows panel access still applies.

For a changed window or stale snapshot, inspect the intended target again. Retry a step only after establishing it never ran and is still authorized. Confirm consequential operations separately. The residence time of the helper does not grant any further permissions.

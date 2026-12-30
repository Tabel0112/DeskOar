# From intent to evidence

Ask the client to call `status` first. Read the tool schema from the running server. Parameters, coordinate units and modifiers vary by OS.

| Stage | Tools | Check |
|---|---|---|
| Choose an app | `desk_apps`, `desk_open_app`, `desk_open_url` | Confirm the app and PID. Windows launch names are limited to Notepad, Calculator, Paint, Explorer, Edge and Chrome. Other running apps can be discovered. |
| Choose a window | `desk_windows`, `desk_focus` | Match the intended title and window. Relisting can invalidate previous IDs. |
| Read it | `desk_inspect`, `desk_screenshot` | Prefer the control list. For a screenshot, check the image scale and window bounds. |
| Use a control | `desk_action`, `desk_type`, `desk_key` | Only use listed actions. Whole-field replacement can remove existing text. Check focus before typing. |
| Use a point | `desk_click_at`, `desk_scroll` | Use coordinates relative to the inspected window. A changed layout requires a new inspection. |
| End or pause | `desk_release`, `desk_stop`, `desk_resume` | Release forgets handles. Stop pauses this connection. Resume cannot grant local permissions. |

A snapshot identifies one inspection and expires after 120 seconds at most. Take a fresh one after each write. A read-only macOS preview with `previewNodes` bounds the tree walk, invalidates the last actionable snapshot and returns no control IDs.

## Windows search

For a native window with a single labeled search field and button, call `desk_search` with its window ID and query. For a web form, include the authorized origin. This illustrative origin is reserved for examples.

```json
{
  "window": "<focused window ID>",
  "query": "blue notebook",
  "expectedOrigin": "https://example.org",
  "waitMs": 1400
}
```

An origin includes the scheme, host and effective port. Paths, credentials, fragments and query strings are rejected here. The check binds the field to its document. It cannot constrain where a website sends a submitted form.

When selection is necessary, inspect with `mode: "search"`. Review the page, group and origin of the intended field, then choose **one** entry in `searchPairs`.

```json
{
  "snapshot": "<fresh snapshot>",
  "field": "<field ID>",
  "button": "<button ID>",
  "query": "blue notebook"
}
```

Only provide `expectedPrevious` if replacing the exact existing query is authorized. If `resultState` is `not_submitted`, resolve the ambiguity before continuing. If the request was dispatched, inspect again without submitting a second time. `matches_visible` means matching labels were observed. It cannot establish that the results are correct. The client must verify the outcome independently.

## Recovery

On a stale handle, reselect the target. On partial typing, read the field and use the reported character count before deciding how to continue. On lost focus, restore it manually if required. If a control is missing, try a fuller inspection. Stop if the target remains ambiguous.

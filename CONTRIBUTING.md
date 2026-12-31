# Build and test

Please include the OS, the affected tool and an example using synthetic data. Keep desktop actions bound to the selected window. Include a failing case for ambiguous or changed targets and verify the resulting app state after a successful action.

## Windows

Use Python 3.10+, the .NET SDK with Roslyn and the .NET Framework 4.8 targeting pack on Windows. No package restore is needed. From `windows/` run

```powershell
python -B check.py
python -B tests/protocol.py build/DeskOar-Setup.exe --mcp
```

`python -B build.py` builds just the executable. The test suite exercises configuration, installation, focus recovery, search selection, transport and simulated UI Automation trees. The hosted panel test is for a disposable GitHub-hosted Windows runner only. It installs and enables the packaged server, runs a local UI test and checks pause and removal. The installed server also drives Chrome and Edge with temporary profiles and loopback pages. It checks tab changes, page text, masked and unmasked crop pixels, pointer input, scrolling, focus and Notepad launch. The hosted test also exercises the temporary browser on both Chrome and Edge, including stale controls, private labels, changed submission targets and link navigation. The catalog benchmark includes one warmup and five timed runs through search, filtering and detail verification. Never run these hosted tests on a personal desktop.

For a cross-build, set `NET48_REFS` to the reference directory, `CSC` to Roslyn's csc.dll and `DOTNET` to the host. With Mono, set `MONO` to the executable and run `python3 -B check.py`. For packaged installation checks use `python3 -B tests/release.py "$MONO" build/DeskOar-Setup.exe`. This last check substitutes the shortcut and uses temporary user profiles. Legacy upgrade fixtures are optional and are not distributed here.

## macOS

Run `make` in `macos/` with Xcode command line tools, a macOS 14+ SDK and Python 3. The build embeds pages from `Pages/`. Only `bin/deskoar` is needed to run the server.

| Command | What to expect |
|---|---|
| `python3 -B Tests/smoke.py` | Core MCP checks with no desktop input |
| `make view-test` | Synthetic tab metadata, URL filtering, text and screenshot pixels without desktop input |
| `python3 -B Tests/dom.py --only advanced` | Routing, collection, navigation and restart using a disposable test home |
| `python3 -B Tests/dom.py --codex` | Chrome DOM catalog benchmark and navigation tests in a temporary profile |
| `python3 -B Tests/catalog.py --codex` | Chrome catalog search, filter and detail read through the Codex app-server. Add `--individual` for separate actions and inspections. Both use real foreground input, one warmup and five timed runs. |
| `make test` | Core plus visible AppKit and offline WebKit fixtures |
| `make codex-test` | Same checks through temporary Codex app-server profiles |
| `make desktop-test browser-test cancel-test` | Real pointer, keyboard, screenshot and cancellation tests. Requires permissions, a free desktop and Google Chrome. The browser uses a disposable profile and loopback HTTP. |
| `make benchmark` | Repeated browser inspections through Codex, with the same desktop requirements |

Keep real desktop tests serial. Never type or switch windows during those tests. Never attach personal screenshots, permits, client configurations or executable build directories to a contribution.

## Release process

A version tag matching the Windows assembly triggers the same platform checks as the main branch. The release job depends on both platforms, checks the Windows artifact digest and publishes the tested installer with a checksum. The macOS release is source-only.

If a platform runner was unavailable, maintainers can publish a previously verified build by updating `.github/releases/verified.json` on main. The workflow checks both successful platform jobs against the tagged source trees, requires the Windows job to match the entire tagged commit, and verifies both the artifact digest and installer checksum. It never rebuilds the executable.


## Comparing browser modes

Use `python3 -B Tests/dom.py --codex --only benchmark` on macOS. Windows runs the same `benchmarks/workflow.py` through the installed server in hosted desktop tests, including a comparison with the checksum-pinned previous installer. Run serially. Count the initial read, search, filter and detail click as four calls, or the read and batch as two. Verify the final item number on every run. Report the median of ten runs after one warmup per mode. The fixture simulates 310 ms of page work. Browser startup, reset, internet and model time are separate. The optional desktop catalog test uses five timed runs. Compare only like-for-like clients and environments.

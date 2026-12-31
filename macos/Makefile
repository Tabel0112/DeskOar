.PHONY: all test cli-test dom-test view-test codex-test web-test web-codex-test desktop-test browser-test cancel-test benchmark codex-gui-test
all: bin/deskoar

bin/deskoar: $(wildcard Sources/*.swift Pages/*.html) Pages Makefile Build/build.py ../dom/page.js
	python3 Build/build.py

# Offline. Includes the opt-in compatibility profile without changing user config.
test: all view-test cli-test
	python3 -B Tests/smoke.py
	python3 -B Tests/smoke.py --fixtures
	python3 -B Tests/web.py

cli-test: all
	python3 -B Tests/cli.py

codex-test: all
	python3 -B Tests/smoke.py --codex
	python3 -B Tests/smoke.py --codex --fixtures
	python3 -B Tests/web.py --codex

web-test: all
	python3 -B Tests/web.py

web-codex-test: all
	python3 -B Tests/web.py --codex

# Opt-in. Visible disposable windows and real keyboard/pointer. Run serially.
desktop-test: all
	python3 -B Tests/desktop.py

browser-test: all
	python3 -B Tests/browser.py

cancel-test: all
	python3 -B Tests/cancel.py

benchmark: all
	python3 -B Tests/browser.py --codex --samples 20

codex-gui-test: all
	python3 -B Tests/desktop.py --codex
	python3 -B Tests/browser.py --codex
	python3 -B Tests/cancel.py --codex

# Synthetic pixels and AX metadata only. No desktop session required.
view-test:
	@set -eu; tmp=$$(mktemp -d); trap 'rm -f "$$tmp/view-test"; rmdir "$$tmp"' EXIT; \
	xcrun swiftc -swift-version 5 -module-cache-path "$${TMPDIR:-/tmp}/deskoar-modules-$$(id -u)" \
		Sources/DesktopView.swift Sources/DesktopWorkflow.swift Tests/DesktopViewTests.swift -o "$$tmp/view-test"; \
	"$$tmp/view-test"

dom-test: all
	python3 -B Tests/dom.py

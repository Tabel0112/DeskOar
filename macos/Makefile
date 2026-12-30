.PHONY: all test codex-test web-test web-codex-test desktop-test browser-test cancel-test benchmark codex-gui-test
all: bin/macdesk

bin/macdesk: $(wildcard Sources/*.swift Pages/*.html) Pages Makefile Build/build.py
	python3 Build/build.py

# Offline. Includes the opt-in compatibility profile without changing user config.
test: all
	python3 -B Tests/smoke.py
	python3 -B Tests/smoke.py --fixtures
	python3 -B Tests/web.py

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

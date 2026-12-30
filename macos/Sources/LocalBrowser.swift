import AppKit
import WebKit

// WebKit callbacks are main-actor isolated. A late response after a timeout
// must never resume the continuation twice or satisfy a subsequent request.
@MainActor
private func bounded<T>(_ start: (@escaping @MainActor (Result<T, Error>) -> Void) -> Void) async throws -> T {
    try Task.checkCancellation()
    return try await withCheckedThrowingContinuation { continuation in
        var pending: CheckedContinuation<T, Error>? = continuation
        let finish: @MainActor (Result<T, Error>) -> Void = { result in
            pending?.resume(with: result)
            pending = nil
        }
        DispatchQueue.main.asyncAfter(deadline: .now() + 8) {
            finish(.failure(NativeError("WebKit timed out. Open the local page again.")))
        }
        start(finish)
    }
}

@MainActor
final class LocalBrowser: NSObject, NSWindowDelegate, WKNavigationDelegate, WKUIDelegate {
    private var window: NSWindow?
    private var view: WKWebView? { window?.contentView as? WKWebView }
    private var rules: WKContentRuleList?
    private var history = [String]()
    var currentPage: String? { window?.isVisible == true && loading == nil ? history.last : nil }
    private var loading: (@MainActor (Result<Void, Error>) -> Void)?
    private var allowInitialLoad = false

    func call(_ name: String, _ args: Object) async throws -> Object {
        switch name {
        case "web_open":
            guard let page = args["page"] as? String else { throw NativeError("Expected a local page name.") }
            return try await show([page])
        case "web_close":
            window?.close()
            return ["closed": true]
        default: break
        }
        guard let web = view, window?.isVisible == true, loading == nil, !history.isEmpty else {
            throw NativeError("Open a local page first.")
        }
        switch name {
        case "web_back":
            guard history.count > 1 else { throw NativeError("No previous local page.") }
            return try await show(Array(history.dropLast()))
        case "web_screenshot":
            return try await screenshot(web)
        case "web_inspect", "web_scroll", "web_fill", "web_click":
            let state = try await perform(web, name, args)
            if let next = state["destination"] as? String {
                guard localPageNames.contains(next) else { throw NativeError("Blocked unknown local page.") }
                return try await show(Array(history.suffix(63)) + [next])
            }
            return state
        default: throw NativeError("Unknown local browser tool.")
        }
    }

    // Block all resource requests at the WebKit level, allowing only the
    // synthetic about:blank document used by loadHTMLString.
    private func isolationRules() async throws -> WKContentRuleList {
        if let rules { return rules }
        let source = #"""
        [
          {"trigger":{"url-filter":".*"},"action":{"type":"block"}},
          {"trigger":{"url-filter":"^about:blank$"},"action":{"type":"ignore-previous-rules"}}
        ]
        """#
        let compiled: WKContentRuleList = try await bounded { finish in
            WKContentRuleListStore.default().compileContentRuleList(
                forIdentifier: "DeskOar.LocalOnly.v1", encodedContentRuleList: source
            ) { rules, error in
                if let rules { finish(.success(rules)) }
                else { finish(.failure(error ?? NativeError("Failed to install local browser rules."))) }
            }
        }
        rules = compiled
        return compiled
    }

    private func show(_ pages: [String]) async throws -> Object {
        guard let page = pages.last, localPageNames.contains(page) else { throw NativeError("Unknown local page.") }
        var html = try localPageHTML(page)
        guard let head = html.range(of: "<head>") else { throw NativeError("Missing fixture head.") }
        html.insert(contentsOf: """
        <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; form-action 'none'; base-uri 'none'">
        <meta http-equiv="x-dns-prefetch-control" content="off">
        """, at: head.upperBound)

        let config = WKWebViewConfiguration()
        config.websiteDataStore = .nonPersistent()
        config.preferences.javaScriptCanOpenWindowsAutomatically = false
        config.userContentController.add(try await isolationRules())
        try Task.checkCancellation()
        let guardScript = """
        for (const event of ['contextmenu','dragstart','dragover','drop','auxclick'])
            document.addEventListener(event, e => e.preventDefault(), true);
        document.addEventListener('click', e => {
            if (e.target.closest('a')) e.preventDefault();
        }, true);
        """
        config.userContentController.addUserScript(WKUserScript(
            source: guardScript, injectionTime: .atDocumentStart, forMainFrameOnly: true, in: .defaultClient))

        // Each document has a fresh content world, nonpersistent store and ID space.
        let rect = NSRect(x: 0, y: 0, width: 920, height: 680)
        let web = WKWebView(frame: rect, configuration: config)
        web.navigationDelegate = self
        web.uiDelegate = self
        web.allowsLinkPreview = false
        if window == nil {
            let w = NSWindow(contentRect: rect, styleMask: [.titled, .closable], backing: .buffered, defer: false)
            w.isReleasedWhenClosed = false
            w.delegate = self
            w.center()
            window = w
        }
        window?.title = "DeskOar · Local · " + page
        window?.contentView = web
        window?.makeKeyAndOrderFront(nil)
        history = pages
        do {
            try await bounded { finish in
                loading = finish
                allowInitialLoad = true
                if web.loadHTMLString(html, baseURL: nil) == nil {
                    finish(.failure(NativeError("Cannot start local page.")))
                }
            }
            return try await perform(web, "web_inspect", [:])
        } catch {
            if web === view { window?.close() }
            throw error
        }
    }

    func windowWillClose(_ notification: Notification) {
        view?.stopLoading()
        window = nil
        history = []
        finishLoad(.failure(NativeError("Local browser closed.")))
    }

    private func finishLoad(_ result: Result<Void, Error>) {
        allowInitialLoad = false
        loading?(result)
        loading = nil
    }

    func webView(_ web: WKWebView, decidePolicyFor action: WKNavigationAction) async -> WKNavigationActionPolicy {
        guard web === view, allowInitialLoad, action.targetFrame?.isMainFrame == true,
              action.navigationType == .other, !action.shouldPerformDownload,
              action.request.url?.absoluteString == "about:blank" else { return .cancel }
        allowInitialLoad = false
        return .allow
    }

    func webView(_ web: WKWebView, decidePolicyFor response: WKNavigationResponse) async -> WKNavigationResponsePolicy {
        guard web === view, loading != nil, response.isForMainFrame, response.canShowMIMEType,
              response.response.url?.absoluteString == "about:blank",
              response.response.mimeType == "text/html" else { return .cancel }
        return .allow
    }

    func webView(_ web: WKWebView, didFinish navigation: WKNavigation!) {
        if web === view { finishLoad(.success(())) }
    }

    func webView(_ web: WKWebView, didFail navigation: WKNavigation!, withError error: Error) {
        if web === view { finishLoad(.failure(error)) }
    }

    func webView(_ web: WKWebView, didFailProvisionalNavigation navigation: WKNavigation!, withError error: Error) {
        if web === view { finishLoad(.failure(error)) }
    }

    func webViewWebContentProcessDidTerminate(_ web: WKWebView) {
        if web === view { window?.close() }
    }

    func webView(_ web: WKWebView, createWebViewWith configuration: WKWebViewConfiguration,
                 for action: WKNavigationAction, windowFeatures: WKWindowFeatures) -> WKWebView? { nil }

    func webView(_ web: WKWebView, runOpenPanelWith parameters: WKOpenPanelParameters,
                 initiatedByFrame frame: WKFrameInfo, completionHandler: @escaping ([URL]?) -> Void) {
        completionHandler(nil)
    }

    private func screenshot(_ web: WKWebView) async throws -> Object {
        let image: NSImage = try await bounded { finish in
            web.takeSnapshot(with: nil) { image, error in
                if let image { finish(.success(image)) }
                else { finish(.failure(error ?? NativeError("Local screenshot failed."))) }
            }
        }
        guard web === view, let data = image.tiffRepresentation, let bitmap = NSBitmapImageRep(data: data),
              let png = bitmap.representation(using: .png, properties: [:]) else {
            throw NativeError("Could not encode local screenshot.")
        }
        return ["width": bitmap.pixelsWide, "height": bitmap.pixelsHigh, "png": png.base64EncodedString()]
    }

    private func perform(_ web: WKWebView, _ action: String, _ args: Object) async throws -> Object {
        let arguments: Object = ["action": action, "params": args, "nonce": UUID().uuidString]
        let result: Any = try await bounded { finish in
            web.callAsyncJavaScript(Self.interact, arguments: arguments, in: nil, in: .defaultClient) { finish($0) }
        }
        guard web === view, let page = history.last, var state = result as? Object else {
            throw NativeError("Local document unavailable.")
        }
        if let error = state["error"] as? String { throw NativeError(error) }
        state["page"] = page
        return state
    }

    // Keep actual node references in an isolated script world. Never interpolate
    // a caller's ID or text into JavaScript, selectors, or HTML.
    private static let interact = #"""
    const ids = globalThis.deskOarIDs ??= new Map();
    const selector = 'button,a[href],textarea,select,input:not([type=hidden],[type=password],[type=file])';
    const visible = el => el.isConnected && el.matches(selector) && el.getClientRects().length &&
        getComputedStyle(el).visibility === 'visible';
    const disabled = el => el.matches(':disabled') || !!el.closest('[inert],[aria-disabled="true"]');
    if (action === 'web_click' || action === 'web_fill') {
        const el = [...ids.keys()].find(node => ids.get(node) === params.id);
        if (!el || !visible(el)) return {error:'Stale or unknown control ID. Inspect the local page again.'};
        if (disabled(el)) return {error:'Control is disabled.'};
        if (action === 'web_click') {
            if (el.localName === 'a') {
                const href = el.getAttribute('href');
                if (!href.startsWith('#') || el.hasAttribute('download') || el.hasAttribute('target'))
                    return {error:'Blocked link. Only named local fixtures are allowed.'};
                return {destination:href.slice(1)};
            }
            if (el.type === 'file') return {error:'File selection is disabled.'};
            el.scrollIntoView({block:'nearest'});
            el.focus({preventScroll:true});
            el.click();
        } else {
            const text = params.text;
            if (typeof text !== 'string' || el.readOnly) return {error:'Expected a writable field and text.'};
            if (el.localName === 'select') {
                const option = Array.from(el.options).find(o => o.value === text);
                if (!option || option.matches(':disabled')) return {error:'Unknown or disabled option value.'};
            } else if (el.localName !== 'textarea' &&
                      !(el.localName === 'input' && ['text','search','tel','email','number'].includes(el.type))) {
                return {error:'Fill a text field or select. Use click for buttons and checkboxes.'};
            }
            const probe = el.cloneNode(true);
            probe.value = text;
            if (probe.value !== text || (el.maxLength >= 0 && text.length > el.maxLength))
                return {error:'Value is invalid for this control.'};
            el.focus();
            el.value = text;
            for (const name of ['input','change']) el.dispatchEvent(new Event(name,{bubbles:true}));
        }
    } else if (action === 'web_scroll') {
        window.scrollBy(0,params.pixels);
    }

    const elements = Array.from(document.querySelectorAll(selector)).filter(visible);
    for (const node of ids.keys()) if (!elements.includes(node)) ids.delete(node);
    const controls = elements.map((el,index) => {
        if (!ids.has(el)) ids.set(el,nonce+'-'+index);
        const item = {
            id:ids.get(el), tag:el.localName, type:el.type || el.localName,
            label:el.getAttribute('aria-label') || el.labels?.[0]?.innerText || el.innerText || el.placeholder || '',
            value:el.value ?? '', disabled:disabled(el)
        };
        if (el.type === 'checkbox' || el.type === 'radio') item.checked = el.checked;
        if (el.localName === 'select')
            item.options = Array.from(el.options, o => ({label:o.label,value:o.value,disabled:o.matches(':disabled')}));
        return item;
    });
    const root = document.scrollingElement;
    return {title:document.title,text:document.body.innerText,scrollY:window.scrollY,
            maxScroll:Math.max(0,root.scrollHeight-root.clientHeight),controls};
    """#
}

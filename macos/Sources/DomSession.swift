import Foundation

// Chromium can use a URL as the title, or a page may embed one in other
// text. Redact whole tokens before truncation so partial URLs cannot escape.
private func tabTitle(_ title: String, url: String, origin: String?) -> String {
    if title == url { return origin ?? "" }
    var result = ""
    for word in title.split(whereSeparator: { $0.isWhitespace }) {
        let host = word.prefix { $0 != "?" && $0 != "#" }
        let address = word.contains("://") || (host.endIndex != word.endIndex &&
            (host.contains(".") || host.contains(":") || host.lowercased().contains("localhost")))
        if !result.isEmpty { result.append(" ") }
        result += address ? "[url]" : String(word.unicodeScalars.prefix(200))
        if result.unicodeScalars.count >= 200 { break }
    }
    return String(result.unicodeScalars.prefix(200))
}

@MainActor
final class DomSession {
    private let worker = DomWorker()

    func call(_ args: Object) async throws -> Object {
        let request = DomRequest()
        return try await withTaskCancellationHandler {
            try await withCheckedThrowingContinuation { continuation in
                worker.queue.async { [worker] in
                    continuation.resume(with: Result { try worker.run(args, request) })
                }
            }
        } onCancel: { request.cancel() }
    }

    func close() async {
        await withCheckedContinuation { continuation in
            worker.queue.async { [worker] in
                worker.close()
                continuation.resume()
            }
        }
    }
}

// Confined to queue. CDP target IDs only identify pages in this child.
// Keep the attachment alive so the document's isolated world retains its node map.
private final class DomWorker: @unchecked Sendable {
    let queue = DispatchQueue(label: "deskoar.dom")
    private var pipe: DomPipe?
    private var exitMonitor: DispatchSourceProcess?
    private var attached = [String:String]()

    func close() {
        exitMonitor?.cancel()
        exitMonitor = nil
        pipe?.shutdown()
        pipe = nil
        attached.removeAll()
    }

    func run(_ args: Object, _ request: DomRequest) throws -> Object {
        let op = args["op"] as? String ?? ""
        try request.check()
        do {
            if op == "close" {
                close()
                return ["closed":true]
            }
            if op == "open" { return try open(args, request) }
            guard let pipe else { throw NativeError("Open a DOM session first.", code:"NO_SESSION") }
            let pages = try targets(pipe, request)
            if op == "tabs" {
                let tabs: [Object] = pages.map { page in
                    let url = page["url"] as? String ?? ""
                    let origin = DesktopView.origin(url)
                    let title = page["title"] as? String ?? ""
                    return ["tab":page["targetId"]!, "title":tabTitle(title, url:url, origin:origin),
                            "origin":(origin as Any?) ?? NSNull()]
                }
                return ["tabs":tabs, "outcome":"verified"]
            }
            guard let tab = args["tab"] as? String, pages.contains(where: { $0["targetId"] as? String == tab }) else {
                throw NativeError("Unknown or closed tab. List tabs again.", code:"STALE_TAB")
            }
            if op == "switch" {
                _ = try pipe.send(request, "Target.activateTarget", ["targetId":tab], writing:true)
                return ["tab":tab]
            }
            let session = try attach(pipe, request, tab)
            return try interact(pipe, request, args, op, tab, session)
        } catch is DomPipe.Failure {
            close()
            throw NativeError("Browser disconnected, timed out or returned an invalid response. Session closed.",
                              code:"CDP_ERROR", outcome:["tabs","read"].contains(op) ? "failed" : "unknown")
        } catch is CancellationError {
            // Cancellation can interrupt a partial frame or a dispatched operation.
            close()
            throw NativeError("DOM operation cancelled. Session closed.", code:"CANCELLED", outcome:"unknown")
        }
    }

    private func attach(_ pipe: DomPipe, _ request: DomRequest, _ tab: String) throws -> String {
        if let session = attached[tab] { return session }
        let result = try pipe.send(request, "Target.attachToTarget", ["targetId":tab, "flatten":true])
        guard let session = result["sessionId"] as? String else { throw DomPipe.Failure.malformed }
        attached[tab] = session
        return session
    }

    private func mainFrame(_ pipe: DomPipe, _ request: DomRequest, _ session: String) throws -> Object {
        let tree = try pipe.send(request, "Page.getFrameTree", session:session)
        guard let frame = (tree["frameTree"] as? Object)?["frame"] as? Object else { throw DomPipe.Failure.malformed }
        return frame
    }

    private func targets(_ pipe: DomPipe, _ request: DomRequest) throws -> [Object] {
        let result = try pipe.send(request, "Target.getTargets")
        guard let infos = result["targetInfos"] as? [Object] else { throw DomPipe.Failure.malformed }
        let pages = infos.filter {
            $0["type"] as? String == "page" && $0["subtype"] as? String != "prerender" && $0["targetId"] is String
        }
        let ids = Set(pages.compactMap { $0["targetId"] as? String })
        attached = attached.filter { ids.contains($0.key) }
        return pages
    }

    private func open(_ args: Object, _ request: DomRequest) throws -> Object {
        let browser = args["browser"] as? String ?? pipe?.browser ?? "chrome"
        var blank: String?
        if pipe == nil {
            let child = try DomPipe(browser, request)
            pipe = child
            // A user can quit this browser while the MCP connection sits idle.
            let monitor = DispatchSource.makeProcessSource(identifier:child.pid, eventMask:.exit, queue:queue)
            monitor.setEventHandler { [weak self] in
                if self?.pipe === child { self?.close() }
            }
            exitMonitor = monitor
            monitor.resume()
            do {
                try child.verify(request)
                var initial = try targets(child, request)
                for _ in 0..<20 {
                    if !initial.isEmpty { break }
                    usleep(50_000)
                    initial = try targets(child, request)
                }
                try child.verifyProfile()
                if initial.count == 1, initial[0]["url"] as? String == "about:blank" {
                    blank = initial[0]["targetId"] as? String
                }
            } catch {
                close()
                throw error
            }
        }
        guard let pipe, pipe.browser == browser else {
            throw NativeError("Close the current session before changing browsers.", code:"BROWSER_MISMATCH")
        }
        guard let url = args["url"] as? String else { throw NativeError("Missing URL.", code:"INVALID_ARGUMENT") }
        let result = try pipe.send(request, "Target.createTarget", ["url":url], writing:true)
        guard let tab = result["targetId"] as? String else { throw DomPipe.Failure.malformed }
        if let blank, blank != tab, try targets(pipe, request).contains(where: {
            $0["targetId"] as? String == blank && $0["url"] as? String == "about:blank"
        }) {
            _ = try pipe.send(request, "Target.closeTarget", ["targetId":blank])
        }
        // Target creation can precede the first navigation commit. Only observe
        // the frame here. Never dispatch a second navigation to wait for it.
        let session = try attach(pipe, request, tab)
        let until = DispatchTime.now() + .seconds(6)
        repeat {
            let frame = try mainFrame(pipe, request, session)
            if frame["unreachableUrl"] != nil { break }
            if DesktopView.origin(frame["url"] as? String ?? "") != nil { return ["tab":tab, "opened":true] }
            usleep(50_000)
        } while DispatchTime.now() < until
        throw NativeError("Tab created but navigation unconfirmed. List tabs before retrying.",
                          code:"UNKNOWN_OUTCOME", outcome:"unknown")
    }

    private func interact(_ pipe: DomPipe, _ request: DomRequest, _ args: Object, _ op: String,
                          _ tab: String, _ session: String) throws -> Object {
        let frame = try mainFrame(pipe, request, session)
        guard let id = frame["id"] as? String else { throw DomPipe.Failure.malformed }
        guard let expected = DesktopView.origin(args["expectedOrigin"] as? String ?? "", strict:true),
              frame["unreachableUrl"] == nil, DesktopView.origin(frame["url"] as? String ?? "") == expected
        else { throw NativeError("Check the tab and expected origin.", code:"ORIGIN_MISMATCH") }
        let world = try pipe.send(request, "Page.createIsolatedWorld",
                                  ["frameId":id, "worldName":"DeskOar"], session:session)
        guard let context = world["executionContextId"] as? Int else { throw DomPipe.Failure.malformed }
        let history = op == "back" || op == "forward"
        var payload = args
        payload["expectedOrigin"] = expected
        if history { payload["op"] = "check" }
        let json = try JSONSerialization.data(withJSONObject: payload)
        let expression = "(\(domScript)\n)(\(String(decoding: json, as: UTF8.self)))"
        let write = op != "read" && !history
        let response = try pipe.send(request, "Runtime.evaluate", [
            "expression":expression, "contextId":context, "userGesture":op == "click", "awaitPromise":true, "returnByValue":true
        ], session:session, writing:write)
        guard response["exceptionDetails"] == nil,
              var state = (response["result"] as? Object)?["value"] as? Object else {
            throw NativeError("Document changed or unavailable. List tabs and read before retrying.",
                              code:write ? "UNKNOWN_OUTCOME" : "CDP_ERROR", outcome:write ? "unknown" : "failed")
        }
        guard state["ok"] as? Bool == true else {
            throw NativeError(state["message"] as? String ?? "Document unavailable.",
                              code:state["code"] as? String ?? "CDP_ERROR",
                              outcome:state["outcome"] as? String ?? "failed")
        }
        if history {
            let navigation = try pipe.send(request, "Page.getNavigationHistory", session:session)
            guard let entries = navigation["entries"] as? [Object], let index = navigation["currentIndex"] as? Int
            else { throw DomPipe.Failure.malformed }
            let next = index + (op == "back" ? -1 : 1)
            guard entries.indices.contains(index), entries.indices.contains(next), let entry = entries[next]["id"] as? Int,
                  DesktopView.origin(entries[index]["url"] as? String ?? "") == expected,
                  DesktopView.origin(entries[next]["url"] as? String ?? "") != nil else {
                throw NativeError("No HTTP(S) page in that direction.", code:"NO_HISTORY")
            }
            _ = try pipe.send(request, "Page.navigateToHistoryEntry", ["entryId":entry], session:session, writing:true)
            let until = DispatchTime.now() + .seconds(6)
            repeat {
                let now = try pipe.send(request, "Page.getNavigationHistory", session:session)
                if let items = now["entries"] as? [Object], let current = now["currentIndex"] as? Int,
                   items.indices.contains(current), items[current]["id"] as? Int == entry {
                    return ["tab":tab, "navigated":true]
                }
                usleep(50_000)
            } while DispatchTime.now() < until
            throw NativeError("Navigation not confirmed. Read the tab before retrying.",
                              code:"UNKNOWN_OUTCOME", outcome:"unknown")
        }
        state["tab"] = tab
        if op == "read" { state["outcome"] = "verified" }
        return state
    }
}

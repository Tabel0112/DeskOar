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
                return ["tabs":tabs, "outcome":"verified", "profile":pipe.profileMode, "browser":pipe.browser]
            }
            guard let tab = args["tab"] as? String, pages.contains(where: { $0["targetId"] as? String == tab }) else {
                throw NativeError("Unknown or closed tab. List tabs again.", code:"STALE_TAB")
            }
            if op == "switch" {
                _ = try pipe.send(request, "Target.activateTarget", ["targetId":tab], writing:true)
                return ["tab":tab]
            }
            let session = try attach(pipe, request, tab)
            if op == "gather" { return try gather(pipe, request, args, tab, session) }
            guard ["read","click","search","fill","select","scroll","back","forward","batch","extract","collect"].contains(op)
            else { throw NativeError("Unsupported DOM operation.", code:"INVALID_ARGUMENT") }
            return try interact(pipe, request, args, op, tab, session, pages)
        } catch is DomPipe.Failure {
            close()
            throw NativeError("Browser disconnected, timed out or returned an invalid response. Session closed.",
                              code:"CDP_ERROR", outcome:["tabs","read","extract"].contains(op) ? "failed" : "unknown")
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
        let mode = args["profile"] as? String ?? "temporary"
        if let pipe, pipe.profileMode != mode {
            throw NativeError("Omitted profile means temporary. Close the current session before changing profiles.", code:"PROFILE_MISMATCH")
        }
        var blank: String?
        if pipe == nil {
            let child = try DomPipe(browser, mode, request)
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
                if mode == "persistent" { try verifyEffectiveProfile(child, request) }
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
            if DesktopView.origin(frame["url"] as? String ?? "") != nil,
               try inspect(pipe, request, session, frame, "document.readyState !== 'loading'") as? Bool == true {
                return ["tab":tab, "opened":true, "profile":mode, "browser":browser] }
            usleep(50_000)
        } while DispatchTime.now() < until
        throw NativeError("Tab created but navigation unconfirmed. List tabs before retrying.",
                          code:"UNKNOWN_OUTCOME", outcome:"unknown")
    }

    // A managed browser may override --user-data-dir. A pre-existing Default
    // folder alone cannot establish that the running child is using it.
    private func verifyEffectiveProfile(_ pipe: DomPipe, _ request: DomRequest) throws {
        let url = pipe.browser == "edge" ? "edge://version/" : "chrome://version/"
        let probe = try pipe.send(request, "Target.createTarget", ["url":url])
        guard let tab = probe["targetId"] as? String else { throw DomPipe.Failure.malformed }
        let session = try attach(pipe, request, tab)
        let until = DispatchTime.now() + .seconds(3)
        repeat {
            let frame = try mainFrame(pipe, request, session)
            if frame["url"] as? String == url,
               let path = try inspect(pipe, request, session, frame, "document.getElementById('profile_path')?.textContent") as? String,
               path.trimmingCharacters(in:.whitespacesAndNewlines) == pipe.defaultProfile {
                _ = try pipe.send(request, "Target.closeTarget", ["targetId":tab])
                return
            }
            usleep(50_000)
        } while DispatchTime.now() < until
        throw NativeError("Browser did not confirm the dedicated profile. Check browser policy or use a temporary profile.", code:"PROFILE_UNAVAILABLE")
    }

    private func inspect(_ pipe: DomPipe, _ request: DomRequest, _ session: String, _ frame: Object,
                         _ expression: String, gesture: Bool = false, write: Bool = false) throws -> Any? {
        guard let id = frame["id"] as? String else { throw DomPipe.Failure.malformed }
        let world = try pipe.send(request, "Page.createIsolatedWorld",
                                  ["frameId":id, "worldName":"DeskOar"], session:session)
        guard let context = world["executionContextId"] as? Int else { throw DomPipe.Failure.malformed }
        let response = try pipe.send(request, "Runtime.evaluate", [
            "expression":expression, "contextId":context, "userGesture":gesture, "awaitPromise":true, "returnByValue":true
        ], session:session, writing:write)
        guard response["exceptionDetails"] == nil else { return nil }
        return (response["result"] as? Object)?["value"]
    }

    private func changed(_ frame: Object, _ prior: Object) -> Bool {
        ["loaderId","url","urlFragment"].contains { frame[$0] as? String != prior[$0] as? String }
    }

    // Only observe after dispatch. A source navigation plus a popup is ambiguous.
    private func follow(_ pipe: DomPipe, _ request: DomRequest, _ args: Object, _ source: String,
                        _ session: String, _ prior: Object, _ original: Set<String>) throws -> Object {
        func uncertain(_ code: String) -> Object {
            ["ok":true, "tab":source, "linkDispatched":true, "followed":false, "outcome":"dispatched",
             "code":code, "next":"List tabs and read the intended page. Do not repeat the click."]
        }
        guard let expected = DesktopView.origin((args["destinationOrigin"] ?? args["expectedOrigin"]) as? String ?? "", strict:true)
        else { return uncertain("ORIGIN_MISMATCH") }
        let until = DispatchTime.now() + .seconds(6)
        var candidate: String?
        do {
            repeat {
                let pages = try targets(pipe, request)
                let added = pages.filter { !original.contains($0["targetId"] as! String) }
                let moved = try changed(mainFrame(pipe, request, session), prior)
                guard added.count <= 1, added.isEmpty || (!moved && added[0]["openerId"] as? String == source) else {
                    return uncertain("AMBIGUOUS_NAVIGATION")
                }
                guard let tab = moved ? source : added.first?["targetId"] as? String else {
                    usleep(50_000)
                    continue
                }
                if let candidate, candidate != tab { return uncertain("AMBIGUOUS_NAVIGATION") }
                candidate = tab
                let dest = try attach(pipe, request, tab)
                let frame = try mainFrame(pipe, request, dest)
                let url = frame["url"] as? String ?? ""
                if url.isEmpty || url == "about:blank" { usleep(50_000); continue }
                guard frame["unreachableUrl"] == nil, DesktopView.origin(url) == expected else {
                    return uncertain("ORIGIN_MISMATCH")
                }
                if try inspect(pipe, request, dest, frame, "document.readyState !== 'loading'") as? Bool != true {
                    usleep(50_000)
                    continue
                }
                _ = try pipe.send(request, "Target.activateTarget", ["targetId":tab], writing:true)
                var input: Object = ["op":"read","expectedOrigin":expected]
                for key in ["waitFor","waitMs","limit"] { input[key] = args[key] }
                var view = try interact(pipe, request, input, "read", tab, dest)
                let fresh = try targets(pipe, request)
                let newIds = Set(fresh.compactMap { $0["targetId"] as? String }).subtracting(original)
                guard newIds == (moved ? [] : [tab]), try !changed(mainFrame(pipe, request, dest), frame),
                      try moved || !changed(mainFrame(pipe, request, session), prior) else {
                    return uncertain("AMBIGUOUS_NAVIGATION")
                }
                view["linkDispatched"] = true
                view["followed"] = true
                view["sourceTab"] = source
                view["newTab"] = !moved
                return view
            } while DispatchTime.now() < until
            return uncertain("NAVIGATION_UNCONFIRMED")
        } catch let error as NativeError { return uncertain(error.code) }
    }

    private func gather(_ pipe: DomPipe, _ request: DomRequest, _ args: Object, _ source: String,
                        _ session: String) throws -> Object {
        var input = args
        input["op"] = "resolveLinks"
        let resolved = try interact(pipe, request, input, "resolveLinks", source, session)
        guard let expected = DesktopView.origin(args["expectedOrigin"] as? String ?? "", strict:true),
              let ids = args["ids"] as? [String], let urls = resolved["urls"] as? [String],
              ids.count == urls.count, (1...8).contains(ids.count),
              urls.allSatisfy({ $0.utf8.count <= 8192 && DesktopView.origin($0) == expected })
        else { throw NativeError("Use visible links on the expected origin.", code:"ORIGIN_MISMATCH") }
        var pages = [Object]()
        var completed = 0
        var failure: String?
        var detail: Object = ["op":"extract","expectedOrigin":expected, "limit":min(25,args["limit"] as? Int ?? 25),
                              "waitMs":min(1400,args["waitMs"] as? Int ?? (args["waitFor"] == nil ? 0 : 1400))]
        for key in ["columns","waitFor"] { detail[key] = args[key] }
        for (id, url) in zip(ids,urls) {
            if DispatchTime.now() + .seconds(5) >= request.deadline { failure = "TIME_LIMIT"; break }
            var page: Object = ["id":id]
            var child: String?
            do {
                let target = try pipe.send(request, "Target.createTarget", ["url":url], writing:true)
                guard let tab = target["targetId"] as? String, tab != source else { throw DomPipe.Failure.malformed }
                child = tab
                let dest = try attach(pipe, request, tab)
                let until = DispatchTime.now() + .seconds(3)
                repeat {
                    let frame = try mainFrame(pipe, request, dest)
                    let actual = frame["url"] as? String ?? ""
                    if !actual.isEmpty && actual != "about:blank" {
                        guard frame["unreachableUrl"] == nil, DesktopView.origin(actual) == expected
                        else { throw NativeError("Unexpected origin.", code:"ORIGIN_MISMATCH") }
                        if try inspect(pipe, request, dest, frame, "document.readyState !== 'loading'") as? Bool == true {
                            let result = try interact(pipe, request, detail, "extract", tab, dest)
                            // Node IDs and snapshots belong to the disposable tab.
                            page["records"] = (result["records"] as? [Object])?.map {
                                $0.filter { $0.key == "text" || $0.key == "fields" }
                            }
                            for key in ["matched","truncated"] { page[key] = result[key] }
                            if result["matched"] as? Bool == false { page["code"] = "WAIT_TIMEOUT" }
                            break
                        }
                    }
                    usleep(50_000)
                } while DispatchTime.now() < until
                if page["records"] == nil { page["code"] = "NAVIGATION_UNCONFIRMED" }
            } catch let error as NativeError { page["code"] = error.code }
            if let child {
                do {
                    let closed = try pipe.send(request, "Target.closeTarget", ["targetId":child])
                    if closed["success"] as? Bool != true { failure = "CLEANUP_UNCONFIRMED" }
                } catch is NativeError { failure = "CLEANUP_UNCONFIRMED" }
                attached.removeValue(forKey:child)
            } else { failure = "OPEN_UNCONFIRMED" }
            pages.append(page)
            if page["code"] == nil { completed += 1 }
            if failure != nil { break }
        }
        do { _ = try pipe.send(request, "Target.activateTarget", ["targetId":source], writing:true) }
        catch is NativeError { failure = "SOURCE_UNAVAILABLE" }
        let partial = failure != nil || completed != ids.count
        var result: Object = ["ok":true,"tab":source,"pages":pages,"completed":completed,"partial":partial,
                              "outcome":partial ? "dispatched" : "verified"]
        result["stopReason"] = failure ?? (partial ? "PARTIAL" : "COMPLETED")
        if partial { result["code"] = result["stopReason"] }
        return result
    }

    private func interact(_ pipe: DomPipe, _ request: DomRequest, _ args: Object, _ op: String,
                          _ tab: String, _ session: String, _ pages: [Object] = []) throws -> Object {
        let frame = try mainFrame(pipe, request, session)
        guard let expected = DesktopView.origin(args["expectedOrigin"] as? String ?? "", strict:true),
              frame["unreachableUrl"] == nil, DesktopView.origin(frame["url"] as? String ?? "") == expected
        else { throw NativeError("Check the tab and expected origin.", code:"ORIGIN_MISMATCH") }
        let history = op == "back" || op == "forward"
        var payload = args
        payload["expectedOrigin"] = expected
        if history { payload["op"] = "check" }
        let json = try JSONSerialization.data(withJSONObject: payload)
        let expression = "(\(domScript)\n)(\(String(decoding: json, as: UTF8.self)))"
        let write = !["read","resolveLinks","extract"].contains(op) && !history
        guard var state = try inspect(pipe, request, session, frame, expression, gesture:op == "click", write:write) as? Object else {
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
        if op == "click", args["follow"] as? Bool == true, state["linkDispatched"] as? Bool == true {
            return try follow(pipe, request, args, tab, session, frame, Set(pages.compactMap { $0["targetId"] as? String }))
        }
        state["tab"] = tab
        if op == "read" { state["outcome"] = "verified" }
        return state
    }
}

import AppKit
import ApplicationServices

// Keep the legacy demo tools strict. Only desk_* accepts general desktop targets.
@MainActor enum DesktopTools {
    private static let token: Object = ["type":"string", "minLength":1, "maxLength":160]
    private static let bundle: Object = ["type":"string", "minLength":1, "maxLength":255]
    private static let point: Object = ["type":"integer", "minimum":0, "maximum":65535]
    private static let extent: Object = ["type":"integer", "minimum":1, "maximum":65535]
    private static let position = ["snapshot":token, "x":point, "y":point]
    private static let modes = ["full","read","rows","tabs"]
    private static let term: Object = ["type":"string","minLength":1,"maxLength":256]
    private static let wait: [String:Object] = ["waitFor":term, "waitMs":["type":"integer","minimum":0,"maximum":5000]]
    private static let action: Object = ["type":"string","enum":["press","focus","setValue"]]
    private static let step: Object = ["type":"object","additionalProperties":false,"required":["action","label"],
        "properties":["action":action, "label":term, "text":["type":"string","minLength":1,"maxLength":512], "waitFor":term] as [String:Object]]
    private static func observed(_ name:String, _ description:String, _ fields:[String:Object], optional:Set<String> = []) -> Tool {
        var schema = fields.merging(wait) { a,_ in a }
        schema["after"] = ["type":"string","enum":modes]
        return Tool(name, description + " Optional after returns a fresh view (full skips off-window controls). waitFor matches text/labels within waitMs. Never replay.",
                    schema, optional:optional.union(["after","waitFor","waitMs"]))
    }
    static let tools = [
        Tool("desk_apps", "List running GUI apps, bundle IDs and PIDs. Does not inspect their windows.", readOnly:true),
        Tool("desk_open_app", "Launch or activate an installed app by bundle ID. Use returned pid with desk_windows.",
             ["bundleId":bundle]),
        Tool("desk_open_url", "Open an authorized HTTP(S) URL in the default browser or a specified registered handler. Returns pid, not proof of page load.",
             ["url":["type":"string","minLength":1,"maxLength":8192], "bundleId":bundle], optional:["bundleId"]),
        Tool("desk_windows", "List one app's Accessibility windows by pid. Replaces all previous window IDs and snapshots.",
             ["pid":["type":"integer","minimum":1,"maximum":2147483647]], readOnly:true),
        observed("desk_focus", "Bring one window from desk_windows to the front and request the Chromium accessibility tree. Use even if focused when web content is missing.", ["window":token]),
        Tool("desk_inspect", "Focused window. full gives action handles, tabs native tab presses only, read unique visible text, rows groups nearby text preserving repeats. previewNodes omits handles. waitFor matches text/labels within waitMs.",
             ["window":token, "mode":["type":"string","enum":modes,"default":"full"],
              "limit":["type":"integer","minimum":1,"maximum":500,"default":180],
              "previewNodes":["type":"integer","minimum":1,"maximum":1500]].merging(wait) { a,_ in a },
             readOnly:true, optional:["mode","limit","previewNodes","waitFor","waitMs"]),
        observed("desk_search", "Search a unique focused-window form. Require expectedOrigin for web only. Supply exact expectedPrevious to replace authorized prior text. Reads back before button or explicit enter. live only sets text.",
             ["window":token,"query":term,"expectedPrevious":term,"expectedOrigin":["type":"string","minLength":1,"maxLength":1024],
              "submit":["type":"string","enum":["button","enter","live"],"default":"button"]],
             optional:["expectedOrigin","expectedPrevious","submit"]),
        Tool("desk_batch", "Perform 1–5 authorized actions on unique exact labels in the same focused window and page. setValue needs text and an empty field. Web requires a recent full snapshot. Optional step waitFor. Check completed and final view. Never replay.",
             ["window":token,"snapshot":token,"steps":["type":"array","minItems":1,"maxItems":5,"items":step]], optional:["snapshot"]),
        observed("desk_action", "Use a listed control action. setValue replaces the entire field and requires a fully shown original value and new text. Supply no text for press or focus.",
             ["snapshot":token, "id":token, "action":action,
              "text":["type":"string","maxLength":8192]], optional:["text"]),
        Tool("desk_screenshot", "PNG of the inspected window. Requires full snapshot and Screen Recording. For detail supply x,y,width,height together in window points. Scale image coordinates to logicalWidth,logicalHeight and add offsetX,offsetY.",
             ["snapshot":token,"x":point,"y":point,"width":extent,"height":extent],
             readOnly:true, optional:["x","y","width","height"]),
        observed("desk_click_at", "Use the system pointer to click at x,y in logical points from the window top left. Confirm visually before using.",
             position.merging(["button":["type":"string","enum":["left","right"],"default":"left"],
                               "count":["type":"integer","minimum":1,"maximum":2,"default":1]]) { a,_ in a },
             optional:["button","count"]),
        observed("desk_scroll", "Use the system pointer to scroll at x,y in logical points from the window top left. Positive pixels scroll down.",
             position.merging(["pixels":["type":"integer","minimum":-4096,"maximum":4096]]) { a,_ in a }),
        observed("desk_type", "Send single-line Unicode text to the focused editable input. Never enter secrets. Check postedCharacters and inspect before retrying partial input.",
             ["snapshot":token, "text":["type":"string","minLength":1,"maxLength":512]]),
        observed("desk_key", "Send one key to the focused window. Optional modifiers are cmd, shift, option, ctrl joined with +. Shortcuts and Return can change or submit data.",
             ["snapshot":token,"key":["type":"string","enum":DesktopInput.keys],
              "modifiers":["type":"string","minLength":1,"maxLength":32]], optional:["modifiers"]),
        Tool("desk_release", "Forget desktop handles and close the temporary DOM browser only.")
    ]
}

@MainActor final class Desktop {
    private var ax = DesktopAX()
    private let dom = DomSession()
    func shutdown() async { await dom.close() }

    private func describe(_ app: NSRunningApplication) -> Object {
        ["pid":Int(app.processIdentifier), "name":app.localizedName ?? "",
         "bundleId":app.bundleIdentifier ?? "", "active":app.isActive, "hidden":app.isHidden]
    }

    private func open(bundle: String?, address: String?) async throws -> Object {
        let workspace = NSWorkspace.shared
        var appURL: URL?
        if let bundle {
            guard bundle.range(of: #"^[A-Za-z0-9_-]+(?:\.[A-Za-z0-9_-]+)+$"#, options:.regularExpression) != nil,
                  let installed = workspace.urlForApplication(withBundleIdentifier: bundle),
                  Bundle(url:installed)?.bundleIdentifier == bundle
            else { throw NativeError("Use the exact bundle ID of an installed application.", code:"INVALID_ARGUMENT") }
            appURL = installed
        }
        let config = NSWorkspace.OpenConfiguration()
        config.promptsUserIfNeeded = false
        config.addsToRecentItems = false
        let launched: NSRunningApplication
        if let address {
            guard !address.contains("\\"), !address.contains(where: { $0.isWhitespace }),
                  let url = URL(string:address), let scheme = url.scheme?.lowercased(),
                  ["http","https"].contains(scheme), url.host?.isEmpty == false,
                  url.user == nil, url.password == nil
            else { throw NativeError("Provide a complete HTTP(S) URL without credentials or spaces.", code:"INVALID_ARGUMENT") }
            guard let handler = appURL ?? workspace.urlForApplication(toOpen:url),
                  workspace.urlsForApplications(toOpen:url).contains(where: {
                      $0.resolvingSymlinksInPath() == handler.resolvingSymlinksInPath()
                  }) else { throw NativeError("No matching registered browser for this URL.", code:"ACTION_UNAVAILABLE") }
            try Task.checkCancellation()
            launched = try await workspace.open([url], withApplicationAt:handler, configuration:config)
        } else if let appURL {
            try Task.checkCancellation()
            launched = try await workspace.openApplication(at:appURL, configuration:config)
        } else { throw NativeError("Missing bundle ID.", code:"INVALID_ARGUMENT") }
        return describe(launched)
    }

    func call(_ name: String, _ args: Object) async throws -> Object {
        try Task.checkCancellation()
        // The server validates all required fields and types before dispatch.
        let window = args["window"] as? String ?? ""
        let snapshot = args["snapshot"] as? String ?? ""
        let result: Object
        let observedWindow: String
        switch name {
        case "desk_dom":
            ax.invalidate()
            return try await dom.call(args)
        case "desk_apps":
            let apps = NSWorkspace.shared.runningApplications.filter {
                $0.activationPolicy == .regular && !$0.isTerminated && $0.processIdentifier > 0
            }
            return ["apps":apps.map(describe)]
        case "desk_open_app", "desk_open_url":
            ax = DesktopAX()
            return try await open(bundle:args["bundleId"] as? String, address:args["url"] as? String)
        case "desk_windows":
            ax = DesktopAX()
            return try await ax.windows(pid:(args["pid"] as! NSNumber).int32Value)
        case "desk_focus":
            ax.invalidate()
            observedWindow = window
            result = try await ax.focus(window)
        case "desk_inspect":
            ax.invalidate()
            return try await observe(window, mode:args["mode"] as? String ?? "full", args:args)
        case "desk_batch":
            return try await ax.batch(window, snapshot:args["snapshot"] as? String, steps:args["steps"] as! [Object])
        case "desk_search":
            observedWindow = window
            result = try await ax.search(window, args:args)
        case "desk_action":
            let action = args["action"] as! String
            guard (action == "setValue") == (args["text"] != nil) else {
                throw NativeError("Supply text only for setValue, including an empty string to clear.", code:"INVALID_ARGUMENT")
            }
            observedWindow = try ax.windowID(snapshot)
            result = try ax.perform(snapshot, id:args["id"] as! String, action:action, text:args["text"] as? String)
        case "desk_screenshot":
            return try await DesktopInput.call(name,args, ax:ax, snapshot:snapshot)
        case "desk_click_at","desk_scroll","desk_type","desk_key":
            defer { ax.invalidate() }
            observedWindow = try ax.windowID(snapshot)
            result = try await DesktopInput.call(name,args, ax:ax, snapshot:snapshot)
        case "desk_release":
            await shutdown()
            ax = DesktopAX()
            return ["released":true]
        default: throw NativeError("Unknown desktop tool.")
        }
        guard let mode = args["after"] as? String else { return result }
        var reply = result
        do {
            let view = try await observe(observedWindow, mode:mode, args:args, dispatched:true)
            reply["view"] = view
            reply["matched"] = view["matched"]
        } catch {
            ax.invalidate()
            reply["observationError"] = (error as? NativeError)?.code ?? (error is CancellationError ? "CANCELLED" : "READ_FAILED")
            reply["next"] = "Action already dispatched. Inspect again or relist windows. Never repeat automatically."
            if args["waitFor"] != nil { reply["matched"] = false }
        }
        return reply
    }

    private func observe(_ window:String, mode:String, args:Object, dispatched:Bool = false) async throws -> Object {
        let target = args["waitFor"] as? String
        let budget = args["waitMs"] as? Int ?? (target == nil ? (dispatched ? 60 : 0) : 1400)
        return try await DesktopView.observe(target, budget:budget, dispatched:dispatched, retry:{ self.ax.canObserveAgain(window,error:$0) }) {
            try self.ax.inspect(window, mode:mode, limit:args["limit"] as? Int ?? 180,
                                previewNodes:args["previewNodes"] as? Int, search:args["query"] == nil ? nil : args,
                                visibleOnly:dispatched && mode == "full")
        }
    }
}

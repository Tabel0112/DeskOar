import AppKit
import ApplicationServices
import Carbon.HIToolbox
import ScreenCaptureKit

@MainActor enum DesktopInput {
    typealias Target = (pid: pid_t, window: AXUIElement, frame: CGRect)

    // Shortcuts refer to physical ANSI key positions. Literal text uses Unicode events.
    private nonisolated static let codes: [String:Int] = [
        "a":kVK_ANSI_A, "b":kVK_ANSI_B, "c":kVK_ANSI_C, "d":kVK_ANSI_D,
        "e":kVK_ANSI_E, "f":kVK_ANSI_F, "g":kVK_ANSI_G, "h":kVK_ANSI_H,
        "i":kVK_ANSI_I, "j":kVK_ANSI_J, "k":kVK_ANSI_K, "l":kVK_ANSI_L,
        "m":kVK_ANSI_M, "n":kVK_ANSI_N, "o":kVK_ANSI_O, "p":kVK_ANSI_P,
        "q":kVK_ANSI_Q, "r":kVK_ANSI_R, "s":kVK_ANSI_S, "t":kVK_ANSI_T,
        "u":kVK_ANSI_U, "v":kVK_ANSI_V, "w":kVK_ANSI_W, "x":kVK_ANSI_X,
        "y":kVK_ANSI_Y, "z":kVK_ANSI_Z, "0":kVK_ANSI_0, "1":kVK_ANSI_1,
        "2":kVK_ANSI_2, "3":kVK_ANSI_3, "4":kVK_ANSI_4, "5":kVK_ANSI_5,
        "6":kVK_ANSI_6, "7":kVK_ANSI_7, "8":kVK_ANSI_8, "9":kVK_ANSI_9,
        "-":kVK_ANSI_Minus, "=":kVK_ANSI_Equal, "[":kVK_ANSI_LeftBracket,
        "]":kVK_ANSI_RightBracket, "\\":kVK_ANSI_Backslash, ";":kVK_ANSI_Semicolon,
        "'":kVK_ANSI_Quote, ",":kVK_ANSI_Comma, ".":kVK_ANSI_Period,
        "/":kVK_ANSI_Slash, "`":kVK_ANSI_Grave,
        "return":kVK_Return, "enter":kVK_Return, "tab":kVK_Tab, "space":kVK_Space,
        "escape":kVK_Escape, "delete":kVK_Delete, "backspace":kVK_Delete,
        "forwarddelete":kVK_ForwardDelete, "home":kVK_Home, "end":kVK_End,
        "pageup":kVK_PageUp, "pagedown":kVK_PageDown, "left":kVK_LeftArrow,
        "right":kVK_RightArrow, "up":kVK_UpArrow, "down":kVK_DownArrow
    ]
    nonisolated static let keys = codes.keys.sorted()

    private static func modifiers(_ value: String?) throws -> CGEventFlags {
        guard let value else { return [] }
        let names: [String:CGEventFlags] = ["cmd":.maskCommand, "ctrl":.maskControl,
                                            "option":.maskAlternate, "shift":.maskShift]
        var flags: CGEventFlags = []
        for name in value.components(separatedBy: "+") {
            guard let flag = names[name], !flags.contains(flag) else {
                throw NativeError("Join unique modifiers with + using cmd, ctrl, option or shift.", code:"INVALID_ARGUMENT")
            }
            flags.insert(flag)
        }
        return flags
    }

    private static func keyPair(_ code: Int, flags: CGEventFlags = [], text: String? = nil) throws -> [CGEvent] {
        try [true, false].map { down in
            guard let event = CGEvent(keyboardEventSource: nil, virtualKey: CGKeyCode(code), keyDown: down)
            else { throw NativeError("Could not create keyboard events.") }
            event.flags = flags
            if let text {
                let units = Array(text.utf16)
                event.keyboardSetUnicodeString(stringLength: units.count, unicodeString: units)
            }
            return event
        }
    }

    private static func mouseEvents(_ name: String, _ args: Object, at point: CGPoint) throws -> [CGEvent] {
        if name == "desk_scroll" {
            guard let pixels = args["pixels"] as? Int, pixels != 0, (-4096...4096).contains(pixels),
                  let event = CGEvent(scrollWheelEvent2Source: nil, units: .pixel, wheelCount: 1,
                                      wheel1: Int32(-pixels), wheel2: 0, wheel3: 0)
            else { throw NativeError("Expected a nonzero scroll distance within ±4096 pixels.", code:"INVALID_ARGUMENT") }
            event.location = point
            event.flags = []
            return [event]
        }
        let count = args["count"] as? Int ?? 1
        let button = args["button"] as? String ?? "left"
        guard (1...2).contains(count), ["left", "right"].contains(button)
        else { throw NativeError("Choose one or two clicks with the left or right button.", code:"INVALID_ARGUMENT") }
        let right = button == "right"
        let types: [CGEventType] = right ? [.rightMouseDown, .rightMouseUp] : [.leftMouseDown, .leftMouseUp]
        var events: [CGEvent] = []
        for index in 1...count {
            for type in types {
                guard let event = CGEvent(mouseEventSource: nil, mouseType: type,
                                          mouseCursorPosition: point, mouseButton: right ? .right : .left)
                else { throw NativeError("Could not create pointer events.") }
                event.flags = []
                event.setIntegerValueField(.mouseEventClickState, value: Int64(index))
                events.append(event)
            }
        }
        return events
    }

    @available(macOS 14.0, *)
    private static func screenshot(_ args: Object, ax:DesktopAX, snapshot:String) async throws -> Object {
        let target = try ax.context(snapshot)
        let frame = target.frame
        let bounds = CGRect(origin:.zero, size:frame.size)
        var region = bounds
        let crop = args["x"] != nil
        if crop {
            region = CGRect(x:args["x"] as! Int, y:args["y"] as! Int,
                            width:args["width"] as! Int, height:args["height"] as! Int)
            guard bounds.contains(region) else {
                throw NativeError("Crop must fit entirely inside the window in logical points.", code:"INVALID_ARGUMENT")
            }
        }
        guard CGPreflightScreenCaptureAccess() else {
            throw NativeError("Window capture needs Screen Recording permission. No prompt was requested.", code:"PERMISSION_REQUIRED")
        }
        let content = try await SCShareableContent.excludingDesktopWindows(true, onScreenWindowsOnly: true)
        let matches = content.windows.filter { candidate in
            let rect = candidate.frame
            return candidate.isOnScreen && candidate.owningApplication?.processID == target.pid
                && abs(rect.minX - frame.minX) < 1 && abs(rect.minY - frame.minY) < 1
                && abs(rect.width - frame.width) < 1 && abs(rect.height - frame.height) < 1
        }
        guard matches.count == 1, let window = matches.first else {
            throw NativeError("Cannot identify one on-screen window by process and bounds. Inspect again.", code:"STALE_WINDOW")
        }
        let filter = SCContentFilter(desktopIndependentWindow: window)
        let config = SCStreamConfiguration()
        // Capture just this window, then crop in its own pixel coordinates.
        // Preserve native detail for crops while bounding capture and PNG size.
        let native = crop ? max(1, CGFloat(filter.pointPixelScale)) : 1
        let scale = min(native, 4096 / max(frame.width, frame.height), 2048 / max(region.width, region.height))
        config.width = max(1, Int((frame.width * scale).rounded()))
        config.height = max(1, Int((frame.height * scale).rounded()))
        config.showsCursor = false
        config.ignoreShadowsSingleWindow = true
        config.ignoreGlobalClipSingleWindow = true
        if #available(macOS 14.2, *) { config.includeChildWindows = false }
        let masks = try ax.captureMasks(snapshot, region:region)
        try Task.checkCancellation()
        let captured = try await SCScreenshotManager.captureImage(contentFilter: filter, configuration: config)
        _ = try ax.captureMasks(snapshot, region:region)
        guard let image = DesktopView.image(captured, window:frame.size, region:region, masks:masks) else {
            throw NativeError("Window capture appears blank or unavailable. Check the window or crop.", code:"ACTION_UNAVAILABLE")
        }
        guard let png = NSBitmapImageRep(cgImage: image).representation(using: .png, properties: [:])
        else { throw NativeError("Could not encode the window image.") }
        return ["png":png.base64EncodedString(), "width":image.width, "height":image.height,
                "logicalWidth":region.width, "logicalHeight":region.height,
                "redactedRegions":masks.count, "offsetX":region.minX, "offsetY":region.minY]
    }

    private static func hitTest(_ point: CGPoint, in target: Target) throws -> AXUIElement {
        var hit: AXUIElement?
        let system = AXUIElementCreateSystemWide()
        let error = NativeError("Cannot confirm this point belongs to the inspected window. Check overlays and inspect again.", code:"TARGET_CHANGED")
        guard AXUIElementCopyElementAtPosition(system, Float(point.x), Float(point.y), &hit) == .success,
              let hit else { throw error }
        var element = hit
        // Browser descendants may expose their window only through a parent.
        for _ in 0..<32 {
            try Task.checkCancellation()
            if CFEqual(element, target.window) { return hit }
            var owner: CFTypeRef?
            if AXUIElementCopyAttributeValue(element, kAXWindowAttribute as CFString, &owner) == .success,
               let owner {
                if CFEqual(owner, target.window) { return hit }
                throw error
            }
            var parent: CFTypeRef?
            guard AXUIElementCopyAttributeValue(element, kAXParentAttribute as CFString, &parent) == .success,
                  let parent, CFGetTypeID(parent) == AXUIElementGetTypeID(), !CFEqual(parent, element)
            else { throw error }
            element = parent as! AXUIElement
        }
        throw error
    }

    // Chromium can first report the web area while resolving a hit in its
    // renderer. Stabilize the read before validating any control or posting.
    private static func stableHit(_ point: CGPoint, in target: Target) async throws -> AXUIElement {
        var previous = try hitTest(point, in:target)
        for _ in 0..<4 {
            try await Task.sleep(nanoseconds: 15_000_000)
            let current = try hitTest(point, in:target)
            if CFEqual(current, previous) { return current }
            previous = current
        }
        throw NativeError("The control at this point keeps changing. Inspect again.", code:"TARGET_CHANGED")
    }

    static func call(_ name: String, _ args: Object, ax: DesktopAX, snapshot: String) async throws -> Object {
        if name == "desk_screenshot" {
            guard #available(macOS 14.0, *) else { throw NativeError("Window capture requires macOS 14 or newer.", code:"ACTION_UNAVAILABLE") }
            return try await screenshot(args, ax:ax, snapshot:snapshot)
        }
        let target = try ax.context(snapshot)
        guard CGPreflightPostEventAccess() else { throw NativeError("Input requires Accessibility permission.", code:"PERMISSION_REQUIRED") }
        switch name {
        case "desk_click_at", "desk_scroll":
            guard let x = args["x"] as? Int, let y = args["y"] as? Int, x >= 0, y >= 0,
                  CGFloat(x) < target.frame.width, CGFloat(y) < target.frame.height
            else { throw NativeError("Point must lie inside the inspected window.", code:"INVALID_ARGUMENT") }
            let point = CGPoint(x: target.frame.minX + CGFloat(x), y: target.frame.minY + CGFloat(y))
            let events = try mouseEvents(name, args, at: point)
            // Let WindowServer assign the event's window and local coordinates.
            // Posting directly to the PID leaves AppKit mouse events with windowNumber 0.
            let hit = try await stableHit(point, in:target)
            try ax.verifyPoint(snapshot, at:point, hit:hit)
            _ = try ax.context(snapshot)
            guard CFEqual(try hitTest(point, in:target), hit) else {
                throw NativeError("The control at this point changed. Inspect again.", code:"TARGET_CHANGED")
            }
            try Task.checkCancellation()
            for event in events { event.post(tap:.cgSessionEventTap) }
            return [name == "desk_scroll" ? "scrollSent" : "clickSent":true]
        case "desk_key":
            guard let key = args["key"] as? String, let code = codes[key] else { throw NativeError("Unknown key.", code:"INVALID_ARGUMENT") }
            let pair = try keyPair(code, flags: modifiers(args["modifiers"] as? String))
            try ax.verifyFocus(snapshot, editable:false)
            guard !IsSecureEventInputEnabled() else { throw NativeError("Secure Input is active. No key sent.", code:"ACTION_UNAVAILABLE") }
            try Task.checkCancellation()
            for event in pair { event.postToPid(target.pid) }
            return ["keySent":true]
        case "desk_type":
            guard let text = args["text"] as? String, (1...512).contains(text.unicodeScalars.count),
                  text.rangeOfCharacter(from: .controlCharacters.union(.newlines)) == nil
            else { throw NativeError("Use 1–512 single-line Unicode scalars without controls.", code:"INVALID_ARGUMENT") }
            // Check focus for each composed character. Never cancel between
            // key-down and key-up. The OS does not acknowledge text insertion.
            var sent = 0
            do {
                for character in text {
                    if sent > 0 {
                        try await Task.sleep(nanoseconds: 2_000_000)
                        if sent.isMultiple(of: 8) { _ = try ax.context(snapshot) }
                    }
                    let pair = try keyPair(0, text: String(character))
                    try ax.verifyFocus(snapshot, editable:true)
                    guard !IsSecureEventInputEnabled() else { throw NativeError("Secure Input is active.", code:"ACTION_UNAVAILABLE") }
                    try Task.checkCancellation()
                    for event in pair { event.postToPid(target.pid) }
                    sent += 1
                }
            } catch {
                if sent == 0 { throw error }
                throw NativeError("Stopped after posting \(sent) characters. Result unknown. Inspect before further input.",
                                  code:error is CancellationError ? "CANCELLED" : "PARTIAL_INPUT",
                                  outcome:"partial", postedCharacters:sent)
            }
            return ["typeSent":true, "postedCharacters":sent]
        default: throw NativeError("Unknown desktop input tool.")
        }
    }
}

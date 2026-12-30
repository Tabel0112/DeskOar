import AppKit
import ApplicationServices

@MainActor final class DesktopAX {
    private struct Window {
        let app: NSRunningApplication
        let root, element: AXUIElement
        var pid: pid_t { app.processIdentifier }
    }

    // Replay the child indices from the original window before using a retained
    // element. An inactive tab can still answer AX requests after a tab switch.
    private struct Node {
        let element: AXUIElement
        let path: [Int]
        let web: Bool
        let clip: CGRect
    }

    private struct Control {
        let node: Node
        let role, label: String
        let frame: CGRect?
        let secure, enabled: Bool
        let actions: [String]
        let originalText: String?
        let selected: Bool?
    }

    private struct Snapshot {
        let id = UUID().uuidString
        let created = ProcessInfo.processInfo.systemUptime
        let window: Window
        let frame: CGRect
        let title, document: String?
        let focus: AXUIElement?
        let tabsOnly: Bool
        var hasProtectedControl = false
        var pages: [(node: Node, url: String?, visible: Bool)] = []
        // Coordinate input can land on an unlisted container or on controls
        // outside the result limit. Keep the inspected geometry for both.
        var layout: [AXUIElement: Control] = [:]
        var controls: [String: Control] = [:]
    }

    private var handles: [String: Window] = [:]
    private var latest: Snapshot?
    private let changed = NativeError("Window, document or control changed. Inspect the focused window again.", code:"TARGET_CHANGED")
    private let permission = NativeError("macOS Accessibility permission required.", code:"PERMISSION_REQUIRED")

    func invalidate() { latest = nil }

    func windows(pid: pid_t) async throws -> Object {
        invalidate()
        handles.removeAll()
        guard AXIsProcessTrusted() else { throw permission }
        guard pid > 0, pid != getpid(), let app = NSRunningApplication(processIdentifier: pid), !app.isTerminated
        else { throw NativeError("Choose a running external app.", code:"INVALID_ARGUMENT") }
        let root = AXUIElementCreateApplication(pid)
        AXUIElementSetMessagingTimeout(root, 1)
        // An app can register with Launch Services before it has any windows.
        var available = read(root, kAXWindowsAttribute) as? [AXUIElement]
        for _ in 0..<10 {
            if available?.isEmpty == false { break }
            try await Task.sleep(nanoseconds:120_000_000)
            guard !app.isTerminated else { throw NativeError("The app quit during launch.", code:"STALE_WINDOW") }
            available = read(root, kAXWindowsAttribute) as? [AXUIElement]
        }
        guard let items = available else {
            throw NativeError("The app did not expose its windows to Accessibility.", code:"ACTION_UNAVAILABLE")
        }
        let focused = read(root, kAXFocusedWindowAttribute)
        var rows = [Object]()
        for item in items where owned(item, pid) {
            try Task.checkCancellation()
            AXUIElementSetMessagingTimeout(item, 0.6)
            guard let frame = bounds(item) else { continue }
            let id = UUID().uuidString
            handles[id] = Window(app: app, root: root, element: item)
            rows.append(["id":id, "title":DesktopView.publicText(read(item, kAXTitleAttribute) as? String ?? ""),
                         "frame":json(frame), "focused":app.isActive && focused.map { CFEqual($0, item) } == true,
                         "minimized":read(item, kAXMinimizedAttribute) as? Bool == true])
        }
        return ["pid":pid, "windows":rows]
    }

    func focus(_ window: String) async throws -> Object {
        invalidate()
        let w = try lookup(window)
        if read(w.element, kAXMinimizedAttribute) as? Bool == true {
            try Task.checkCancellation()
            guard AXUIElementSetAttributeValue(w.element, kAXMinimizedAttribute as CFString, kCFBooleanFalse) == .success
            else { throw NativeError("Could not restore this window.", code:"ACTION_UNAVAILABLE", outcome:"unknown") }
        }
        // Chromium may initially expose only the window frame. Ask the selected
        // process to expose its renderer. Some versions return .notImplemented
        // even as the tree starts loading. Inspect the result independently.
        if let frameworks = w.app.bundleURL?.appendingPathComponent("Contents/Frameworks"),
           let names = try? FileManager.default.contentsOfDirectory(atPath:frameworks.path),
           names.contains(where: { file in
               let engines = ["Chrome","Chromium","Electron","Edge","Brave","Vivaldi","Opera","Arc"]
               return file.hasSuffix(" Framework.framework") && engines.contains(where:file.contains)
           }) {
            try Task.checkCancellation()
            AXUIElementSetAttributeValue(w.root, "AXEnhancedUserInterface" as CFString, kCFBooleanTrue)
        }
        try Task.checkCancellation()
        w.app.activate(options: [])
        try Task.checkCancellation()
        AXUIElementPerformAction(w.element, kAXRaiseAction as CFString)
        for _ in 0..<20 {
            try await Task.sleep(nanoseconds: 60_000_000)
            if isFront(w), let frame = bounds(w.element) {
                return ["pid":w.pid, "window":window, "focused":true, "frame":json(frame),
                        "title":DesktopView.publicText(read(w.element, kAXTitleAttribute) as? String ?? "")]
            }
        }
        throw NativeError("Could not verify focus. Bring this window to the front and inspect again.", code:"FOCUS_CHANGED", outcome:"unknown")
    }

    private func lookup(_ id: String) throws -> Window {
        guard AXIsProcessTrusted() else { throw permission }
        guard let w = handles[id], !w.app.isTerminated, owned(w.element, w.pid),
              let windows = read(w.root, kAXWindowsAttribute) as? [AXUIElement],
              windows.contains(where: { CFEqual($0, w.element) }) else {
            throw NativeError("Unknown or expired window. List this app’s windows again.", code:"STALE_WINDOW")
        }
        return w
    }

    private func isFront(_ w: Window) -> Bool {
        guard AXIsProcessTrusted(), !w.app.isTerminated, w.app.isActive,
              NSWorkspace.shared.frontmostApplication?.processIdentifier == w.pid,
              let current = read(w.root, kAXFocusedWindowAttribute), CFEqual(current, w.element),
              read(w.element, kAXMinimizedAttribute) as? Bool != true else { return false }
        return true
    }

    func inspect(_ window: String, mode: String, limit: Int, previewNodes: Int?) throws -> Object {
        let reading = mode == "read", tabs = mode == "tabs"
        let preview = previewNodes != nil || reading
        let started = ProcessInfo.processInfo.systemUptime
        invalidate()
        let w = try lookup(window)
        guard isFront(w), let frame = bounds(w.element) else {
            throw NativeError("Focus the chosen window before inspecting it.", code:"FOCUS_CHANGED")
        }
        var state = Snapshot(window:w, frame:frame, title:read(w.element, kAXTitleAttribute) as? String,
                             document:address(w.element, kAXDocumentAttribute), focus:preview ? nil : focusedElement(w),
                             tabsOnly:tabs)
        var queue = [Node(element:w.element, path:[], web:false, clip:frame)]
        var lines = [DesktopView.Line]()
        var seen = Set<AXUIElement>()
        var index = 0, truncated = false
        var rows = [(rank:Int, row:Object, control:Control)]()
        let maxNodes = previewNodes ?? 1500
        while index < queue.count {
            try Task.checkCancellation()
            if ProcessInfo.processInfo.systemUptime - state.created > 5 { truncated = true; break }
            let node = queue[index], element = node.element
            index += 1
            guard seen.insert(element).inserted, owned(element, w.pid) else { continue }
            AXUIElementSetMessagingTimeout(element, 0.4)
            guard let info = attributes(element), let role = info[kAXRoleAttribute] as? String else { continue }
            let secure = protected(info)
            if secure { state.hasProtectedControl = true }
            let web = node.web || role == "AXWebArea"
            let rect = rectFrom(info)
            if role == "AXWebArea" && !node.web {
                let visible = rect?.intersects(node.clip) == true && info["AXHidden"] as? Bool != true
                state.pages.append((node, address(element, kAXURLAttribute), visible))
            }
            // Browser chrome is outside the web subtree. Never treat an
            // in-page ARIA tab (or its close button) as a browser tab.
            if tabs && web { continue }
            let clip = (role == "AXWebArea" || role == kAXScrollAreaRole)
                ? node.clip.intersection(rect ?? node.clip) : node.clip
            // Editors may expose their value again as a static child.
            if reading && (clip.isEmpty || isTextInput(role) || info["AXHidden"] as? Bool == true) { continue }
            if !secure {
                let room = min(300, maxNodes - queue.count)
                let children = childSlice(element, start:0, count:room + 1)
                if children.count > room { truncated = true }
                for (offset, child) in children.prefix(room).enumerated() {
                    queue.append(Node(element:child, path:node.path + [offset], web:web, clip:clip))
                }
            }
            guard !node.path.isEmpty else { continue }
            let focused = info[kAXFocusedAttribute] as? Bool == true
            let enabled = info[kAXEnabledAttribute] as? Bool != false
            if reading {
                guard !secure, let rect, rect.intersects(clip),
                      let text = visibleText(element, role:role, info:info) else { continue }
                lines.append((web, rect, text))
                continue
            }
            if tabs && (secure || info["AXHidden"] as? Bool == true || !isTab(node, role:role, info:info)) { continue }
            let label = secure ? "[secure]" : name(info)
            var actions = preview || secure || !enabled ? [] : supported(element, role)
            if tabs { actions = actions.filter { $0 == "press" } }
            let value = secure ? nil : read(element, kAXValueAttribute)
            var originalText: String?
            var row: Object = ["role":role, "label":String(DesktopView.publicText(label).unicodeScalars.prefix(240)), "enabled":enabled,
                               "focused":focused, "secure":secure]
            if let rect { row["frame"] = json(rect.offsetBy(dx:-frame.minX, dy:-frame.minY)) }
            let selected = tabs ? tabSelection(element, value) : nil
            if let selected { row["selected"] = selected }
            if let value {
                if let s = value as? String, !tabs {
                    let location = !web && ["address and search bar", "smart search field", "address bar", "location bar"]
                        .contains(label.lowercased())
                    let shown = DesktopView.publicText(s, addressBar:location)
                    let displayed = String(shown.unicodeScalars.prefix(512))
                    row["value"] = displayed
                    if shown.unicodeScalars.prefix(513).count > 512 { row["valueTruncated"] = true }
                    if !shown.utf8.elementsEqual(s.utf8) { row["valueRedacted"] = true }
                    // A whole-field replacement requires the caller to have seen
                    // exactly the bytes that will be checked again at dispatch.
                    if actions.contains("setValue"), displayed.utf8.elementsEqual(s.utf8) { originalText = s }
                }
                if let n = value as? NSNumber, n.doubleValue.isFinite { row["value"] = n }
            }
            if originalText == nil { actions.removeAll { $0 == "setValue" } }
            if !preview { row["actions"] = actions }
            let control = Control(node:node, role:role, label:label, frame:rect, secure:secure,
                                  enabled:enabled, actions:actions, originalText:originalText, selected:selected)
            if !preview && !tabs && rect?.intersects(frame) == true { state.layout[element] = control }
            if role != kAXScrollAreaRole && !focused && actions.isEmpty && label.isEmpty && row["value"] == nil { continue }
            // Prefer visible web content over browser chrome. Keep BFS order within each rank.
            // Missing geometry is common for virtualized controls. It must
            // not push a visible result label past a small output limit.
            let visibility = rect.map { $0.intersects(frame) ? 0 : 12 } ?? 8
            let rank = tabs ? 0 : (focused ? -1 : visibility + (web ? 0 : 4)
                + (actions.isEmpty ? 1 : 0))
            rows.append((rank, row, control))
        }
        var controls = [Object]()
        for item in rows.sorted(by: { $0.rank < $1.rank }).prefix(max(0, limit)) {
            if preview { controls.append(item.row); continue }
            let id = UUID().uuidString
            var row = item.row
            row["id"] = id
            controls.append(row)
            if !item.control.actions.isEmpty { state.controls[id] = item.control }
        }
        try Task.checkCancellation()
        _ = try validate(state)
        // A bounded preview cannot establish full context for a mutation.
        // Never issue a handle for it or leave a previous snapshot usable.
        if !preview { latest = state }
        let identity = DesktopView.identity(state.pages.filter { $0.visible }.map { $0.url })
        var result: Object = ["pid":w.pid, "window":window, "mode":mode, "title":DesktopView.publicText(state.title ?? ""),
                              "frame":json(frame), "controls":controls, "truncated":truncated || rows.count > controls.count,
                              "traversalTruncated":truncated, "visitedNodes":seen.count, "elapsedMs":(ProcessInfo.processInfo.systemUptime - started) * 1000,
                              "pageIdentity":identity.status]
        if preview { result["preview"] = true }
        else { result["snapshot"] = state.id }
        if reading {
            let compact = DesktopView.compact(lines, webOnly:state.pages.contains { $0.visible }, limit:limit)
            if compact.truncated { result["truncated"] = true }
            result.removeValue(forKey:"controls")
            result["text"] = compact.text
        }
        if let url = identity.url { result["url"] = url }
        return result
    }

    private func current(_ id: String) throws -> Snapshot {
        guard let s = latest, s.id == id, ProcessInfo.processInfo.systemUptime - s.created < 120 else {
            throw NativeError("Unknown or expired snapshot. Inspect again.", code:"STALE_SNAPSHOT")
        }
        return s
    }

    func context(_ snapshot: String) throws -> (pid:pid_t, window:AXUIElement, frame:CGRect) {
        try Task.checkCancellation()
        let s = try current(snapshot)
        guard !s.tabsOnly else {
            throw NativeError("A tabs snapshot permits only listed tab presses. Inspect in full mode.", code:"ACTION_UNAVAILABLE")
        }
        return try validate(s)
    }

    func captureContext(_ snapshot: String) throws -> (pid:pid_t, window:AXUIElement, frame:CGRect) {
        let target = try context(snapshot)
        let state = try current(snapshot)
        let focusProtected = focusedElement(state.window).flatMap { attributes($0) }.map { protected($0) } ?? false
        guard !state.hasProtectedControl, !focusProtected else {
            throw NativeError("Cannot capture a window with a detected protected field.", code:"ACTION_UNAVAILABLE")
        }
        return target
    }

    private func validate(_ s: Snapshot) throws -> (pid:pid_t, window:AXUIElement, frame:CGRect) {
        let w = s.window
        guard AXIsProcessTrusted() else { invalidate(); throw permission }
        for page in s.pages {
            guard try matches(page.node, in:w), address(page.node.element, kAXURLAttribute) == page.url
            else { invalidate(); throw changed }
        }
        guard address(w.element, kAXDocumentAttribute) == s.document,
              read(w.element, kAXTitleAttribute) as? String == s.title, bounds(w.element) == s.frame,
              isFront(w) else {
            invalidate()
            throw NativeError("Window or document changed. Inspect the focused window again.", code:"STALE_WINDOW")
        }
        return (w.pid, w.element, s.frame)
    }

    func verifyFocus(_ snapshot: String, editable: Bool) throws {
        try Task.checkCancellation()
        let s = try current(snapshot)
        guard let old = s.focus, let now = focusedElement(s.window), CFEqual(old, now),
              let info = attributes(now), let role = info[kAXRoleAttribute] as? String,
              !protected(info), info[kAXEnabledAttribute] as? Bool != false,
              isFront(s.window) else {
            invalidate()
            throw NativeError("Input focus changed, is protected or could not be verified. Inspect again.", code:"FOCUS_CHANGED")
        }
        if editable && !isEditable(now, role) {
            invalidate()
            throw NativeError("Cannot verify an editable text input at the current focus.", code:"ACTION_UNAVAILABLE")
        }
    }

    // Only the immediate tab group can identify otherwise generic radio
    // buttons. Never infer tab membership from a distant ancestor.
    private func isTab(_ node: Node, role: String, info: Object) -> Bool {
        let subrole = info[kAXSubroleAttribute] as? String
        guard role == "AXTab" || subrole == "AXTabButton" || role == kAXRadioButtonRole else { return false }
        var parentRole: String?, listed: Bool?
        if let raw = read(node.element, kAXParentAttribute), CFGetTypeID(raw) == AXUIElementGetTypeID() {
            let parent = raw as! AXUIElement
            parentRole = read(parent, kAXRoleAttribute) as? String
            if parentRole == kAXTabGroupRole, let members = read(parent, kAXTabsAttribute) as? [AXUIElement] {
                listed = members.contains { CFEqual($0, node.element) }
            }
        }
        return DesktopView.isTab(role:role, subrole:subrole, parentRole:parentRole, listed:listed, web:node.web)
    }

    private func tabSelection(_ element: AXUIElement, _ value: CFTypeRef?) -> Bool? {
        (read(element, kAXSelectedAttribute) as? Bool) ?? (value as? NSNumber)?.boolValue
    }

    private func unchanged(_ c: Control, in w: Window) throws -> Bool {
        guard try matches(c.node, in:w), let info = attributes(c.node.element) else { return false }
        return info[kAXRoleAttribute] as? String == c.role && protected(info) == c.secure
            && (c.secure || name(info) == c.label) && rectFrom(info) == c.frame
            && (info[kAXEnabledAttribute] as? Bool != false) == c.enabled
    }

    // Chromium may flatten button text out of AXChildren yet hit-test that
    // exact text. Resolve only this direct, matching leaf, never an arbitrary
    // ancestor or a different interactive descendant.
    private func hitControl(_ hit: AXUIElement, in s: Snapshot, at point: CGPoint) -> Control? {
        if let c = s.layout[hit] { return c }
        guard owned(hit, s.window.pid), let info = attributes(hit), !protected(info),
              info[kAXRoleAttribute] as? String == kAXStaticTextRole,
              let rect = rectFrom(info), rect.contains(point),
              let raw = read(hit, kAXParentAttribute), CFGetTypeID(raw) == AXUIElementGetTypeID(),
              let button = s.layout[raw as! AXUIElement], button.node.web, button.role == kAXButtonRole,
              button.actions.contains("press"), !button.label.isEmpty,
              let text = read(hit, kAXValueAttribute) as? String, text == button.label
        else { return nil }
        return button
    }

    func verifyPoint(_ snapshot: String, at point: CGPoint, hit: AXUIElement) throws {
        let s = try current(snapshot)
        // Check both directions. A button can move under the pointer, or move
        // away and leave an unchanged background as the new hit.
        guard let currentHit = hitControl(hit, in:s, at:point), currentHit.frame?.contains(point) == true,
              !currentHit.secure, currentHit.enabled, try unchanged(currentHit, in:s.window) else { invalidate(); throw changed }
        for c in s.layout.values where !CFEqual(c.node.element, currentHit.node.element) && c.frame?.contains(point) == true {
            guard !c.secure, try unchanged(c, in:s.window) else { invalidate(); throw changed }
        }
    }

    func perform(_ snapshot: String, id: String, action: String, text: String?) throws -> Object {
        let s = try current(snapshot)
        guard let c = s.controls[id], c.actions.contains(action), (action == "setValue") == (text != nil)
        else { throw NativeError("Choose a listed action for this control. Supply text only for setValue.", code:"ACTION_UNAVAILABLE") }
        let element = c.node.element
        defer { invalidate() }
        guard !c.secure, c.enabled, try unchanged(c, in:s.window), supported(element, c.role).contains(action)
        else { throw changed }
        _ = try validate(s)
        if s.tabsOnly {
            guard let info = attributes(element), !protected(info), info["AXHidden"] as? Bool != true,
                  info[kAXRoleAttribute] as? String == c.role, isTab(c.node, role:c.role, info:info),
                  tabSelection(element, read(element, kAXValueAttribute)) == c.selected else { throw changed }
        }
        if action == "setValue" {
            guard let original = c.originalText, let now = read(element, kAXValueAttribute) as? String,
                  now.utf8.elementsEqual(original.utf8) else {
                throw NativeError("Field changed after inspection. Inspect again before replacing text.", code:"FIELD_CHANGED")
            }
        }
        try Task.checkCancellation()
        let result: AXError
        switch action {
        case "press": result = AXUIElementPerformAction(element, kAXPressAction as CFString)
        case "focus": result = AXUIElementSetAttributeValue(element, kAXFocusedAttribute as CFString, kCFBooleanTrue)
        case "setValue": result = AXUIElementSetAttributeValue(element, kAXValueAttribute as CFString, (text ?? "") as CFString)
        default: throw NativeError("Unsupported action.", code:"ACTION_UNAVAILABLE")
        }
        guard result == .success else {
            throw NativeError("App did not confirm the action. Inspect before retrying.", outcome:"unknown")
        }
        return ["id":id, "action":action, "accepted":true]
    }

    private func matches(_ node: Node, in w: Window) throws -> Bool {
        var cursor = w.element
        for index in node.path {
            try Task.checkCancellation()
            guard let child = childSlice(cursor, start:index, count:1).first, owned(child, w.pid) else { return false }
            AXUIElementSetMessagingTimeout(child, 0.4)
            cursor = child
        }
        return CFEqual(cursor, node.element)
    }

    private func focusedElement(_ w: Window) -> AXUIElement? {
        guard let raw = read(w.root, kAXFocusedUIElementAttribute), CFGetTypeID(raw) == AXUIElementGetTypeID() else { return nil }
        let element = raw as! AXUIElement
        guard owned(element, w.pid) else { return nil }
        AXUIElementSetMessagingTimeout(element, 0.4)
        if let window = read(element, kAXWindowAttribute), !CFEqual(window, w.element) { return nil }
        return element
    }

    private func writable(_ element: AXUIElement, _ key: String) -> Bool {
        var flag = DarwinBoolean(false)
        return AXUIElementIsAttributeSettable(element, key as CFString, &flag) == .success && flag.boolValue
    }

    private func isTextInput(_ role: String) -> Bool {
        ["AXTextField", "AXTextArea", "AXComboBox", "AXSearchField"].contains(role)
    }

    private func isEditable(_ element: AXUIElement, _ role: String) -> Bool {
        isTextInput(role) && writable(element, kAXValueAttribute)
    }

    private func supported(_ element: AXUIElement, _ role: String) -> [String] {
        var actions = [String](), names: CFArray?
        if AXUIElementCopyActionNames(element, &names) == .success,
           (names as? [String])?.contains(kAXPressAction) == true { actions.append("press") }
        if writable(element, kAXFocusedAttribute) { actions.append("focus") }
        if isEditable(element, role) { actions.append("setValue") }
        return actions
    }

    private func childSlice(_ element: AXUIElement, start: Int, count: Int) -> [AXUIElement] {
        var raw: CFArray?
        guard AXUIElementCopyAttributeValues(element, kAXChildrenAttribute as CFString, start, count, &raw) == .success
        else { return [] }
        return raw as? [AXUIElement] ?? []
    }

    private func owned(_ element: AXUIElement, _ pid: pid_t) -> Bool {
        var actual: pid_t = 0
        return AXUIElementGetPid(element, &actual) == .success && actual == pid
    }

    private func read(_ element: AXUIElement, _ key: String) -> CFTypeRef? {
        var value: CFTypeRef?
        return AXUIElementCopyAttributeValue(element, key as CFString, &value) == .success ? value : nil
    }

    private func address(_ element: AXUIElement, _ key: String) -> String? {
        let raw = read(element, key)
        return (raw as? URL)?.absoluteString ?? raw as? String
    }

    // Batch metadata for large web trees. Request AXValue separately only after
    // checking the secure field flags. Unsupported attributes return AX errors.
    private func attributes(_ element: AXUIElement) -> Object? {
        let keys = [kAXRoleAttribute, kAXSubroleAttribute, "AXProtectedContent", "AXDOMInputType",
                    kAXTitleAttribute, kAXDescriptionAttribute, kAXPlaceholderValueAttribute, kAXIdentifierAttribute,
                    kAXEnabledAttribute, kAXFocusedAttribute, kAXPositionAttribute, kAXSizeAttribute, "AXHidden"]
        var values: CFArray?
        guard AXUIElementCopyMultipleAttributeValues(element, keys as CFArray, [], &values) == .success,
              let raw = values as? [Any], raw.count == keys.count else { return nil }
        return Dictionary(uniqueKeysWithValues:zip(keys, raw))
    }

    private func protected(_ info: Object) -> Bool {
        info[kAXSubroleAttribute] as? String == kAXSecureTextFieldSubrole ||
        info[kAXRoleAttribute] as? String == kAXSecureTextFieldSubrole ||
        info["AXProtectedContent"] as? Bool == true || (info["AXDOMInputType"] as? String)?.lowercased() == "password"
    }

    private func name(_ info: Object) -> String {
        [kAXTitleAttribute, kAXDescriptionAttribute, kAXPlaceholderValueAttribute, kAXIdentifierAttribute]
            .lazy.compactMap { info[$0] as? String }.first { !$0.isEmpty } ?? ""
    }

    // Only static labels can contribute AXValue. Input values, identifiers,
    // placeholders and container descriptions are deliberately excluded.
    private func visibleText(_ element: AXUIElement, role: String, info: Object) -> String? {
        let raw: String?
        switch role {
        case kAXStaticTextRole:
            raw = read(element, kAXValueAttribute) as? String ?? info[kAXTitleAttribute] as? String
        case kAXButtonRole, kAXCheckBoxRole, kAXRadioButtonRole, "AXLink", "AXHeading", "AXImage":
            raw = info[kAXTitleAttribute] as? String ?? info[kAXDescriptionAttribute] as? String
        default: return nil
        }
        guard let raw else { return nil }
        return DesktopView.cleanLine(raw)
    }

    private func bounds(_ element: AXUIElement) -> CGRect? {
        guard let p = read(element, kAXPositionAttribute), let s = read(element, kAXSizeAttribute) else { return nil }
        return rectFrom([kAXPositionAttribute:p, kAXSizeAttribute:s])
    }

    private func rectFrom(_ info: Object) -> CGRect? {
        guard let p = info[kAXPositionAttribute], CFGetTypeID(p as CFTypeRef) == AXValueGetTypeID(),
              let s = info[kAXSizeAttribute], CFGetTypeID(s as CFTypeRef) == AXValueGetTypeID() else { return nil }
        var point = CGPoint.zero, size = CGSize.zero
        guard AXValueGetValue(p as! AXValue, .cgPoint, &point), AXValueGetValue(s as! AXValue, .cgSize, &size),
              point.x.isFinite, point.y.isFinite, size.width.isFinite, size.height.isFinite,
              size.width > 0, size.height > 0 else { return nil }
        return CGRect(origin:point, size:size)
    }

    private func json(_ r: CGRect) -> Object {
        ["x":r.minX, "y":r.minY, "width":r.width, "height":r.height]
    }
}

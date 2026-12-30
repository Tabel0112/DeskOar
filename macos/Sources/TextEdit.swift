import AppKit
import ApplicationServices

// One explicit binding. Never search other windows for a replacement document.
final class TextEditSession {
    private struct Draft {
        let app: NSRunningApplication
        let window: AXUIElement
        let editor: AXUIElement
        let area: AXUIElement
        var text: String
    }
    private var bound: Draft?
    private let changed = NativeError("Cannot verify the original unsaved TextEdit draft. Binding cleared.")
    private let unavailable = NativeError("Focus a new, blank, unsaved TextEdit document with no dialog open.")

    var isBound: Bool { (try? current()) != nil }

    func bind() throws -> [String: Any] {
        bound = nil
        let draft = try verify(previous: nil)
        bound = draft
        return snapshot(draft)
    }

    func inspect() throws -> [String: Any] { snapshot(try current()) }

    func replace(with text: String) throws -> [String: Any] {
        var draft = try current()
        guard !draft.text.utf8.elementsEqual(text.utf8) else { return snapshot(draft) }
        // AX has no atomic compare-and-set. Read immediately before the write,
        // then verify the actual result; never retry a failed or ambiguous write.
        try write(text as CFString, to: draft.editor)
        draft.text = text
        bound = draft
        return try inspect()
    }

    func scroll(by pixels: Double) throws -> [String: Any] {
        let draft = try current()
        guard let (bar, fraction) = scrollbar(draft),
              let viewHeight = height(draft.area), let textHeight = height(draft.editor),
              textHeight > viewHeight else {
            throw NativeError("No usable vertical scrollbar. The draft may fit in its window.")
        }
        let next = max(0, min(1, fraction + pixels / (textHeight - viewHeight)))
        try write(NSNumber(value: next), to: bar)
        let result = try inspect()
        guard let actual = result["scrollFraction"] as? Double, abs(actual - next) <= 0.01 else {
            throw NativeError("TextEdit did not confirm the requested scroll position. Inspect before retrying.")
        }
        return result
    }

    private func current() throws -> Draft {
        guard let bound else { throw NativeError("Use bind_textedit on a new blank TextEdit document first.") }
        do { return try verify(previous: bound) }
        catch {
            self.bound = nil
            throw error
        }
    }

    private func verify(previous: Draft?) throws -> Draft {
        guard AXIsProcessTrusted() else { throw NativeError("TextEdit requires Accessibility permission.") }
        func same(_ key: KeyPath<Draft, AXUIElement>, _ element: AXUIElement) -> Bool {
            guard let previous else { return true }
            return CFEqual(previous[keyPath: key], element)
        }
        let failure = previous == nil ? unavailable : changed
        let apps = NSRunningApplication.runningApplications(withBundleIdentifier: "com.apple.TextEdit")
            .filter { !$0.isTerminated && $0.bundleURL?.standardizedFileURL.path == "/System/Applications/TextEdit.app" }
        guard apps.count == 1, let app = apps.first,
              previous == nil || previous?.app == app else { throw failure }
        let pid = app.processIdentifier
        let root = AXUIElementCreateApplication(pid)
        AXUIElementSetMessagingTimeout(root, 1)
        guard let window = element(root, kAXMainWindowAttribute, pid),
              same(\.window, window),
              let focused = element(root, kAXFocusedWindowAttribute, pid), CFEqual(focused, window),
              read(window, kAXRoleAttribute) as? String == kAXWindowRole,
              read(window, kAXSubroleAttribute) as? String == kAXStandardWindowSubrole,
              read(window, kAXMinimizedAttribute) as? Bool == false,
              let children = read(window, kAXChildrenAttribute) as? [AXUIElement],
              try absent(window, kAXDocumentAttribute), try absent(window, kAXURLAttribute),
              try absent(window, kAXProxyAttribute) else { throw failure }
        for child in children {
            guard let role = read(child, kAXRoleAttribute) as? String, role != kAXSheetRole else { throw failure }
        }
        if previous == nil {
            // Secondary check for untitled documents where AXDocument is unsupported.
            let title = read(window, kAXTitleAttribute) as? String ?? ""
            guard title.range(of: #"^(Untitled|未命名|无标题|無標題|未命名文稿|无标题文稿)(\s*\d+)?$"#,
                              options: .regularExpression) != nil else { throw failure }
            if let edited = try optional(window, kAXEditedAttribute) {
                guard edited as? Bool == false else { throw failure }
            }
        }
        // A find field, sheet or toolbar is never a valid editor. Require the
        // actual text area in this window's scroll view, with writable AXValue.
        guard let editor = element(root, kAXFocusedUIElementAttribute, pid),
              same(\.editor, editor),
              read(editor, kAXRoleAttribute) as? String == kAXTextAreaRole,
              let top = element(editor, kAXTopLevelUIElementAttribute, pid), CFEqual(top, window),
              let area = element(editor, kAXParentAttribute, pid),
              same(\.area, area),
              read(area, kAXRoleAttribute) as? String == kAXScrollAreaRole,
              writable(editor) else { throw failure }
        let expected = previous?.text ?? ""
        guard read(editor, kAXNumberOfCharactersAttribute) as? Int == expected.utf16.count,
              let actual = read(editor, kAXValueAttribute) as? String,
              actual.utf8.elementsEqual(expected.utf8) else { throw failure }
        return Draft(app: app, window: window, editor: editor, area: area, text: actual)
    }

    private func snapshot(_ draft: Draft) -> [String: Any] {
        var result: [String: Any] = ["target": "textedit", "text": draft.text]
        if let (_, fraction) = scrollbar(draft) { result["scrollFraction"] = fraction }
        return result
    }

    private func scrollbar(_ draft: Draft) -> (AXUIElement, Double)? {
        let pid = draft.app.processIdentifier
        guard let bar = element(draft.area, kAXVerticalScrollBarAttribute, pid),
              read(bar, kAXRoleAttribute) as? String == kAXScrollBarRole,
              let parent = element(bar, kAXParentAttribute, pid), CFEqual(parent, draft.area),
              let value = read(bar, kAXValueAttribute) as? NSNumber,
              (0...1).contains(value.doubleValue) else { return nil }
        return (bar, value.doubleValue)
    }

    private func height(_ element: AXUIElement) -> Double? {
        var size = CGSize.zero
        guard let value = read(element, kAXSizeAttribute), CFGetTypeID(value) == AXValueGetTypeID(),
              AXValueGetValue(value as! AXValue, .cgSize, &size), size.height.isFinite, size.height > 0 else { return nil }
        return size.height
    }

    private func writable(_ element: AXUIElement) -> Bool {
        var settable = DarwinBoolean(false)
        return AXUIElementIsAttributeSettable(element, kAXValueAttribute as CFString, &settable) == .success
            && settable.boolValue
    }

    private func write(_ value: CFTypeRef, to element: AXUIElement) throws {
        guard writable(element) else { throw NativeError("This TextEdit control is read-only.") }
        guard AXUIElementSetAttributeValue(element, kAXValueAttribute as CFString, value) == .success else {
            bound = nil
            throw NativeError("TextEdit did not confirm the action. Binding cleared. Check the draft manually.")
        }
    }

    private func element(_ parent: AXUIElement, _ key: String, _ pid: pid_t) -> AXUIElement? {
        guard let raw = read(parent, key), CFGetTypeID(raw) == AXUIElementGetTypeID() else { return nil }
        let child = raw as! AXUIElement
        var owner: pid_t = 0
        guard AXUIElementGetPid(child, &owner) == .success, owner == pid else { return nil }
        return child
    }

    // Optional metadata must distinguish legitimate absence from an AX timeout.
    private func optional(_ element: AXUIElement, _ key: String) throws -> CFTypeRef? {
        var value: CFTypeRef?
        switch AXUIElementCopyAttributeValue(element, key as CFString, &value) {
        case .success:
            guard let value else { throw changed }
            return value
        case .noValue, .attributeUnsupported: return nil
        default: throw changed
        }
    }

    private func absent(_ element: AXUIElement, _ key: String) throws -> Bool {
        guard let value = try optional(element, key) else { return true }
        return value as? String == ""
    }

    private func read(_ element: AXUIElement, _ key: String) -> CFTypeRef? {
        try? optional(element, key)
    }
}

import AppKit
import ApplicationServices

struct NativeError: LocalizedError {
    let errorDescription: String?
    let code, outcome: String
    let postedCharacters: Int?
    init(_ message: String, code: String = "EXECUTION_FAILED", outcome: String = "failed",
         postedCharacters: Int? = nil) {
        errorDescription = message
        self.code = code
        self.outcome = outcome
        self.postedCharacters = postedCharacters
    }
}

private func frameJSON(_ r: CGRect) -> [String: Double] {
    ["x": r.minX, "y": r.minY, "width": r.width, "height": r.height]
}

final class Native {
    private var demo: Demo?
    private let calculator = Calculator()
    private let textEdit = TextEditSession()

    func call(_ name: String, _ args: [String: Any]) throws -> [String: Any] {
        precondition(Thread.isMainThread)
        switch name {
        case "status":
            return ["accessibilityTrusted": AXIsProcessTrusted(),
                    "demoOpen": demo?.window.isVisible == true,
                    "textEditBound": textEdit.isBound,
                    "calculatorRunning": calculator.app != nil]
        case "list_windows":
            var windows: [[String: String]] = []
            if let demo, demo.window.isVisible {
                windows.append(["target": "demo", "title": demo.window.title])
            }
            if let window = try? calculator.window() {
                windows.append(["target": "calculator", "title": calculator.title(window)])
            }
            if textEdit.isBound {
                windows.append(["target": "textedit", "title": "TextEdit (bound draft)"])
            }
            return ["windows": windows, "accessibilityTrusted": AXIsProcessTrusted()]
        case "open_demo":
            if demo?.window.isVisible != true { demo = Demo() }
            demo?.window.makeKeyAndOrderFront(nil)
            return try visibleDemo().inspect()
        case "open_calculator":
            return try calculator.open()
        case "bind_textedit":
            return try textEdit.bind()
        case "inspect", "click":
            let id = args["id"] as? String
            if name == "click", id?.isEmpty != false { throw NativeError("A control id is required.") }
            switch args["target"] as? String {
            case "textedit" where name == "inspect":
                return try textEdit.inspect()
            case "calculator":
                if name == "click", let id { return try calculator.press(id) }
                return try calculator.inspect()
            case "demo":
                let panel = try visibleDemo()
                if name == "click" {
                    guard id == "apply" else { throw NativeError("Only the apply button can be pressed in the demo.") }
                    panel.apply.performClick(nil)
                }
                return panel.inspect()
            default: throw NativeError("Unsupported target for this action.")
            }
        case "type_text":
            guard let text = args["text"] as? String else { throw NativeError("Text is required.") }
            if try targetsTextEdit(args) { return try textEdit.replace(with: text) }
            let panel = try visibleDemo()
            panel.window.makeFirstResponder(nil)
            panel.input.stringValue = text
            return panel.inspect()
        case "drag":
            let fraction = try number("fraction", args)
            guard (0...1).contains(fraction) else { throw NativeError("Fraction must be between 0 and 1.") }
            let panel = try visibleDemo()
            panel.slider.doubleValue = fraction
            panel.updateSlider()
            return panel.inspect()
        case "scroll":
            let pixels = try number("pixels", args)
            if try targetsTextEdit(args) { return try textEdit.scroll(by: pixels) }
            let panel = try visibleDemo()
            panel.scroll(by: pixels)
            return panel.inspect()
        case "screenshot":
            return try visibleDemo().screenshot()
        default: throw NativeError("Unknown tool.")
        }
    }

    private func targetsTextEdit(_ args: [String: Any]) throws -> Bool {
        guard let target = args["target"] else { return false }
        switch target as? String {
        case "textedit": return true
        case "demo": return false
        default: throw NativeError("Choose demo or textedit.")
        }
    }

    private func number(_ key: String, _ args: [String: Any]) throws -> Double {
        guard let n = args[key] as? NSNumber, CFGetTypeID(n) != CFBooleanGetTypeID(),
              n.doubleValue.isFinite else { throw NativeError("Expected a finite number for \(key).") }
        return n.doubleValue
    }

    private func visibleDemo() throws -> Demo {
        guard let demo, demo.window.isVisible else { throw NativeError("Open the demo first.") }
        return demo
    }
}

private final class TopDownView: NSView {
    override var isFlipped: Bool { true }
    override func draw(_ dirtyRect: NSRect) {
        NSColor.windowBackgroundColor.setFill()
        dirtyRect.fill()
    }
}

private final class ApplyButton: NSButton {
    override func draw(_ dirtyRect: NSRect) {
        let color = isHighlighted ? NSColor.systemIndigo : NSColor(calibratedRed:0.06, green:0.41, blue:0.42, alpha:1)
        color.setFill()
        NSBezierPath(roundedRect: bounds.insetBy(dx: 4, dy: 4), xRadius: 9, yRadius: 9).fill()
        let title = NSAttributedString(string: self.title, attributes: [
            .font: NSFont.systemFont(ofSize: 13, weight: .semibold), .foregroundColor: NSColor.white
        ])
        title.draw(at: NSPoint(x: bounds.midX - title.size().width / 2, y: bounds.midY - title.size().height / 2))
    }
}

private final class Demo: NSObject {
    let window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 520, height: 458),
                          styleMask: [.titled, .closable], backing: .buffered, defer: false)
    private let root = TopDownView()
    let input = NSTextField()
    let apply = ApplyButton(title: "Apply", target: nil, action: nil)
    let slider = NSSlider(value: 0.25, minValue: 0, maxValue: 1, target: nil, action: nil)
    private let result = NSTextField(labelWithString: "")
    private let percent = NSTextField(labelWithString: "")
    private let list = NSScrollView()
    private let rows = TopDownView()
    private var applied = ""

    override init() {
        super.init()
        window.title = "DeskOar"
        window.isReleasedWhenClosed = false
        window.contentView = root
        window.center()
        let accent = NSColor.systemTeal
        func label(_ text: String, _ y: CGFloat, _ size: CGFloat, _ weight: NSFont.Weight,
                   color: NSColor = .labelColor) {
            let field = NSTextField(labelWithString: text)
            field.font = .systemFont(ofSize: size, weight: weight)
            field.textColor = color
            field.frame = NSRect(x: 24, y: y, width: 472, height: size + 6)
            root.addSubview(field)
        }
        label("Interaction lab", 17, 23, .bold)
        label("Try these controls by hand or through DeskOar.", 49, 13, .regular, color: .secondaryLabelColor)
        label("Message", 89, 14, .semibold)
        input.frame = NSRect(x: 24, y: 114, width: 372, height: 26)
        input.font = .systemFont(ofSize: 15)
        input.placeholderString = "Type a message"
        input.usesSingleLineMode = true
        input.target = self
        input.action = #selector(submit)
        apply.frame = NSRect(x: 401, y: 109, width: 101, height: 35)
        apply.bezelStyle = .rounded
        apply.bezelColor = accent
        apply.target = self
        apply.action = #selector(submit)
        result.frame = NSRect(x: 24, y: 149, width: 472, height: 21)
        result.textColor = .secondaryLabelColor
        result.lineBreakMode = .byTruncatingTail
        result.stringValue = "Waiting for Apply"
        label("Level", 193, 14, .semibold)
        slider.frame = NSRect(x: 24, y: 221, width: 406, height: 25)
        slider.trackFillColor = accent
        slider.target = self
        slider.action = #selector(updateSlider)
        percent.frame = NSRect(x: 431, y: 223, width: 65, height: 21)
        percent.alignment = .right
        percent.font = .monospacedDigitSystemFont(ofSize: 14, weight: .medium)
        updateSlider()
        label("Scroll test", 269, 14, .semibold)
        list.frame = NSRect(x: 24, y: 295, width: 472, height: 140)
        list.hasVerticalScroller = true
        list.borderType = .lineBorder
        rows.frame = NSRect(x: 0, y: 0, width: list.contentSize.width, height: 24 * 34)
        rows.autoresizingMask = [.width]
        for i in 0..<24 {
            let row = NSTextField(labelWithString: String(format: "  %02d     Sample row", i + 1))
            row.frame = NSRect(x: 0, y: i * 34 + 7, width: 300, height: 20)
            row.font = .monospacedDigitSystemFont(ofSize: 13, weight: .regular)
            rows.addSubview(row)
        }
        list.documentView = rows
        for view in [input, apply, result, slider, percent, list] as [NSView] { root.addSubview(view) }
    }

    @objc private func submit() {
        applied = input.stringValue
        result.stringValue = "Applied  ·  " + applied
    }

    @objc func updateSlider() {
        percent.stringValue = "\(Int((slider.doubleValue * 100).rounded()))%"
    }

    func scroll(by delta: CGFloat) {
        let clip = list.contentView
        let maxOffset = max(0, rows.bounds.height - clip.bounds.height)
        clip.scroll(to: NSPoint(x: 0, y: min(maxOffset, max(0, clip.bounds.minY + delta))))
        list.reflectScrolledClipView(clip)
    }

    func inspect() -> [String: Any] {
        let offset = list.contentView.bounds.minY
        func control(_ id: String, _ role: String, _ label: String, _ value: Any, _ view: NSView) -> [String: Any] {
            ["id": id, "role": role, "label": label, "value": value,
             "frame": frameJSON(view.convert(view.bounds, to: root))]
        }
        return ["target": "demo", "title": window.title, "input": input.stringValue, "applied": applied,
                "fraction": slider.doubleValue, "scrollOffset": offset, "controls": [
                    control("input", "AXTextField", "Message", input.stringValue, input),
                    control("apply", "AXButton", apply.title, applied, apply),
                    control("slider", "AXSlider", "Level", slider.doubleValue, slider),
                    control("scroll", "AXScrollArea", "Scroll test", offset, list)
                ]]
    }

    func screenshot() throws -> [String: Any] {
        root.layoutSubtreeIfNeeded()
        root.displayIfNeeded()
        guard let bitmap = root.bitmapImageRepForCachingDisplay(in: root.bounds) else {
            throw NativeError("Cannot allocate demo bitmap.")
        }
        root.cacheDisplay(in: root.bounds, to: bitmap)
        guard let png = bitmap.representation(using: .png, properties: [:]) else {
            throw NativeError("Cannot encode demo bitmap.")
        }
        return ["png": png.base64EncodedString(), "width": bitmap.pixelsWide, "height": bitmap.pixelsHigh]
    }
}

// External scope is fixed to the system app. Never fall back to the frontmost app.
private final class Calculator {
    private let url = URL(fileURLWithPath: "/System/Applications/Calculator.app")
    var app: NSRunningApplication? {
        NSRunningApplication.runningApplications(withBundleIdentifier: "com.apple.calculator")
            .first { !$0.isTerminated && $0.bundleURL?.standardizedFileURL.path == url.path }
    }

    func open() throws -> [String: Any] {
        guard NSWorkspace.shared.open(url) else { throw NativeError("Could not launch Apple Calculator.") }
        return ["target": "calculator", "requested": true, "running": app != nil,
                "accessibilityTrusted": AXIsProcessTrusted()]
    }

    private func attribute(_ element: AXUIElement, _ key: String) -> CFTypeRef? {
        var value: CFTypeRef?
        guard AXUIElementCopyAttributeValue(element, key as CFString, &value) == .success else { return nil }
        return value
    }

    func title(_ element: AXUIElement) -> String {
        attribute(element, kAXTitleAttribute) as? String ?? "Calculator"
    }

    func window() throws -> AXUIElement {
        guard AXIsProcessTrusted() else { throw NativeError("Calculator requires Accessibility permission. The demo works without it.") }
        guard let app else { throw NativeError("Apple Calculator is not running.") }
        let root = AXUIElementCreateApplication(app.processIdentifier)
        AXUIElementSetMessagingTimeout(root, 1)
        guard let windows = attribute(root, kAXWindowsAttribute) as? [AXUIElement],
              let window = windows.first(where: {
                  attribute($0, kAXSubroleAttribute) as? String == kAXStandardWindowSubrole &&
                  attribute($0, kAXMinimizedAttribute) as? Bool != true
              }) else { throw NativeError("No accessible standard Calculator window. Retry after launch.") }
        return window
    }

    private func frame(_ element: AXUIElement) -> CGRect? {
        guard let p = attribute(element, kAXPositionAttribute), CFGetTypeID(p) == AXValueGetTypeID(),
              let s = attribute(element, kAXSizeAttribute), CFGetTypeID(s) == AXValueGetTypeID() else { return nil }
        var point = CGPoint.zero, size = CGSize.zero
        guard AXValueGetValue(p as! AXValue, .cgPoint, &point),
              AXValueGetValue(s as! AXValue, .cgSize, &size) else { return nil }
        return CGRect(origin: point, size: size)
    }

    private struct Control {
        let element: AXUIElement
        let role: String
        let label: String
        let enabled: Bool
        let rect: CGRect?
    }
    private var buttons: [String: Control] = [:]

    // Only walk the content tree of one standard window. Omit menus, toolbars,
    // sheets and window chrome. No action uses screen coordinates.
    private func controls(in window: AXUIElement) throws -> [Control] {
        var pid: pid_t = 0
        guard AXUIElementGetPid(window, &pid) == .success, app?.processIdentifier == pid else {
            throw NativeError("Calculator window changed.")
        }
        var stack = [window], result: [Control] = []
        let containers = ["AXWindow", "AXGroup", "AXScrollArea", "AXSplitGroup", "AXLayoutArea",
                          "AXGrid", "AXRow", "AXColumn", "AXList"]
        let windowRect = frame(window)
        var visited = 0
        while let element = stack.popLast() {
            visited += 1
            guard visited <= 512 else { throw NativeError("Calculator view is too complex.") }
            var owner: pid_t = 0
            guard AXUIElementGetPid(element, &owner) == .success, owner == pid,
                  let role = attribute(element, kAXRoleAttribute) as? String else { continue }
            if containers.contains(role) {
                if let children = attribute(element, kAXChildrenAttribute) as? [AXUIElement] {
                    stack.append(contentsOf: children.reversed())
                }
                continue
            }
            guard ["AXButton", "AXStaticText", "AXTextField"].contains(role) else { continue }
            let rect = frame(element)
            if role == "AXButton" {
                let subrole = attribute(element, kAXSubroleAttribute) as? String ?? ""
                guard ["", "AXUnknown", "AXPushButton"].contains(subrole),
                      let rect, let windowRect, !rect.isEmpty,
                      rect.minY >= windowRect.minY + 22, rect.intersects(windowRect) else { continue }
            }
            let label = [kAXTitleAttribute, kAXDescriptionAttribute, kAXIdentifierAttribute]
                .lazy.compactMap { self.attribute(element, $0) as? String }.first { !$0.isEmpty } ?? ""
            let enabled = attribute(element, kAXEnabledAttribute) as? Bool == true
            result.append(Control(element: element, role: role, label: label, enabled: enabled, rect: rect))
        }
        return result
    }

    func inspect() throws -> [String: Any] {
        buttons.removeAll()
        let window = try window()
        let generation = UUID().uuidString
        var entries: [[String: Any]] = []
        for (index, control) in try controls(in: window).enumerated() {
            let id = "\(generation)-\(index)"
            let pressable = control.role == "AXButton" && control.enabled
            if pressable { buttons[id] = control }
            var entry: [String: Any] = ["id": id, "role": control.role, "label": control.label,
                                        "pressable": pressable]
            if let value = attribute(control.element, kAXValueAttribute), value is String || value is NSNumber {
                entry["value"] = value
            }
            if let rect = control.rect { entry["frame"] = frameJSON(rect) }
            entries.append(entry)
        }
        return ["target": "calculator", "title": title(window), "controls": entries]
    }

    func press(_ id: String) throws -> [String: Any] {
        guard let previous = buttons[id] else { throw NativeError("Inspect Calculator first and choose a pressable button ID.") }
        buttons.removeAll()
        let current = try controls(in: window())
        guard let button = current.first(where: {
            $0.role == "AXButton" && $0.enabled && $0.label == previous.label &&
                CFEqual($0.element, previous.element)
        }) else { throw NativeError("Calculator changed. Inspect again.") }
        guard AXUIElementPerformAction(button.element, kAXPressAction as CFString) == .success else {
            throw NativeError("Calculator did not confirm the press. Inspect again before retrying.")
        }
        return ["target": "calculator", "id": id, "pressed": true]
    }
}

// A separate AppKit process. Only this test owns these windows and fields.
import AppKit

final class Fixture: NSObject {
    var windows = [NSWindow]()
    let input = NSTextField()
    let output = NSTextField(labelWithString:"Idle")
    let secure = NSSecureTextField()
    let scroll = NSScrollView()
    let counter = NSTextField(labelWithString:"0")
    var presses = 0
    var attachPage = false
    var monitor = false
    var interrupt = false

    func build() {
        let bar = NSMenu()
        bar.addItem(withTitle:"",action:nil,keyEquivalent:"").submenu = NSMenu(title:"Fixture")
        let edit = NSMenu(title:"Edit")
        edit.addItem(withTitle:"Select All", action:#selector(NSText.selectAll(_:)),keyEquivalent:"a")
        bar.addItem(withTitle:"",action:nil,keyEquivalent:"").submenu = edit
        NSApp.mainMenu = bar
        for _ in 0..<2 {
            let window = NSWindow(contentRect:NSRect(x:0,y:0,width:500,height:400),
                                  styleMask:[.titled,.closable], backing:.buffered, defer:false)
            window.title = "Shared title"
            window.center()
            windows.append(window)
        }
        let panel = windows[0].contentView!
        func add(_ view:NSView, _ x:Int, _ y:Int, _ w:Int, _ h:Int) {
            view.frame = NSRect(x:x,y:y,width:w,height:h)
            panel.addSubview(view)
        }
        input.setAccessibilityLabel("Message")
        NotificationCenter.default.addObserver(self,selector:#selector(edited),name:NSControl.textDidChangeNotification,object:input)
        add(input,20,340,300,30)
        let button = NSButton(title:"Apply",target:self,action:#selector(apply))
        add(button,340,340,110,32)
        add(output,20,290,450,30)
        secure.stringValue = "fixture-private"
        add(secure,20,235,300,28)
        let disabled = NSButton(title:"Disabled",target:self,action:#selector(apply))
        disabled.isEnabled = false
        add(disabled,340,235,110,32)
        add(scroll,20,20,330,190)
        scroll.hasVerticalScroller = true
        let content = Flipped(frame:NSRect(x:0,y:0,width:310,height:2000))
        scroll.documentView = content
        add(counter,365,120,105,26)
        NotificationCenter.default.addObserver(self,selector:#selector(changed),name:NSView.boundsDidChangeNotification,object:scroll.contentView)
        scroll.contentView.postsBoundsChangedNotifications = true
        let origin = windows[0].frame.origin
        windows[1].setFrameOrigin(NSPoint(x:origin.x+38,y:origin.y-36))
        windows[1].orderFront(nil)
        windows[0].makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps:true)
        DispatchQueue.global().async {
            while let command = readLine() {
                DispatchQueue.main.async {
                    switch command {
                    case "search":
                        self.windows[0].makeFirstResponder(nil)
                        if self.input.superview === panel {
                            let group = NSView(frame:panel.bounds)
                            group.setAccessibilityElement(true)
                            group.setAccessibilityRole(.group)
                            panel.addSubview(group)
                            group.addSubview(self.input)
                            group.addSubview(button)
                        }
                        self.input.stringValue = ""
                        self.input.setAccessibilityLabel("Search box")
                        button.title = "Search"
                    case "attachPage": self.attachPage = true
                    case "moveSecure": self.secure.frame.origin.x += 15
                    case "edit":
                        self.input.setAccessibilityLabel("Message")
                        self.input.stringValue = "Parallel edit"
                    case "long": self.input.stringValue = String(repeating:"x", count:512) + "unseen"
                    case "address":
                        self.input.setAccessibilityLabel("Address and search bar")
                        self.input.stringValue = "https://example.invalid/page?hidden=fixture"
                    case "localized":
                        self.input.setAccessibilityLabel("地址和搜索栏")
                        self.input.stringValue = "example.invalid/page?hidden=fixture#hidden"
                    case "swap":
                        let frame = button.frame
                        button.frame = disabled.frame
                        disabled.frame = frame
                    case "monitor": self.monitor = true
                    case "interrupt":
                        self.windows[0].makeFirstResponder(self.input)
                        self.input.selectText(nil)
                        self.interrupt = true
                    case "switch": self.windows[1].makeKeyAndOrderFront(nil)
                    case "move": self.windows[0].setFrameOrigin(NSPoint(x:80,y:80))
                    case "secure": self.windows[0].makeFirstResponder(self.secure)
                    default: break
                    }
                }
            }
            DispatchQueue.main.async { NSApp.terminate(nil) }
        }
    }
    @objc func edited() {
        if monitor {
            monitor = false
            FileHandle.standardOutput.write(Data("typing\n".utf8))
        }
        if interrupt {
            interrupt = false
            windows[0].makeFirstResponder(nil)
        }
    }
    @objc func changed() { counter.stringValue = "Offset " + String(Int(scroll.contentView.bounds.minY)) }
    @objc func apply() {
        presses += 1
        if attachPage {
            attachPage = false
            let page = NSView(frame:NSRect(x:20,y:20,width:260,height:70))
            page.setAccessibilityElement(true)
            page.setAccessibilityRole(NSAccessibility.Role(rawValue:"AXWebArea"))
            let marker = NSTextField(labelWithString:"Inserted page")
            marker.frame = page.bounds
            page.addSubview(marker)
            windows[0].contentView!.addSubview(page)
        }
        output.stringValue = "Done \(presses) " + input.stringValue
    }
}
final class Flipped: NSView { override var isFlipped: Bool { true } }
let app = NSApplication.shared
app.setActivationPolicy(.regular)
let fixture = Fixture()
DispatchQueue.main.async { fixture.build() }
app.run()

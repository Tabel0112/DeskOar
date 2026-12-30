import AppKit

let fixtures = CommandLine.arguments.dropFirst().elementsEqual(["--fixtures"])
guard fixtures || CommandLine.arguments.count == 1 else {
    FileHandle.standardError.write(Data("Usage: deskoar [--fixtures]\n".utf8))
    exit(2)
}

let app = NSApplication.shared
app.setActivationPolicy(.accessory)
Task { @MainActor in
    let desktop = Desktop()
    let native = fixtures ? Native() : nil
    let browser = fixtures ? LocalBrowser() : nil
    let server = MCPServer(fixtures: fixtures) { name, args in
        if name.hasPrefix("desk_") { return try await desktop.call(name, args) }
        guard let native, let browser else {
            guard name == "status" else { throw NativeError("Unknown tool.") }
            return ["accessibilityTrusted":AXIsProcessTrusted(),
                    "screenRecordingPreflight":CGPreflightScreenCaptureAccess()]
        }
        if name.hasPrefix("web_") { return try await browser.call(name, args) }
        var result = try native.call(name, args)
        if name == "status" {
            result["screenRecordingPreflight"] = CGPreflightScreenCaptureAccess()
            result["webOpen"] = browser.currentPage != nil
        }
        if name == "list_windows", var windows = result["windows"] as? [[String:String]] {
            if let page = browser.currentPage {
                windows.append(["target":"web", "title":"DeskOar · Local · " + page])
            }
            result["windows"] = windows
        }
        return result
    }
    let cleanExit = await Transport().run(server)
    await desktop.shutdown()
    if !cleanExit { exit(1) }
    NSApplication.shared.terminate(nil)
}
app.run()

import Foundation
import ApplicationServices

extension DesktopView {
    static func origin(_ raw:String, strict:Bool = false) -> String? {
        guard !raw.contains(where: { $0.isWhitespace }), !raw.contains("\\"),
              let parts = URLComponents(string:raw), let scheme = parts.scheme?.lowercased(),
              ["http","https"].contains(scheme), let host = parts.host?.lowercased(), !host.isEmpty,
              parts.user == nil, parts.password == nil, let separator = raw.range(of:"://"),
              !strict || (["","/"].contains(parts.path) && parts.query == nil && parts.fragment == nil)
        else { return nil }
        let authority = raw[separator.upperBound...].prefix { !"/?#".contains($0) }
        guard !authority.contains("%"), !authority.hasSuffix(":") else { return nil }
        let port = parts.port ?? (scheme == "https" ? 443 : 80)
        guard (1...65535).contains(port) else { return nil }
        return "\(scheme)://\(host):\(port)"
    }

    private static let buttons: Set<String> = ["search","find","submit search","搜索","搜索一下","搜一下","查找","开始搜索"]
    private static let fields = buttons.union(["search box","search field","search query","search keywords","search term",
        "enter keywords","enter search term","search by keyword","搜索框","搜索关键词","请输入关键词","请输入关键字",
        "请输入搜索关键词","请输入搜索内容","搜索内容","查找内容"])

    static func searchLabel(_ name:String, button:Bool) -> Bool {
        (button ? buttons : fields).contains(name.trimmingCharacters(in:.whitespacesAndNewlines).lowercased())
    }

    static func matches(_ view:[String:Any], _ target:String) -> Bool {
        func contains(_ label:String) -> Bool { label.range(of:target, options:.caseInsensitive) != nil }
        if let text = (view["text"] ?? view["rows"]) as? [String] { return text.contains(where:contains) }
        guard let controls = view["controls"] as? [[String:Any]] else { return false }
        return controls.contains { item in
            guard item["secure"] as? Bool == false, item["visible"] as? Bool != false else { return false }
            if let label = item["label"] as? String, contains(label) { return true }
            return item["role"] as? String == kAXStaticTextRole && contains(item["value"] as? String ?? "")
        }
    }

    // Only this read closure can run more than once. Never enqueue work after the call ends.
    @MainActor static func observe(_ target:String?, budget:Int, dispatched:Bool = false, retry: (Error) -> Bool = { _ in false },
                                   read:() throws -> [String:Any]) async throws -> [String:Any] {
        let clock = ProcessInfo.processInfo
        let start = clock.systemUptime
        let deadline = start + Double(budget) / 1000
        let delay = target == nil ? budget : (dispatched ? min(45,budget) : 0)
        if delay > 0 { try await Task.sleep(nanoseconds:UInt64(delay) * 1_000_000) }
        while true {
            let pass = clock.systemUptime
            try Task.checkCancellation()
            do {
                var view = try read()
                try Task.checkCancellation()
                guard let target else { return view }
                let matched = matches(view, target)
                view["matched"] = matched
                if matched || clock.systemUptime >= deadline { return view }
            } catch {
                guard target != nil, clock.systemUptime < deadline, retry(error) else { throw error }
            }
            // Include the traversal in the poll interval. Avoid hammering the
            // UI thread when a large tree takes longer than one interval.
            let now = clock.systemUptime
            let period = now - start > 0.45 ? 0.15 : 0.060
            let delay = max(0,min(max(0.012,period - (now-pass)),deadline - now))
            try await Task.sleep(nanoseconds:UInt64(delay * 1_000_000_000))
        }
    }
}

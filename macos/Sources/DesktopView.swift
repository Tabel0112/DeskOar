import Foundation
import CoreGraphics
import ApplicationServices

// Deterministic presentation logic, independent of live AX and screen permissions.
enum DesktopView {
    typealias Line = (web:Bool, rect:CGRect, text:String)

    static func compact(_ lines: [Line], webOnly: Bool, limit: Int) -> (text:[String], truncated:Bool) {
        var truncated = false
        var unique = Set<String>(), text = [String]()
        // Use the page viewport when available, excluding browser UI.
        for line in lines.sorted(by: { ($0.rect.minY, $0.rect.minX) < ($1.rect.minY, $1.rect.minX) })
            where !webOnly || line.web {
            if line.text.unicodeScalars.prefix(513).count > 512 { truncated = true }
            let displayed = String(line.text.unicodeScalars.prefix(512))
            guard unique.insert(displayed).inserted else { continue }
            if text.count == limit { truncated = true; break }
            text.append(displayed)
        }
        return (text, truncated)
    }

    // Cluster by baseline before ordering cells left-to-right. Keep duplicate
    // strings at different positions (prices, item names, repeated actions).
    static func grouped(_ lines:[Line], webOnly:Bool, limit:Int) -> (text:[String], truncated:Bool) {
        let ordered = lines.filter { !webOnly || $0.web }.sorted {
            ($0.rect.midY,$0.rect.minX) < ($1.rect.midY,$1.rect.minX)
        }
        var groups = [[Line]]()
        var truncated = false
        for line in ordered {
            if let anchor = groups.last?.first,
               line.rect.midY - anchor.rect.midY <= min(9, min(line.rect.height, anchor.rect.height) * 0.45) {
                groups[groups.count-1].append(line)
            } else {
                if groups.count == limit { truncated = true; break }
                groups.append([line])
            }
        }
        let rows = groups.map { group -> String in
            let text = group.sorted { $0.rect.minX < $1.rect.minX }.map { $0.text }.joined(separator:" | ")
            if text.unicodeScalars.prefix(513).count > 512 { truncated = true }
            return String(text.unicodeScalars.prefix(512))
        }
        return (rows,truncated)
    }

    static func isTab(role: String, subrole: String?, parentRole: String?, listed: Bool?, web: Bool) -> Bool {
        guard !web else { return false }
        if let listed { return listed }
        return role == "AXTab" || subrole == "AXTabButton" ||
            (role == kAXRadioButtonRole && parentRole == kAXTabGroupRole)
    }

    static func identity(_ urls: [String?]) -> (status:String, url:String?) {
        if urls.count > 1 { return ("ambiguous", nil) }
        guard let url = urls.first ?? nil, !url.isEmpty else { return ("unavailable", nil) }
        return ("observed", publicURL(url))
    }

    static func cleanLine(_ raw: String) -> String? {
        let words = raw.split(whereSeparator: { $0.isWhitespace })
        guard !words.isEmpty else { return nil }
        return words.map { word in
            word.contains(":") || word.contains("?") || word.contains("#") ? publicText(String(word)) : String(word)
        }.joined(separator:" ")
    }

    // Compare full addresses internally. Strip private URL components from
    // returned URLs, including address bars that hide the scheme.
    private static let embeddedURL = try! NSRegularExpression(pattern:
        #"(?i)https?://[^\s<>"'（）()\[\]，。；、！？【】]+"#)

    static func publicText(_ raw: String, addressBar: Bool = false) -> String {
        // A page title or label can embed URLs without separating whitespace.
        if raw.contains("://") {
            let matches = embeddedURL.matches(in:raw, range:NSRange(raw.startIndex..., in:raw))
            if !matches.isEmpty {
                let result = NSMutableString(string:raw)
                for match in matches.reversed() {
                    let url = result.substring(with:match.range)
                    result.replaceCharacters(in:match.range, with:publicURL(url) ?? "[redacted]")
                }
                return result as String
            }
        }
        guard addressBar || raw.contains("?") || raw.contains("#"),
              let parts = URLComponents(string:"https://" + raw), let host = parts.host,
              !host.isEmpty, addressBar || host.contains(".") || host == "localhost" || host.contains(":"),
              let url = publicURL("https://" + raw) else { return raw }
        return url
    }

    static func publicURL(_ raw: String) -> String? {
        guard var parts = URLComponents(string:raw), parts.host != nil,
              ["https", "http"].contains(parts.scheme?.lowercased() ?? "") else { return nil }
        parts.user = nil
        parts.password = nil
        parts.query = nil
        parts.fragment = nil
        return parts.string
    }

    static func image(_ captured: CGImage, window: CGSize, region: CGRect, masks:[CGRect] = []) -> CGImage? {
        let bounds = CGRect(origin:.zero, size:window)
        guard !region.isEmpty, bounds.contains(region) else { return nil }
        let sx = CGFloat(captured.width) / window.width, sy = CGFloat(captured.height) / window.height
        let x = (region.minX * sx).rounded(), y = (region.minY * sy).rounded()
        let pixels = CGRect(x:x, y:y, width:(region.maxX * sx).rounded() - x,
                            height:(region.maxY * sy).rounded() - y)
        guard !pixels.isEmpty, let image = region == bounds ? captured : captured.cropping(to:pixels),
              hasDetail(image) else { return nil }
        guard !masks.isEmpty else { return image }
        guard let context = CGContext(data:nil, width:image.width, height:image.height, bitsPerComponent:8,
                                      bytesPerRow:0, space:CGColorSpaceCreateDeviceRGB(),
                                      bitmapInfo:CGImageAlphaInfo.premultipliedLast.rawValue) else { return nil }
        context.draw(image, in:CGRect(origin:.zero, size:pixels.size))
        context.setFillColor(gray:0,alpha:1)
        context.setShouldAntialias(false)
        for mask in masks {
            // AX and CGImage crops start top-left, CGContext starts bottom-left.
            // Round outward only after scaling and subtracting the actual crop.
            let redaction = CGRect(x:mask.minX * sx - pixels.minX, y:pixels.maxY - mask.maxY * sy,
                                   width:mask.width * sx, height:mask.height * sy).integral
            context.fill(redaction.insetBy(dx:-1,dy:-1))
        }
        return context.makeImage()
    }

    // Reject empty or solid-color captures (including transparent and black
    // surfaces). A genuinely solid region may need a larger crop.
    private static func hasDetail(_ image: CGImage) -> Bool {
        guard let sample = CGContext(data:nil, width:128, height:128, bitsPerComponent:8,
                                     bytesPerRow:512, space:CGColorSpaceCreateDeviceRGB(),
                                     bitmapInfo:CGImageAlphaInfo.premultipliedLast.rawValue),
              let data = sample.data else { return false }
        sample.interpolationQuality = .high
        sample.draw(image, in:CGRect(x:0, y:0, width:128, height:128))
        let pixels = data.assumingMemoryBound(to:UInt32.self)
        return (1..<(128 * 128)).contains { pixels[$0] != pixels[0] }
    }
}

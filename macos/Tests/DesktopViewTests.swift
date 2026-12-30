import Foundation
import CoreGraphics
import ApplicationServices

@main struct DesktopViewTests {
    @MainActor static func main() async throws {
        // Draw only in the upper right. A Y inversion, missing offset, or
        // failure to multiply by the Retina scale would select solid black.
        let canvas = CGContext(data:nil, width:400, height:200, bitsPerComponent:8,
                               bytesPerRow:1600, space:CGColorSpaceCreateDeviceRGB(),
                               bitmapInfo:CGImageAlphaInfo.premultipliedLast.rawValue)!
        let size = CGSize(width:200, height:100)
        let full = CGRect(origin:.zero, size:size)
        let region = CGRect(x:130, y:10, width:60, height:30)
        canvas.clear(CGRect(x:0,y:0,width:400,height:200))
        assert(DesktopView.image(canvas.makeImage()!, window:size, region:full) == nil)
        canvas.setFillColor(gray:0, alpha:1)
        canvas.fill(CGRect(x:0,y:0,width:400,height:200))
        assert(DesktopView.image(canvas.makeImage()!, window:size, region:full) == nil)
        canvas.setFillColor(gray:1, alpha:1)
        canvas.fill(CGRect(x:300,y:140,width:20,height:20))
        let surface = canvas.makeImage()!
        let detail = DesktopView.image(surface, window:size, region:region)
        assert(detail?.width == 120 && detail?.height == 60)
        assert(DesktopView.image(surface, window:size, region:full)?.width == 400)
        assert(DesktopView.image(surface, window:size, region:region.offsetBy(dx:0, dy:50)) == nil)
        assert(DesktopView.image(surface, window:size, region:region.offsetBy(dx:20, dy:0)) == nil)
        // Mask only the right half of the white square, then inspect the
        // actual raster bytes. Its left half and the rest of the crop survive.
        let mask = CGRect(x:155, y:20, width:5, height:10)
        let cropped = DesktopView.image(surface,window:size,region:region,masks:[mask])!
        let pixels = cropped.dataProvider!.data!
        let data = CFDataGetBytePtr(pixels)!
        func red(_ x:Int, _ y:Int) -> UInt8 { data[y * cropped.bytesPerRow + 4 * x] }
        assert(red(44,29) == 255 && red(56,29) == 0)
        assert(red(50,20) == 0 && red(59,39) == 0)
        let masked = DesktopView.image(surface,window:size,region:full,masks:[mask])!
        let fullPixels = masked.dataProvider!.data!
        let raster = CFDataGetBytePtr(fullPixels)!
        assert(raster[50 * masked.bytesPerRow + 315 * 4] == 0)
        print("PASS protected pixels in Retina full and crop, blank/transparent and out-of-range rejection")

        let lines: [DesktopView.Line] = [
            (true,region,"Second"), (false,full,"Browser UI"),
            (true,full,"First"), (true,region,"First")
        ]
        let page = DesktopView.compact(lines, webOnly:true, limit:2)
        assert(page.text == ["First","Second"] && !page.truncated)
        assert(DesktopView.compact(lines, webOnly:true, limit:1).truncated)
        let long = DesktopView.compact([(false,full,String(repeating:"页", count:513))], webOnly:false, limit:20)
        assert(long.text.first?.count == 512 && long.truncated)
        assert(DesktopView.cleanLine("   \n  ") == nil)
        assert(DesktopView.cleanLine("查看 \nhttps://user:pass@example.invalid/path?private=1#hidden  end") ==
               "查看 https://example.invalid/path end")
        assert(DesktopView.cleanLine("example.invalid/path?private=1#hidden") == "https://example.invalid/path")
        assert(DesktopView.isTab(role:kAXRadioButtonRole, subrole:nil, parentRole:kAXTabGroupRole, listed:nil, web:false))
        assert(!DesktopView.isTab(role:kAXRadioButtonRole, subrole:nil, parentRole:kAXGroupRole, listed:nil, web:false))
        assert(!DesktopView.isTab(role:kAXButtonRole, subrole:nil, parentRole:kAXTabGroupRole, listed:nil, web:false))
        assert(!DesktopView.isTab(role:kAXRadioButtonRole, subrole:"AXTabButton", parentRole:kAXTabGroupRole, listed:nil, web:true))
        assert(!DesktopView.isTab(role:kAXRadioButtonRole, subrole:nil, parentRole:kAXTabGroupRole, listed:false, web:false))
        assert(DesktopView.cleanLine("See(https://example.invalid/p?token=secret)") == "See(https://example.invalid/p)")
        assert(DesktopView.cleanLine("前文https://user:pw@example.invalid/p?token=secret，后文") == "前文https://example.invalid/p，后文")
        let split = DesktopView.identity(["https://one.invalid", "https://two.invalid"])
        assert(split.status == "ambiguous" && split.url == nil)
        assert(DesktopView.identity(["https://one.invalid/p?secret=1"]).url == "https://one.invalid/p")
        assert(DesktopView.identity([]).status == "unavailable")
        print("PASS text order, deduplication, bounds, URL redaction and native tab filtering")
        let cells:[DesktopView.Line] = [(true,region,"Price"),(true,region.offsetBy(dx:-100,dy:4),"Name"),
            (true,region.offsetBy(dx:0,dy:20),"Price"),(false,region,"Chrome")]
        let rows = DesktopView.grouped(cells,webOnly:true,limit:2)
        assert(rows.text == ["Name | Price","Price"] && !rows.truncated)
        assert(DesktopView.grouped(cells,webOnly:true,limit:1).truncated)
        assert(DesktopView.origin("HTTP://example.org") == DesktopView.origin("http://example.org:80/path"))
        assert(DesktopView.origin("http://example.org:8080",strict:true) != DesktopView.origin("https://example.org"))
        assert(DesktopView.origin("https://example.org%2Fbad",strict:true) == nil)
        assert(DesktopView.searchLabel("Search box",button:false))
        assert(!DesktopView.searchLabel("Delete search history",button:true))
        assert(!DesktopView.searchLabel("Address and search bar",button:false))
        var calls = 0
        let found = try await DesktopView.observe("ready",budget:1000) {
            calls += 1
            return ["rows":calls == 1 ? ["loading"] : ["Ready now"]]
        }
        assert(calls == 2 && found["matched"] as? Bool == true)
        let missed = try await DesktopView.observe("private",budget:0) {
            calls += 1
            return ["controls":[["role":"AXTextField","label":"Message","value":"private","secure":false]]]
        }
        assert(calls == 3 && missed["matched"] as? Bool == false)
        let hidden = DesktopView.matches(["controls":[["label":"Received","visible":false,"secure":false]]],"received")
        assert(!hidden)
        enum Transition: Error { case document, foreground }
        var passes = 0
        let recovered = try await DesktopView.observe("next",budget:500,retry:{ $0 as? Transition == .document }) {
            passes += 1
            if passes == 1 { throw Transition.document }
            return ["text":["Next page"]]
        }
        assert(passes == 2 && recovered["matched"] as? Bool == true)
        do {
            _ = try await DesktopView.observe("next",budget:500,retry:{ $0 as? Transition == .document }) {
                passes += 1
                throw Transition.foreground
            }
            assertionFailure("Unexpected window follow")
        } catch Transition.foreground { assert(passes == 3) }
        let task = Task { @MainActor in
            try await DesktopView.observe("never",budget:5000) { ["text":["waiting"]] }
        }
        task.cancel()
        do { _ = try await task.value; assertionFailure("Ignored cancellation") }
        catch is CancellationError {}
        print("PASS repeated rows, exact search labels, origin, bounded waiting and cancellation")
    }
}

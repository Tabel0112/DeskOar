import Foundation
import CoreGraphics
import ApplicationServices

@main struct DesktopViewTests {
    static func main() {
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
        print("PASS window-relative Retina crop, blank/transparent and out-of-range rejection")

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
    }
}

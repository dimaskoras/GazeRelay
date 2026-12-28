import AppKit
import CoreGraphics

let space = CGColorSpaceCreateDeviceRGB()
let ctx = CGContext(data: nil, width: 1024, height: 1024, bitsPerComponent: 8,
                    bytesPerRow: 0, space: space, bitmapInfo: CGImageAlphaInfo.noneSkipLast.rawValue)!
ctx.setFillColor(CGColor(red: 0.055, green: 0.12, blue: 0.17, alpha: 1))
ctx.fill(CGRect(x: 0, y: 0, width: 1024, height: 1024))
ctx.setStrokeColor(CGColor(red: 0.47, green: 1, blue: 0.83, alpha: 1))
ctx.setLineWidth(64)
ctx.setLineJoin(.round)
ctx.move(to: CGPoint(x: 120, y: 512))
ctx.addCurve(to: CGPoint(x: 904, y: 512), control1: CGPoint(x: 340, y: 855), control2: CGPoint(x: 684, y: 855))
ctx.addCurve(to: CGPoint(x: 120, y: 512), control1: CGPoint(x: 684, y: 169), control2: CGPoint(x: 340, y: 169))
ctx.closePath()
ctx.strokePath()
ctx.strokeEllipse(in: CGRect(x: 390, y: 390, width: 244, height: 244))
ctx.setFillColor(CGColor(gray: 1, alpha: 1))
ctx.fillEllipse(in: CGRect(x: 537, y: 529, width: 104, height: 104))
let png = NSBitmapImageRep(cgImage: ctx.makeImage()!).representation(using: .png, properties: [:])!
try png.write(to: URL(fileURLWithPath: "Phone/Assets.xcassets/AppIcon.appiconset/Gaze.png"))

import AppKit
import CoreGraphics
import Foundation

guard CommandLine.arguments.count == 2 else {
    fputs("Usage: swift scripts/generate-icon.swift <output.iconset>\n", stderr)
    exit(EXIT_FAILURE)
}

let iconsetURL = URL(fileURLWithPath: CommandLine.arguments[1], isDirectory: true)
try FileManager.default.createDirectory(at: iconsetURL, withIntermediateDirectories: true)

func rgba(_ r: CGFloat, _ g: CGFloat, _ b: CGFloat, _ a: CGFloat = 1) -> CGColor {
    CGColor(srgbRed: r, green: g, blue: b, alpha: a)
}

func renderIcon(pixels: Int) -> Data? {
    let size = CGFloat(pixels)
    guard let rep = NSBitmapImageRep(
        bitmapDataPlanes: nil,
        pixelsWide: pixels,
        pixelsHigh: pixels,
        bitsPerSample: 8,
        samplesPerPixel: 4,
        hasAlpha: true,
        isPlanar: false,
        colorSpaceName: .deviceRGB,
        bytesPerRow: 0,
        bitsPerPixel: 0
    ) else { return nil }

    guard let nsContext = NSGraphicsContext(bitmapImageRep: rep) else { return nil }
    NSGraphicsContext.saveGraphicsState()
    NSGraphicsContext.current = nsContext
    defer { NSGraphicsContext.restoreGraphicsState() }

    let ctx = nsContext.cgContext
    ctx.setAllowsAntialiasing(true)
    ctx.setShouldAntialias(true)
    ctx.interpolationQuality = .high
    ctx.scaleBy(x: size / 1024.0, y: size / 1024.0)

    let colorSpace = CGColorSpace(name: CGColorSpace.sRGB) ?? CGColorSpaceCreateDeviceRGB()

    // macOS squircle tile (Apple icon grid: 824x824 centered in 1024x1024)
    let tileRect = CGRect(x: 100, y: 100, width: 824, height: 824)
    let tilePath = CGPath(roundedRect: tileRect, cornerWidth: 186, cornerHeight: 186, transform: nil)

    // Subtle elevation shadow
    ctx.saveGState()
    ctx.setShadow(offset: CGSize(width: 0, height: -18), blur: 32, color: rgba(0, 0, 0, 0.34))
    ctx.addPath(tilePath)
    ctx.setFillColor(rgba(0.11, 0.12, 0.14))
    ctx.fillPath()
    ctx.restoreGState()

    // Clipped graphite tonal surface
    ctx.saveGState()
    ctx.addPath(tilePath)
    ctx.clip()

    if let bgGradient = CGGradient(
        colorsSpace: colorSpace,
        colors: [rgba(0.21, 0.23, 0.26), rgba(0.11, 0.12, 0.145)] as CFArray,
        locations: [0, 1]
    ) {
        ctx.drawLinearGradient(
            bgGradient,
            start: CGPoint(x: 512, y: 924),
            end: CGPoint(x: 512, y: 100),
            options: []
        )
    }

    // Subtle radial specular glow at top center
    if let sheen = CGGradient(
        colorsSpace: colorSpace,
        colors: [rgba(1, 1, 1, 0.075), rgba(1, 1, 1, 0)] as CFArray,
        locations: [0, 1]
    ) {
        ctx.drawRadialGradient(
            sheen,
            startCenter: CGPoint(x: 512, y: 860),
            startRadius: 0,
            endCenter: CGPoint(x: 512, y: 860),
            endRadius: 560,
            options: [.drawsBeforeStartLocation, .drawsAfterEndLocation]
        )
    }
    ctx.restoreGState()

    // Crisp hairline inner rim
    let rimRect = tileRect.insetBy(dx: 4, dy: 4)
    let rimPath = CGPath(roundedRect: rimRect, cornerWidth: 182, cornerHeight: 182, transform: nil)
    ctx.addPath(rimPath)
    ctx.setLineWidth(6)
    ctx.setStrokeColor(rgba(1, 1, 1, 0.11))
    ctx.strokePath()

    // Precision gauge geometry (centered slightly below midpoint for optical balance)
    let center = CGPoint(x: 512, y: 492)
    let radius: CGFloat = 248
    let startAngle: CGFloat = 215 * .pi / 180
    let endAngle: CGFloat = -35 * .pi / 180
    let totalSweep: CGFloat = 250 * .pi / 180
    let fillFraction: CGFloat = 0.66
    let fillEndAngle = startAngle - totalSweep * fillFraction

    // Gauge track
    ctx.saveGState()
    ctx.setLineCap(.round)
    ctx.setLineWidth(50)
    ctx.setStrokeColor(rgba(1, 1, 1, 0.14))
    ctx.addArc(center: center, radius: radius, startAngle: startAngle, endAngle: endAngle, clockwise: true)
    ctx.strokePath()
    ctx.restoreGState()

    // Active gauge arc (calm satin silver-white)
    ctx.saveGState()
    ctx.setLineCap(.round)
    ctx.setLineWidth(50)
    let arcPath = CGMutablePath()
    arcPath.addArc(center: center, radius: radius, startAngle: startAngle, endAngle: fillEndAngle, clockwise: true)
    ctx.addPath(arcPath)
    ctx.replacePathWithStrokedPath()
    ctx.clip()
    if let arcGradient = CGGradient(
        colorsSpace: colorSpace,
        colors: [rgba(0.96, 0.97, 0.99), rgba(0.76, 0.80, 0.86)] as CFArray,
        locations: [0, 1]
    ) {
        ctx.drawLinearGradient(
            arcGradient,
            start: CGPoint(x: 512, y: 780),
            end: CGPoint(x: 512, y: 300),
            options: [.drawsBeforeStartLocation, .drawsAfterEndLocation]
        )
    }
    ctx.restoreGState()

    // Subtle calibration dots inside the dial
    let dotRadius: CGFloat = 180
    for step in 0...4 {
        let angle = startAngle - totalSweep * (CGFloat(step) / 4.0)
        let pt = CGPoint(x: center.x + cos(angle) * dotRadius, y: center.y + sin(angle) * dotRadius)
        let dotSize: CGFloat = step == 2 ? 18 : 14
        ctx.setFillColor(rgba(1, 1, 1, step <= 3 ? 0.34 : 0.18))
        ctx.fillEllipse(in: CGRect(x: pt.x - dotSize / 2, y: pt.y - dotSize / 2, width: dotSize, height: dotSize))
    }

    // Tapered precision needle pointing to the active reading
    let needleLength: CGFloat = 178
    let tip = CGPoint(
        x: center.x + cos(fillEndAngle) * needleLength,
        y: center.y + sin(fillEndAngle) * needleLength
    )
    let perpX = -sin(fillEndAngle)
    let perpY = cos(fillEndAngle)
    let baseHalf: CGFloat = 16
    let tipHalf: CGFloat = 5
    let tailOffset: CGFloat = 34
    let tail = CGPoint(
        x: center.x - cos(fillEndAngle) * tailOffset,
        y: center.y - sin(fillEndAngle) * tailOffset
    )

    let needle = CGMutablePath()
    needle.move(to: CGPoint(x: tail.x + perpX * baseHalf * 0.75, y: tail.y + perpY * baseHalf * 0.75))
    needle.addLine(to: CGPoint(x: tip.x + perpX * tipHalf, y: tip.y + perpY * tipHalf))
    needle.addLine(to: CGPoint(x: tip.x - perpX * tipHalf, y: tip.y - perpY * tipHalf))
    needle.addLine(to: CGPoint(x: tail.x - perpX * baseHalf * 0.75, y: tail.y - perpY * baseHalf * 0.75))
    needle.closeSubpath()

    ctx.saveGState()
    ctx.setShadow(offset: CGSize(width: 0, height: -6), blur: 14, color: rgba(0, 0, 0, 0.45))
    ctx.addPath(needle)
    ctx.setFillColor(rgba(0.95, 0.96, 0.98))
    ctx.fillPath()
    ctx.restoreGState()

    // Center pivot hub
    let outerHub: CGFloat = 68
    ctx.setFillColor(rgba(0.94, 0.95, 0.97))
    ctx.fillEllipse(in: CGRect(x: center.x - outerHub / 2, y: center.y - outerHub / 2, width: outerHub, height: outerHub))
    let innerHub: CGFloat = 32
    ctx.setFillColor(rgba(0.15, 0.17, 0.20))
    ctx.fillEllipse(in: CGRect(x: center.x - innerHub / 2, y: center.y - innerHub / 2, width: innerHub, height: innerHub))

    return rep.representation(using: .png, properties: [:])
}

let sizes: [(String, Int)] = [
    ("icon_16x16.png", 16),
    ("icon_16x16@2x.png", 32),
    ("icon_32x32.png", 32),
    ("icon_32x32@2x.png", 64),
    ("icon_128x128.png", 128),
    ("icon_128x128@2x.png", 256),
    ("icon_256x256.png", 256),
    ("icon_256x256@2x.png", 512),
    ("icon_512x512.png", 512),
    ("icon_512x512@2x.png", 1024),
]

for (name, pixels) in sizes {
    guard let data = renderIcon(pixels: pixels) else {
        fputs("Failed to render \(name)\n", stderr)
        exit(EXIT_FAILURE)
    }
    try data.write(to: iconsetURL.appendingPathComponent(name))
}

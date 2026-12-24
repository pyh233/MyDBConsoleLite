import AppKit

// swift Tools/Icon.swift /path/to/AppIcon.icns (or .iconset for the standalone PNGs)
guard CommandLine.arguments.count == 2 else {
    fputs("Usage: swift Tools/Icon.swift <output.icns|output.iconset>\n", stderr)
    exit(1)
}
let output = URL(fileURLWithPath: CommandLine.arguments[1])
let icns = output.pathExtension.lowercased() == "icns"
let directory = icns ? output.deletingLastPathComponent() : output
try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)

func color(_ rgb: Int, alpha: CGFloat = 1) -> NSColor {
    NSColor(srgbRed: CGFloat(rgb >> 16 & 255) / 255, green: CGFloat(rgb >> 8 & 255) / 255,
            blue: CGFloat(rgb & 255) / 255, alpha: alpha)
}

func drawIcon(_ size: Int) throws -> Data {
    let bitmap = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: size, pixelsHigh: size,
        bitsPerSample: 8, samplesPerPixel: 4, hasAlpha: true, isPlanar: false,
        colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0)!
    let graphics = NSGraphicsContext(bitmapImageRep: bitmap)!
    NSGraphicsContext.saveGraphicsState()
    NSGraphicsContext.current = graphics
    defer { NSGraphicsContext.restoreGraphicsState() }
    let ctx = graphics.cgContext
    ctx.scaleBy(x: CGFloat(size) / 1024, y: CGFloat(size) / 1024)
    let compact = size <= 48

    let face = NSBezierPath()
    face.move(to: NSPoint(x: 512, y: 924))
    for _ in 0..<4 {
        face.line(to: NSPoint(x: 631, y: 924))
        face.curve(to: NSPoint(x: 861, y: 861), controlPoint1: NSPoint(x: 745, y: 924), controlPoint2: NSPoint(x: 809, y: 912))
        face.curve(to: NSPoint(x: 924, y: 631), controlPoint1: NSPoint(x: 912, y: 809), controlPoint2: NSPoint(x: 924, y: 745))
        face.line(to: NSPoint(x: 924, y: 512))
        face.transform(using: AffineTransform(translationByX: -512, byY: -512))
        face.transform(using: AffineTransform(rotationByDegrees: 90))
        face.transform(using: AffineTransform(translationByX: 512, byY: 512))
    }
    face.close()

    func paint(_ shape: NSBezierPath, _ fill: NSColor, shadow: (CGFloat, CGFloat, NSColor)? = nil) {
        ctx.saveGState()
        if let (height, blur, ink) = shadow {
            ctx.setShadow(offset: NSSize(width: 0, height: height), blur: blur, color: ink.cgColor)
        }
        fill.setFill()
        shape.fill()
        ctx.restoreGState()
    }
    func line(_ shape: NSBezierPath, _ width: CGFloat, _ ink: NSColor) {
        shape.lineWidth = width
        shape.lineCapStyle = .round
        shape.lineJoinStyle = .round
        ink.setStroke()
        shape.stroke()
    }
    func shade(_ shape: NSBezierPath, _ colors: [Int], _ angle: CGFloat) {
        NSGradient(colors: colors.map { color($0) })!.draw(in: shape, angle: angle)
    }
    paint(face, color(0x134FC4), shadow: (-15, 24, color(0x081F47, alpha: 0.33)))
    shade(face, [0x3FBDFF, 0x167CF7, 0x1555E0, 0x243EC6], -62)
    line(face, 5, color(0x3878EE, alpha: 0.42))
    ctx.saveGState()
    face.addClip()
    line(face, 14, color(0xFFFFFF, alpha: 0.13))
    ctx.restoreGState()

    let x: CGFloat = 480
    let radius: CGFloat = compact ? 234 : 220
    let side: CGFloat = compact ? 82 : 78
    let top: CGFloat = 710
    let step: CGFloat = 136
    let space: CGFloat = compact ? 36 : 23
    // Round lower edges and parallel elliptical separators keep the cylinder legible at 16 pt.
    func band(_ y: CGFloat) -> NSBezierPath {
        let path = NSBezierPath()
        let bottom = y - step + space
        path.move(to: NSPoint(x: x - radius, y: y))
        path.curve(to: NSPoint(x: x, y: y - side), controlPoint1: NSPoint(x: x - radius, y: y - side * 0.55), controlPoint2: NSPoint(x: x - radius * 0.55, y: y - side))
        path.curve(to: NSPoint(x: x + radius, y: y), controlPoint1: NSPoint(x: x + radius * 0.55, y: y - side), controlPoint2: NSPoint(x: x + radius, y: y - side * 0.55))
        path.line(to: NSPoint(x: x + radius, y: bottom))
        path.curve(to: NSPoint(x: x, y: bottom - side), controlPoint1: NSPoint(x: x + radius, y: bottom - side * 0.55), controlPoint2: NSPoint(x: x + radius * 0.55, y: bottom - side))
        path.curve(to: NSPoint(x: x - radius, y: bottom), controlPoint1: NSPoint(x: x - radius * 0.55, y: bottom - side), controlPoint2: NSPoint(x: x - radius, y: bottom - side * 0.55))
        path.close()
        return path
    }
    let crown = NSBezierPath(ovalIn: NSRect(x: x - radius, y: top - side, width: radius * 2, height: side * 2))
    for offset in 0...2 {
        let tier = band(top - CGFloat(offset) * step)
        if offset == 0 { tier.append(crown); tier.windingRule = .nonZero }
        paint(tier, color(0xFDFEFF), shadow: (-10, 14, color(0x042681, alpha: 0.37)))
        shade(tier, [0xBDDAFC, 0xF8FDFF, 0xECF7FF, 0xD0E6FF, 0x8DBDFF], 0)
        line(tier, 3, color(0xFFFFFF, alpha: 0.37))
    }
    shade(crown, [0xE3F5FF, 0xFFFFFF, 0xF6FBFF], 75)
    line(crown, 6, color(0xFFFFFF, alpha: 0.75))

    let badge = NSBezierPath(roundedRect: NSRect(x: 501, y: 228, width: 319, height: 241), xRadius: 58, yRadius: 58)
    paint(badge, color(0x123994), shadow: (-15, 27, color(0x032672, alpha: 0.46)))
    shade(badge, [0x123575, 0x06194B], -70)
    line(badge, 7, color(0xA5DFFF, alpha: 0.76))
    let caret = NSBezierPath()
    caret.move(to: NSPoint(x: 572, y: 400))
    caret.line(to: NSPoint(x: 629, y: 348))
    caret.line(to: NSPoint(x: 572, y: 298))
    line(caret, compact ? 43 : 32, .white)
    let under = NSBezierPath()
    under.move(to: NSPoint(x: 675, y: 298))
    under.line(to: NSPoint(x: 749, y: 298))
    line(under, compact ? 38 : 29, color(0x61EAFB))
    return bitmap.representation(using: .png, properties: [:])!
}

func chunk(_ identifier: String, _ payload: Data) -> Data {
    var bytes = Data(identifier.utf8)
    withUnsafeBytes(of: UInt32(payload.count + 8).bigEndian) { bytes.append(contentsOf: $0) }
    bytes.append(payload)
    return bytes
}

let formats = [(16, "icp4", "ic11"), (32, "icp5", "ic12"), (128, "ic07", "ic13"),
               (256, "ic08", "ic14"), (512, "ic09", "ic10")]
var iconData = Data()
for (points, normal, retina) in formats {
    for scale in [1, 2] {
        let png = try drawIcon(points * scale)
        if icns {
            iconData.append(chunk(scale == 1 ? normal : retina, png))
        } else {
            let suffix = scale == 1 ? "" : "@2x"
            let name = "icon_\(points)x\(points)\(suffix).png"
            try png.write(to: directory.appendingPathComponent(name))
        }
    }
}
if icns { try chunk("icns", iconData).write(to: output, options: .atomic) }

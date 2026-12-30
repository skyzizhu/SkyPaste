import AppKit
import ImageIO
import CoreImage
import CoreText

enum ImageAnnotationColor: CaseIterable {
    case black
    case red
    case yellow
    case blue
    case green

    var nsColor: NSColor {
        switch self {
        case .black: .black
        case .red: .systemRed
        case .yellow: .systemYellow
        case .blue: .systemBlue
        case .green: .systemGreen
        }
    }

    var localizationKey: String {
        switch self {
        case .black: "preview.annotation_black"
        case .red: "preview.annotation_red"
        case .yellow: "preview.annotation_yellow"
        case .blue: "preview.annotation_blue"
        case .green: "preview.annotation_green"
        }
    }
}

enum ImageAnnotationTool: String, CaseIterable {
    case pen, rectangle, ellipse, arrow, text, mosaic, blur, crop

    var titleKey: String { "preview.mark_\(rawValue)" }

    var symbol: String {
        switch self {
        case .pen: "pencil"
        case .rectangle: "rectangle"
        case .ellipse: "oval"
        case .arrow: "arrow.up.right"
        case .text: "textformat"
        case .mosaic: "square.grid.3x3.fill"
        case .blur: "drop"
        case .crop: "crop"
        }
    }

    var isFilter: Bool { self == .mosaic || self == .blur }
    var usesRegion: Bool { isFilter || self == .crop }
}

struct ImageAnnotationStroke: Equatable {
    // Always normalized to the visible image at this step, with a top-left origin.
    let points: [CGPoint]
    let color: ImageAnnotationColor
    let widthFraction: CGFloat
    var tool: ImageAnnotationTool = .pen
    var text = ""

    func region(in size: CGSize) -> CGRect {
        guard let first = points.first, let last = points.last else { return .zero }
        return CGRect(x: min(first.x, last.x) * size.width, y: min(first.y, last.y) * size.height,
                      width: abs(first.x - last.x) * size.width, height: abs(first.y - last.y) * size.height)
    }

    // Both the flipped AppKit overlay and the PNG renderer call this with a bottom-left context.
    func draw(in context: CGContext, size: CGSize) {
        guard let first = points.first, let last = points.last else { return }
        func convert(_ p: CGPoint) -> CGPoint {
            CGPoint(x: p.x * size.width, y: (1 - p.y) * size.height)
        }
        let start = convert(first)
        let end = convert(last)
        let width = max(0.25, min(size.width, size.height) * widthFraction)
        let rect = region(in: size)
        let box = CGRect(x: rect.minX, y: size.height - rect.maxY, width: rect.width, height: rect.height)
        context.saveGState()
        defer { context.restoreGState() }
        context.setLineWidth(width)
        context.setLineCap(.round)
        context.setLineJoin(.round)
        context.setStrokeColor(color.nsColor.cgColor)
        context.setFillColor(color.nsColor.cgColor)
        switch tool {
        case .pen:
            if points.count == 1 {
                context.fillEllipse(in: CGRect(x: start.x - width / 2, y: start.y - width / 2, width: width, height: width))
                return
            }
            context.beginPath()
            context.move(to: start)
            for point in points.dropFirst() { context.addLine(to: convert(point)) }
            context.strokePath()
        case .rectangle:
            context.stroke(box)
        case .ellipse:
            context.strokeEllipse(in: box)
        case .arrow:
            let dx = end.x - start.x, dy = end.y - start.y
            let length = hypot(dx, dy)
            guard length > 0 else { return }
            let factor = min(0.55, 4 * width / length)
            let back = CGPoint(x: end.x - dx * factor, y: end.y - dy * factor)
            context.beginPath()
            context.move(to: start)
            context.addLine(to: end)
            context.addLine(to: CGPoint(x: back.x + dy * factor * 0.55, y: back.y - dx * factor * 0.55))
            context.move(to: end)
            context.addLine(to: CGPoint(x: back.x - dy * factor * 0.55, y: back.y + dx * factor * 0.55))
            context.strokePath()
        case .text:
            let label = NSAttributedString(string: text, attributes: [
                .font: NSFont.systemFont(ofSize: width * 6, weight: .semibold), .foregroundColor: color.nsColor
            ])
            let line = CTLineCreateWithAttributedString(label)
            var ascent: CGFloat = 0, descent: CGFloat = 0
            let length = CGFloat(CTLineGetTypographicBounds(line, &ascent, &descent, nil))
            context.textMatrix = .identity
            context.textPosition = CGPoint(x: max(0, min(size.width - length, start.x)),
                                           y: max(descent, start.y - ascent))
            CTLineDraw(line, context)
        case .mosaic, .blur, .crop:
            if tool == .crop {
                context.addRect(CGRect(origin: .zero, size: size))
                context.addRect(box)
                context.setFillColor(CGColor(gray: 0, alpha: 0.45))
                context.fillPath(using: .evenOdd)
            }
            context.setStrokeColor(CGColor(gray: 1, alpha: 1))
            context.stroke(box, width: 3)
            context.setStrokeColor(NSColor.systemBlue.cgColor)
            context.stroke(box, width: 1.5)
        }
    }
}

enum ImageAnnotationRenderer {
    private static let maximumExportPixels = 24_000_000.0

    static func pngData(for image: NSImage, strokes: [ImageAnnotationStroke]) -> Data? {
        guard let source = image.cgImage(forProposedRect: nil, context: nil, hints: nil) else { return nil }
        return pngData(for: source, strokes: strokes)
    }

    static func pngData(for imageData: Data, strokes: [ImageAnnotationStroke]) -> Data? {
        guard let source = CGImageSourceCreateWithData(imageData as CFData, nil) else { return nil }
        return pngData(for: source, strokes: strokes)
    }

    static func pngData(for imageURL: URL, strokes: [ImageAnnotationStroke]) -> Data? {
        let didStartAccess = imageURL.startAccessingSecurityScopedResource()
        defer {
            if didStartAccess {
                imageURL.stopAccessingSecurityScopedResource()
            }
        }
        guard let source = CGImageSourceCreateWithURL(imageURL as CFURL, nil) else { return nil }
        return pngData(for: source, strokes: strokes)
    }

    private static func pngData(for source: CGImageSource, strokes: [ImageAnnotationStroke]) -> Data? {
        let properties = CGImageSourceCopyPropertiesAtIndex(source, 0, nil) as? [CFString: Any]
        let width = properties?[kCGImagePropertyPixelWidth] as? Int ?? 0
        let height = properties?[kCGImagePropertyPixelHeight] as? Int ?? 0
        let orientation = properties?[kCGImagePropertyOrientation] as? Int ?? 1
        let pixelCount = Double(width) * Double(height)
        let image: CGImage?
        if width > 0, height > 0, pixelCount > maximumExportPixels || orientation != 1 {
            let ratio = min(1, sqrt(maximumExportPixels / max(pixelCount, 1)))
            let maximumDimension = max(1, Int(Double(max(width, height)) * ratio))
            let options: [CFString: Any] = [
                kCGImageSourceCreateThumbnailFromImageAlways: true,
                kCGImageSourceCreateThumbnailWithTransform: true,
                kCGImageSourceThumbnailMaxPixelSize: maximumDimension
            ]
            image = CGImageSourceCreateThumbnailAtIndex(source, 0, options as CFDictionary)
        } else {
            image = CGImageSourceCreateImageAtIndex(source, 0, nil)
        }
        guard let image else { return nil }
        return pngData(for: image, strokes: strokes)
    }

    private static let filters = CIContext(options: [.cacheIntermediates: false])

    private static func canvas(for image: CGImage) -> CGContext? {
        guard let context = CGContext(data: nil, width: image.width, height: image.height,
                                      bitsPerComponent: 8, bytesPerRow: 0, space: CGColorSpaceCreateDeviceRGB(),
                                      bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) else { return nil }
        context.draw(image, in: CGRect(x: 0, y: 0, width: image.width, height: image.height))
        return context
    }

    private static func pngData(for source: CGImage, strokes: [ImageAnnotationStroke]) -> Data? {
        guard !Task<Never, Never>.isCancelled, var context = canvas(for: source) else { return nil }
        for stroke in strokes {
            guard !Task<Never, Never>.isCancelled else { return nil }
            let size = CGSize(width: context.width, height: context.height)
            guard stroke.tool.usesRegion else {
                stroke.draw(in: context, size: size)
                continue
            }
            let rect = stroke.region(in: size).integral.intersection(CGRect(origin: .zero, size: size))
            guard !rect.isEmpty, let patch = context.makeImage()?.cropping(to: rect) else { return nil }
            if stroke.tool == .crop {
                guard let cropped = canvas(for: patch) else { return nil }
                context = cropped
                continue
            }

            let input = CIImage(cgImage: patch)
            let strength = min(512, max(2, min(size.width, size.height) * stroke.widthFraction * 3))
            let filtered: CIImage
            if stroke.tool == .blur {
                filtered = input.clampedToExtent().applyingFilter("CIGaussianBlur", parameters: [
                    kCIInputRadiusKey: strength / 2
                ])
            } else {
                filtered = input.clampedToExtent().applyingFilter("CIPixellate", parameters: [
                    kCIInputScaleKey: strength, kCIInputCenterKey: CIVector(x: rect.width / 2, y: rect.height / 2)
                ])
            }
            guard let result = filters.createCGImage(filtered, from: input.extent) else { return nil }
            context.saveGState()
            context.setBlendMode(.copy)
            context.draw(result, in: CGRect(x: rect.minX, y: size.height - rect.maxY, width: rect.width, height: rect.height))
            context.restoreGState()
        }

        guard let rendered = context.makeImage() else { return nil }
        let data = NSMutableData()
        guard let destination = CGImageDestinationCreateWithData(data, "public.png" as CFString, 1, nil) else {
            return nil
        }
        CGImageDestinationAddImage(destination, rendered, nil)
        guard CGImageDestinationFinalize(destination) else { return nil }
        return data as Data
    }
}

final class ImageAnnotationCanvasView: NSView {
    var strokes: [ImageAnnotationStroke] = [] {
        didSet { needsDisplay = true }
    }
    var color: ImageAnnotationColor = .red
    var strokeWidth: CGFloat = 4
    var tool: ImageAnnotationTool = .pen {
        didSet { if oldValue != tool { resetGesture() } }
    }
    var text = ""
    var isEditing = false {
        didSet {
            window?.invalidateCursorRects(for: self)
            resetGesture()
        }
    }
    var onStrokeCompleted: ((ImageAnnotationStroke) -> Void)?
    private var activePoints: [CGPoint] = []

    override var isFlipped: Bool { true }
    override var acceptsFirstResponder: Bool { isEditing }

    override func hitTest(_ point: NSPoint) -> NSView? {
        isEditing ? super.hitTest(point) : nil
    }

    override func resetCursorRects() {
        if isEditing { addCursorRect(bounds, cursor: .crosshair) }
    }

    private var draft: ImageAnnotationStroke {
        let zoom = enclosingScrollView?.magnification ?? 1
        return ImageAnnotationStroke(points: activePoints, color: color,
                                     widthFraction: strokeWidth / max(min(bounds.width, bounds.height) * zoom, 1),
                                     tool: tool, text: text.trimmingCharacters(in: .whitespacesAndNewlines))
    }

    override func draw(_ dirtyRect: NSRect) {
        super.draw(dirtyRect)
        guard let context = NSGraphicsContext.current?.cgContext else { return }
        context.saveGState()
        defer { context.restoreGState() }
        context.clip(to: bounds)
        context.translateBy(x: 0, y: bounds.height)
        context.scaleBy(x: 1, y: -1)
        for stroke in strokes { stroke.draw(in: context, size: bounds.size) }
        if !activePoints.isEmpty { draft.draw(in: context, size: bounds.size) }
    }

    private func resetGesture() {
        activePoints.removeAll()
        needsDisplay = true
    }

    override func cancelOperation(_ sender: Any?) {
        if activePoints.isEmpty { super.cancelOperation(sender) }
        else { resetGesture() }
    }

    override func mouseDown(with event: NSEvent) {
        guard isEditing else { return }
        window?.makeFirstResponder(self)
        activePoints = [normalizedPoint(for: event)]
        needsDisplay = true
    }

    override func mouseDragged(with event: NSEvent) {
        guard let last = activePoints.last else { return }
        var point = normalizedPoint(for: event)
        if (tool == .rectangle || tool == .ellipse), event.modifierFlags.contains(.shift),
           let origin = activePoints.first, bounds.width > 0, bounds.height > 0 {
            let dx = (point.x - origin.x) * bounds.width
            let dy = (point.y - origin.y) * bounds.height
            let side = min(abs(dx), abs(dy))
            point.x = origin.x + (dx < 0 ? -side : side) / bounds.width
            point.y = origin.y + (dy < 0 ? -side : side) / bounds.height
        }
        guard point != last else { return }
        if tool == .text { activePoints = [point] }
        else if tool == .pen || activePoints.count == 1 { activePoints.append(point) }
        else { activePoints[1] = point }
        needsDisplay = true
    }

    override func mouseUp(with event: NSEvent) {
        guard !activePoints.isEmpty else { return }
        mouseDragged(with: event)
        let completed = draft
        resetGesture()
        let rect = completed.region(in: bounds.size)
        switch tool {
        case .pen: break
        case .text: guard !completed.text.isEmpty else { return }
        case .arrow: guard hypot(rect.width, rect.height) > 0 else { return }
        default: guard rect.width > 0, rect.height > 0 else { return }
        }
        onStrokeCompleted?(completed)
    }

    private func normalizedPoint(for event: NSEvent) -> CGPoint {
        let point = convert(event.locationInWindow, from: nil)
        return CGPoint(
            x: min(max(point.x / max(bounds.width, 1), 0), 1),
            y: min(max(point.y / max(bounds.height, 1), 0), 1)
        )
    }
}

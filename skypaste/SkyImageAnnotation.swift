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

    // Use one layout for drawing, hit testing and dragging, including edge clamping.
    func textLayout(in size: CGSize) -> (line: CTLine, frame: CGRect, baseline: CGPoint)? {
        guard tool == .text, let first = points.first, !text.isEmpty else { return nil }
        let width = max(0.25, min(size.width, size.height) * widthFraction)
        let label = NSAttributedString(string: text, attributes: [
            .font: NSFont.systemFont(ofSize: width * 6, weight: .semibold), .foregroundColor: color.nsColor
        ])
        let line = CTLineCreateWithAttributedString(label)
        var ascent: CGFloat = 0, descent: CGFloat = 0
        let length = CGFloat(CTLineGetTypographicBounds(line, &ascent, &descent, nil))
        let frame = CGRect(x: max(0, min(size.width - length, first.x * size.width)),
                           y: max(0, min(size.height - ascent - descent, first.y * size.height)),
                           width: length, height: ascent + descent)
        return (line, frame, CGPoint(x: frame.minX, y: size.height - frame.minY - ascent))
    }

    func movedText(to point: CGPoint) -> Self {
        Self(points: [point], color: color, widthFraction: widthFraction, tool: .text, text: text)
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
            guard let layout = textLayout(in: size) else { return }
            context.textMatrix = .identity
            context.textPosition = layout.baseline
            CTLineDraw(layout.line, context)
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
        ImageFileAccess.withReadableFile(at: imageURL) {
            guard let source = CGImageSourceCreateWithURL(imageURL as CFURL, nil) else { return nil }
            return pngData(for: source, strokes: strokes)
        }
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
        guard !Task.isCancelled, let image else { return nil }
        return pngData(for: image, strokes: strokes)
    }

    private static let filters = CIContext(options: [.cacheIntermediates: false])

    private static func canvas(for image: CGImage, width: Int? = nil, height: Int? = nil) -> CGContext? {
        guard let context = CGContext(data: nil, width: width ?? image.width, height: height ?? image.height,
                                      bitsPerComponent: 8, bytesPerRow: 0, space: CGColorSpaceCreateDeviceRGB(),
                                      bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) else { return nil }
        if width != nil { context.interpolationQuality = .high }
        context.draw(image, in: CGRect(x: 0, y: 0, width: context.width, height: context.height))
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

            let strength = min(512, max(2, min(size.width, size.height) * stroke.widthFraction * 3))
            let result: CGImage
            if stroke.tool == .blur {
                let input = CIImage(cgImage: patch)
                let filtered = input.clampedToExtent().applyingFilter("CIGaussianBlur", parameters: [
                    kCIInputRadiusKey: strength / 2
                ])
                guard let blurred = filters.createCGImage(filtered, from: input.extent) else { return nil }
                result = blurred
            } else {
                // Downsample the entire selection so thin marks between pixel centers aren't skipped.
                let columns = max(1, Int((rect.width / strength).rounded()))
                let rows = max(1, Int((rect.height / strength).rounded()))
                guard let blocks = canvas(for: patch, width: columns, height: rows)?.makeImage() else { return nil }
                result = blocks
            }
            context.saveGState()
            if stroke.tool == .mosaic { context.interpolationQuality = .none }
            context.setBlendMode(.copy)
            context.draw(result, in: CGRect(x: rect.minX, y: size.height - rect.maxY, width: rect.width, height: rect.height))
            context.restoreGState()
        }

        guard !Task.isCancelled, let rendered = context.makeImage() else { return nil }
        let data = NSMutableData()
        guard let destination = CGImageDestinationCreateWithData(data, "public.png" as CFString, 1, nil) else {
            return nil
        }
        CGImageDestinationAddImage(destination, rendered, nil)
        guard !Task.isCancelled, CGImageDestinationFinalize(destination), !Task.isCancelled else { return nil }
        return data as Data
    }
}

final class ImageAnnotationCanvasView: NSView {
    var strokes: [ImageAnnotationStroke] = [] {
        didSet {
            if tool == .text, isEditing, strokes.count == oldValue.count + 1, strokes.last?.tool == .text {
                selectedText = strokes.count - 1
            } else if let index = selectedText, !strokes.indices.contains(index) || strokes[index].tool != .text {
                selectedText = nil
            }
            resetGesture()
        }
    }
    var color: ImageAnnotationColor = .red
    var strokeWidth: CGFloat = 4
    var tool: ImageAnnotationTool = .pen {
        didSet { if oldValue != tool { selectedText = nil; resetGesture() } }
    }
    var text = ""
    var isEditing = false {
        didSet { if oldValue != isEditing { selectedText = nil; resetGesture() } }
    }
    var onStrokeCompleted: ((ImageAnnotationStroke) -> Void)?
    var onTextEdited: ((Int, ImageAnnotationStroke) -> Void)?
    private var selectedText: Int?
    private var lastSelectionZoom: CGFloat = 1

    func refreshSelectionScale() {
        guard lastSelectionZoom != zoom else { return }
        lastSelectionZoom = zoom
        guard selectedText != nil else { return }
        needsDisplay = true
        window?.invalidateCursorRects(for: self)
    }

    private var activePoints: [CGPoint] = []
    private struct TextDrag {
        let index: Int
        let start: CGPoint
        let selection: TextAnnotationSelection
        let resizing: Bool
        var preview: ImageAnnotationStroke?
    }
    private var textDrag: TextDrag?

    override var isFlipped: Bool { true }
    override var mouseDownCanMoveWindow: Bool { false }
    override var acceptsFirstResponder: Bool { isEditing }

    override func hitTest(_ point: NSPoint) -> NSView? {
        isEditing ? super.hitTest(point) : nil
    }

    private var zoom: CGFloat { enclosingScrollView?.magnification ?? 1 }

    private var selection: TextAnnotationSelection? {
        guard isEditing, tool == .text, let index = selectedText, strokes.indices.contains(index),
              let frame = (textDrag?.preview ?? strokes[index]).textLayout(in: bounds.size)?.frame else { return nil }
        return TextAnnotationSelection(frame: frame, bounds: bounds, zoom: zoom)
    }

    override func resetCursorRects() {
        guard isEditing else { return }
        addCursorRect(bounds, cursor: .crosshair)
        if tool == .text {
            for stroke in strokes {
                if let frame = stroke.textLayout(in: bounds.size)?.frame {
                    addCursorRect(frame.intersection(bounds), cursor: .openHand)
                }
            }
            if let selection {
                let cursor = NSCursor.frameResize(position: .bottomRight, directions: [.inward, .outward])
                addCursorRect(selection.hitArea.intersection(bounds), cursor: cursor)
            }
        }
    }

    private var draft: ImageAnnotationStroke {
        return ImageAnnotationStroke(points: activePoints, color: color,
                                     widthFraction: strokeWidth / max(min(bounds.width, bounds.height) * zoom, 1),
                                     tool: tool, text: text.trimmingCharacters(in: .whitespacesAndNewlines))
    }

    override func draw(_ dirtyRect: NSRect) {
        super.draw(dirtyRect)
        guard let context = NSGraphicsContext.current?.cgContext else { return }
        context.saveGState()
        context.clip(to: bounds)
        context.translateBy(x: 0, y: bounds.height)
        context.scaleBy(x: 1, y: -1)
        for (index, stroke) in strokes.enumerated() {
            if let drag = textDrag, drag.index == index, let preview = drag.preview {
                preview.draw(in: context, size: bounds.size)
            } else {
                stroke.draw(in: context, size: bounds.size)
            }
        }
        if !activePoints.isEmpty { draft.draw(in: context, size: bounds.size) }
        context.restoreGState()
        selection?.draw(in: context)
    }

    private func resetGesture() {
        activePoints.removeAll()
        textDrag = nil
        window?.invalidateCursorRects(for: self)
        needsDisplay = true
    }

    override func cancelOperation(_ sender: Any?) {
        if textDrag == nil { selectedText = nil }
        resetGesture()
    }

    override func mouseDown(with event: NSEvent) {
        guard isEditing else { return }
        window?.makeFirstResponder(self)
        if tool == .text {
            let point = convert(event.locationInWindow, from: nil)
            if let index = selectedText, let selection, selection.hitArea.contains(point) {
                textDrag = TextDrag(index: index, start: point, selection: selection, resizing: true)
                return
            }
            selectedText = nil
            resetGesture()
            for index in strokes.indices.reversed() {
                guard let frame = strokes[index].textLayout(in: bounds.size)?.frame,
                      frame.insetBy(dx: -3 / zoom, dy: -3 / zoom).contains(point) else { continue }
                selectedText = index
                let box = TextAnnotationSelection(frame: frame, bounds: bounds, zoom: zoom)
                textDrag = TextDrag(index: index, start: point, selection: box, resizing: false)
                window?.invalidateCursorRects(for: self)
                return
            }
            guard !text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else { return }
        }
        activePoints = [normalizedPoint(for: event)]
        needsDisplay = true
    }

    override func mouseDragged(with event: NSEvent) {
        if let drag = textDrag, bounds.width > 0, bounds.height > 0 {
            let point = convert(event.locationInWindow, from: nil)
            let delta = CGPoint(x: point.x - drag.start.x, y: point.y - drag.start.y)
            let frame = drag.selection.frame
            let stroke = strokes[drag.index]
            if hypot(delta.x, delta.y) * zoom < 1 {
                textDrag?.preview = nil
            } else if drag.resizing {
                textDrag?.preview = drag.selection.resized(stroke, by: delta, in: bounds.size)
            } else {
                textDrag?.preview = stroke.movedText(to: CGPoint(
                    x: max(0, min(bounds.width - frame.width, frame.minX + delta.x)) / bounds.width,
                    y: max(0, min(bounds.height - frame.height, frame.minY + delta.y)) / bounds.height
                ))
            }
            needsDisplay = true
            return
        }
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
        if textDrag != nil {
            defer { resetGesture() }
            guard textDrag?.preview != nil else { return }
            mouseDragged(with: event)
            guard let drag = textDrag, let preview = drag.preview,
                  let result = preview.textLayout(in: bounds.size)?.frame else { return }
            let original = drag.selection.frame
            if hypot(result.maxX - original.maxX, result.maxY - original.maxY) * zoom > 0.5 {
                onTextEdited?(drag.index, preview)
            }
            return
        }
        guard !activePoints.isEmpty else { return }
        mouseDragged(with: event)
        let completed = draft
        resetGesture()
        let rect = completed.region(in: bounds.size)
        switch tool {
        case .pen: break
        case .text:
            guard !completed.text.isEmpty else { return }
            text = ""
        case .arrow: guard hypot(rect.width, rect.height) > 0 else { return }
        case .crop, .mosaic, .blur:
            // Don't crop a whole image to a few pixels on an accidental click and slight jitter.
            guard rect.width * zoom >= 3, rect.height * zoom >= 3 else { return }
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

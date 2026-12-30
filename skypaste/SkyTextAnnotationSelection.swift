import AppKit

/// Canvas-only affordances. Neither the outline nor the handle is part of the exported stroke.
struct TextAnnotationSelection {
    let frame: CGRect
    let outline: CGRect
    let handle: CGRect
    let zoom: CGFloat

    init(frame: CGRect, bounds: CGRect, zoom: CGFloat) {
        self.frame = frame
        self.zoom = zoom
        let padding = 3 / zoom
        let rect = frame.insetBy(dx: -padding, dy: -padding).intersection(bounds)
        outline = rect
        let radius = min(5 / zoom, min(bounds.width, bounds.height) / 2)
        let x = min(rect.maxX, bounds.maxX - radius)
        let y = min(rect.maxY, bounds.maxY - radius)
        handle = CGRect(x: x - radius, y: y - radius, width: radius * 2, height: radius * 2)
    }

    var hitArea: CGRect { handle.insetBy(dx: -4 / zoom, dy: -4 / zoom) }

    func draw(in context: CGContext) {
        context.saveGState()
        defer { context.restoreGState() }
        let color = NSColor.controlAccentColor.cgColor
        context.setStrokeColor(CGColor(gray: 1, alpha: 0.85))
        context.stroke(outline, width: 2.5 / zoom)
        context.setStrokeColor(color)
        context.stroke(outline, width: 1.25 / zoom)
        context.setFillColor(color)
        context.fillEllipse(in: handle)
        context.setStrokeColor(CGColor(gray: 1, alpha: 1))
        context.setLineWidth(1.5 / zoom)
        context.strokeEllipse(in: handle)
    }

    func resized(_ stroke: ImageAnnotationStroke, by delta: CGPoint, in size: CGSize) -> ImageAnnotationStroke {
        // Project the drag onto the original diagonal to scale the glyphs without stretching them.
        let w = frame.width, h = frame.height
        guard w > 0, h > 0, size.width > 0, size.height > 0 else { return stroke }
        let scale = 1 + (delta.x * w + delta.y * h) / (w * w + h * h)
        let availableWidth = size.width - frame.minX
        let availableHeight = size.height - frame.minY
        let minimum = min(1, 10 / (h * zoom))
        let maximum = min(availableWidth / w, availableHeight / h)
        var fraction = stroke.widthFraction * min(maximum, max(minimum, scale))
        let anchor = CGPoint(x: frame.minX / size.width, y: frame.minY / size.height)

        // Core Text metrics are not exactly linear across optical font sizes.
        for _ in 0..<3 {
            let candidate = ImageAnnotationStroke(points: [anchor], color: stroke.color,
                                                   widthFraction: fraction, tool: .text, text: stroke.text)
            guard let measured = candidate.textLayout(in: size)?.frame else { break }
            if measured.width <= availableWidth + 0.01 && measured.height <= availableHeight + 0.01 {
                return candidate
            }
            fraction *= min(availableWidth / measured.width, availableHeight / measured.height) * 0.995
        }
        return stroke
    }
}

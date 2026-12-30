import AppKit
import SwiftUI
import Testing
@testable import SkyPaste

@MainActor
struct SkyImageAnnotationRegressionTests {
    @Test func switchingToolsKeepsTheCanvasHeightStable() throws {
        for scheme in [ColorScheme.light, .dark] {
            let sizes = ImageAnnotationTool.allCases.map { tool in
                let toolbar = ImageAnnotationToolbarView(
                    tool: .constant(tool), text: .constant(""), color: .constant(.red), strokeWidth: .constant(4),
                    canUndo: true, canRedo: false, canClear: true, onUndo: {}, onRedo: {}, onClear: {}
                )
                return NSHostingView(rootView: toolbar.frame(width: 760).environment(\.colorScheme, scheme)).fittingSize
            }
            let first = try #require(sizes.first)
            #expect(first.height > 0 && first.height < 90)
            #expect(sizes.allSatisfy { $0.height == first.height })
        }
    }

    private func blankPNG() throws -> Data {
        let bitmap = try #require(NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: 160, pixelsHigh: 120,
            bitsPerSample: 8, samplesPerPixel: 4, hasAlpha: true, isPlanar: false,
            colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0))
        memset(try #require(bitmap.bitmapData), 0, bitmap.bytesPerRow * bitmap.pixelsHigh)
        return try #require(bitmap.representation(using: .png, properties: [:]))
    }

    private func waitUntilReady(_ session: ImageAnnotationSession) async throws {
        for _ in 0..<300 {
            if !session.isRendering { break }
            try await Task.sleep(for: .milliseconds(10))
        }
        try #require(!session.isRendering && !session.exportFailed)
    }

    @Test func shapesUseScreenCoordinatesAndSmallAccidentalCropsAreIgnored() throws {
        let frame = NSRect(x: 0, y: 0, width: 400, height: 200)
        let window = NSWindow(contentRect: frame, styleMask: .borderless, backing: .buffered, defer: false)
        let canvas = ImageAnnotationCanvasView(frame: frame)
        window.contentView = canvas
        canvas.isEditing = true
        var marks: [ImageAnnotationStroke] = []
        canvas.onStrokeCompleted = { marks.append($0) }
        func event(_ type: NSEvent.EventType, _ x: CGFloat, _ y: CGFloat) throws -> NSEvent {
            try #require(NSEvent.mouseEvent(with: type, location: canvas.convert(CGPoint(x: x, y: y), to: nil),
                modifierFlags: [.shift], timestamp: 0, windowNumber: window.windowNumber,
                context: nil, eventNumber: 0, clickCount: 1, pressure: 1))
        }
        for tool in [ImageAnnotationTool.rectangle, .ellipse] {
            canvas.tool = tool
            canvas.mouseDown(with: try event(.leftMouseDown, 180, 150))
            canvas.mouseDragged(with: try event(.leftMouseDragged, 60, 100))
            canvas.mouseUp(with: try event(.leftMouseUp, 60, 100))
            let shape = try #require(marks.last)
            #expect(shape.tool == tool)
            #expect(shape.region(in: frame.size) == CGRect(x: 130, y: 100, width: 50, height: 50))
        }
        for tool in [ImageAnnotationTool.crop, .mosaic, .blur] {
            canvas.tool = tool
            canvas.mouseDown(with: try event(.leftMouseDown, 40, 40))
            canvas.mouseUp(with: try event(.leftMouseUp, 41, 41))
        }
        #expect(marks.count == 2)
    }

    @Test func topLeftFiltersDoNotMirrorOrAlterPixelsOutsideTheSelection() throws {
        let source = try blankPNG()
        let dot = ImageAnnotationStroke(points: [CGPoint(x: 0.25, y: 0.25)], color: .black, widthFraction: 0.09)
        let other = ImageAnnotationStroke(points: [CGPoint(x: 0.25, y: 0.75)], color: .black, widthFraction: 0.09)
        for tool in [ImageAnnotationTool.mosaic, .blur] {
            let filter = ImageAnnotationStroke(points: [.zero, CGPoint(x: 0.5, y: 0.5)],
                                               color: .black, widthFraction: 0.08, tool: tool)
            let data = try #require(ImageAnnotationRenderer.pngData(for: source, strokes: [dot, other, filter]))
            let output = try #require(NSBitmapImageRep(data: data))
            let top = try #require(output.colorAt(x: 40, y: 30))
            let bottom = try #require(output.colorAt(x: 40, y: 90))
            #expect(top.alphaComponent < 0.9)
            #expect(bottom.alphaComponent > 0.99)
            #expect(output.colorAt(x: 105, y: 30)?.alphaComponent == 0)
        }
    }

    @Test func filePreviewUsesCachedCropAndExportsOnlyTheLatestRevision() async throws {
        let url = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString + ".png")
        try blankPNG().write(to: url)
        defer { try? FileManager.default.removeItem(at: url) }
        let item = ClipboardItem(content: .fileURLs(urls: [url], pasteboardPayload: nil), fingerprint: url.path)
        let editor = ImageAnnotationSession()
        let crop = ImageAnnotationStroke(points: [.zero, CGPoint(x: 0.5, y: 0.5)],
                                         color: .black, widthFraction: 0.1, tool: .crop)
        editor.add(crop, to: item)
        try await waitUntilReady(editor)
        try FileManager.default.removeItem(at: url)
        editor.add(crop, to: item)
        try await waitUntilReady(editor)
        let second = try #require(editor.dragItem(item)?.previewImageData)
        let bitmap = try #require(NSBitmapImageRep(data: second))
        #expect(bitmap.pixelsWide == 40 && bitmap.pixelsHigh == 30)

        let mark = ImageAnnotationStroke(points: [CGPoint(x: 0.5, y: 0.5)], color: .green, widthFraction: 0.2)
        var staleActionFired = false
        editor.add(mark, to: item)
        editor.perform(item) { _ in staleActionFired = true }
        editor.undo(item)
        #expect(editor.dragItem(item)?.previewImageData == second)
        editor.redo(item)
        #expect(editor.dragItem(item) == nil)
        var copied: ClipboardItem?
        editor.perform(item) { copied = $0 }
        try await waitUntilReady(editor)
        for _ in 0..<100 where copied == nil { try await Task.sleep(for: .milliseconds(5)) }
        let exported = try #require(copied?.previewImageData)
        #expect(!staleActionFired)
        #expect(exported == editor.dragItem(item)?.previewImageData)
        let edited = try #require(NSBitmapImageRep(data: exported))
        #expect(edited.colorAt(x: 20, y: 15)?.alphaComponent == 1)
    }
}

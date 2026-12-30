import AppKit
import Testing
@testable import SkyPaste

@MainActor
struct SkyTextAnnotationTests {
    @Test func placingOnceAndDraggingMovesOnlyTheExistingLabel() throws {
        let frame = NSRect(x: 0, y: 0, width: 400, height: 200)
        let window = NSWindow(contentRect: frame, styleMask: .borderless, backing: .buffered, defer: false)
        let canvas = ImageAnnotationCanvasView(frame: frame)
        window.contentView = canvas
        canvas.isEditing = true
        canvas.tool = .text
        canvas.text = "SkyPaste"
        var added: [ImageAnnotationStroke] = []
        var moves: [(Int, ImageAnnotationStroke)] = []
        canvas.onStrokeCompleted = { added.append($0) }
        canvas.onTextEdited = { moves.append(($0, $1)) }

        func event(_ type: NSEvent.EventType, _ x: CGFloat, _ y: CGFloat) throws -> NSEvent {
            try #require(NSEvent.mouseEvent(with: type, location: canvas.convert(CGPoint(x: x, y: y), to: nil),
                modifierFlags: [], timestamp: 0, windowNumber: window.windowNumber, context: nil,
                eventNumber: 0, clickCount: 1, pressure: 1))
        }

        canvas.mouseDown(with: try event(.leftMouseDown, 40, 20))
        canvas.mouseUp(with: try event(.leftMouseUp, 40, 20))
        #expect(added.count == 1)
        #expect(canvas.text.isEmpty)
        canvas.strokes = added
        canvas.mouseDown(with: try event(.leftMouseDown, 320, 160))
        canvas.mouseUp(with: try event(.leftMouseUp, 320, 160))
        canvas.mouseDown(with: try event(.leftMouseDown, 60, 30))
        canvas.mouseUp(with: try event(.leftMouseUp, 60, 30))
        #expect(added.count == 1)
        #expect(moves.isEmpty)

        canvas.cancelOperation(nil)
        canvas.mouseDown(with: try event(.leftMouseDown, 60, 30))
        canvas.mouseDragged(with: try event(.leftMouseDragged, 160, 80))
        canvas.cancelOperation(nil)
        canvas.mouseUp(with: try event(.leftMouseUp, 160, 80))
        #expect(moves.isEmpty)

        canvas.mouseDown(with: try event(.leftMouseDown, 60, 30))
        canvas.mouseDragged(with: try event(.leftMouseDragged, 120, 65))
        canvas.mouseDragged(with: try event(.leftMouseDragged, 160, 80))
        canvas.mouseUp(with: try event(.leftMouseUp, 160, 80))
        #expect(added.count == 1)
        #expect(moves.count == 1)
        let move = try #require(moves.first)
        #expect(move.0 == 0)
        #expect(move.1 == added[0].movedText(to: CGPoint(x: 0.35, y: 0.35)))
    }

    @Test func cornerDragResizesOnceAndSupportsCancelAndUndo() async throws {
        let frame = NSRect(x: 0, y: 0, width: 420, height: 240)
        let window = NSWindow(contentRect: frame, styleMask: .borderless, backing: .buffered, defer: false)
        let canvas = ImageAnnotationCanvasView(frame: frame)
        window.contentView = canvas
        canvas.isEditing = true
        canvas.tool = .text
        let label = ImageAnnotationStroke(points: [CGPoint(x: 0.1, y: 0.2)], color: .red,
                                          widthFraction: 0.014, tool: .text, text: "Test")
        let bitmap = try #require(NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: 420, pixelsHigh: 240,
            bitsPerSample: 8, samplesPerPixel: 4, hasAlpha: true, isPlanar: false,
            colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0))
        memset(try #require(bitmap.bitmapData), 0, bitmap.bytesPerRow * bitmap.pixelsHigh)
        let data = try #require(bitmap.representation(using: .png, properties: [:]))
        let item = ClipboardItem(content: .image(data: data, name: nil, originalByteCount: data.count,
                                                previewOnly: false), fingerprint: "resize")
        let editor = ImageAnnotationSession()
        editor.add(label, to: item)
        canvas.strokes = editor.overlayStrokes
        var changes = 0
        canvas.onTextEdited = { index, updated in
            changes += 1
            editor.editText(at: index, to: updated, in: item)
            canvas.strokes = editor.overlayStrokes
        }
        func event(_ type: NSEvent.EventType, _ point: CGPoint) throws -> NSEvent {
            try #require(NSEvent.mouseEvent(with: type, location: canvas.convert(point, to: nil),
                modifierFlags: [], timestamp: 0, windowNumber: window.windowNumber, context: nil,
                eventNumber: 0, clickCount: 1, pressure: 1))
        }
        let original = try #require(label.textLayout(in: frame.size)?.frame)
        let corner = CGPoint(x: original.maxX + 3, y: original.maxY + 3)
        let end = CGPoint(x: corner.x + original.width, y: corner.y + original.height)
        canvas.mouseDown(with: try event(.leftMouseDown, corner))
        canvas.mouseDragged(with: try event(.leftMouseDragged, end))
        canvas.cancelOperation(nil)
        canvas.mouseUp(with: try event(.leftMouseUp, end))
        #expect(changes == 0)

        canvas.mouseDown(with: try event(.leftMouseDown, corner))
        canvas.mouseDragged(with: try event(.leftMouseDragged, CGPoint(x: corner.x + 15, y: corner.y)))
        canvas.mouseDragged(with: try event(.leftMouseDragged, end))
        #expect(changes == 0)
        canvas.mouseUp(with: try event(.leftMouseUp, end))
        #expect(changes == 1)
        let larger = try #require(editor.strokes.first)
        #expect(editor.strokes.count == 1)
        #expect(larger.points == label.points)
        #expect(abs(larger.widthFraction - label.widthFraction * 2) < 0.00001)
        editor.undo(item)
        #expect(editor.strokes == [label])
        editor.redo(item)
        #expect(editor.strokes == [larger])
        try await waitForRender(editor)
        let output = try #require(editor.dragItem(item)?.previewImageData)
        let png = try #require(NSBitmapImageRep(data: output))
        let extendedInk = (Int(original.maxX + 1)..<Int(original.maxX + original.width)).contains { x in
            (0..<png.pixelsHigh).contains { y in (png.colorAt(x: x, y: y)?.alphaComponent ?? 0) > 0.1 }
        }
        #expect(extendedInk)
        let big = try #require(larger.textLayout(in: frame.size)?.frame)
        canvas.mouseDown(with: try event(.leftMouseDown, CGPoint(x: big.maxX + 3, y: big.maxY + 3)))
        canvas.mouseDragged(with: try event(.leftMouseDragged, corner))
        canvas.mouseUp(with: try event(.leftMouseUp, corner))
        #expect(changes == 2)
        #expect(editor.strokes[0].widthFraction < larger.widthFraction)
        editor.cancel()
    }

    @Test func textResizeRespectsEdgesAndScreenScale() throws {
        let bounds = CGRect(x: 0, y: 0, width: 400, height: 200)
        let text = ImageAnnotationStroke(points: [CGPoint(x: 0.8, y: 0.8)], color: .green,
                                         widthFraction: 0.01, tool: .text, text: "Sky")
        let frame = try #require(text.textLayout(in: bounds.size)?.frame)
        for zoom: CGFloat in [0.4, 1, 3, 5] {
            let box = TextAnnotationSelection(frame: frame, bounds: bounds, zoom: zoom)
            #expect(abs(box.handle.width * zoom - 10) < 0.01)
            #expect(bounds.contains(box.handle))
            let scaled = box.resized(text, by: CGPoint(x: 900, y: 400), in: bounds.size)
            let final = try #require(scaled.textLayout(in: bounds.size)?.frame)
            #expect(scaled.widthFraction > text.widthFraction)
            #expect(bounds.contains(final))
            #expect(abs(final.minX - frame.minX) < 0.01 && abs(final.minY - frame.minY) < 0.01)
        }
    }

    @Test func movingTextSupportsHistoryAndDoesNotLeaveOldPixels() async throws {
        let bitmap = try #require(NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: 320, pixelsHigh: 160,
            bitsPerSample: 8, samplesPerPixel: 4, hasAlpha: true, isPlanar: false,
            colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0))
        let pixels = try #require(bitmap.bitmapData)
        memset(pixels, 0, bitmap.bytesPerRow * bitmap.pixelsHigh)
        let data = try #require(bitmap.representation(using: .png, properties: [:]))
        let item = ClipboardItem(content: .image(data: data, name: nil, originalByteCount: data.count,
                                               previewOnly: false), fingerprint: "move-text")
        let editor = ImageAnnotationSession()
        let label = ImageAnnotationStroke(points: [CGPoint(x: 0.1, y: 0.1)], color: .blue, widthFraction: 0.02,
                                          tool: .text, text: "Test")
        let point = CGPoint(x: 0.6, y: 0.6)
        let moved = label.movedText(to: point)
        editor.add(label, to: item)
        editor.editText(at: 0, to: moved, in: item)
        #expect(editor.strokes == [moved])
        editor.undo(item)
        #expect(editor.strokes == [label])
        editor.redo(item)
        #expect(editor.strokes == [moved])
        try await waitForRender(editor)
        let png = try #require(editor.dragItem(item)?.previewImageData)
        let output = try #require(NSBitmapImageRep(data: png))
        func hasInk(_ columns: Range<Int>) -> Bool {
            columns.contains { x in
                (0..<output.pixelsHigh).contains { y in (output.colorAt(x: x, y: y)?.alphaComponent ?? 0) > 0.1 }
            }
        }
        #expect(!hasInk(0..<160))
        #expect(hasInk(160..<320))

        let crop = ImageAnnotationStroke(points: [.zero, CGPoint(x: 0.9, y: 0.9)],
                                         color: .red, widthFraction: 0.02, tool: .crop)
        editor.add(crop, to: item)
        try await waitForRender(editor)
        editor.add(label, to: item)
        editor.clear(item)
        editor.undo(item)
        try await waitForRender(editor)
        #expect(editor.overlayStrokes == [label])
        editor.editText(at: 0, to: moved, in: item)
        #expect(editor.strokes == [moved, crop, moved])
        editor.cancel()
    }

    private func waitForRender(_ editor: ImageAnnotationSession) async throws {
        for _ in 0..<300 where editor.isRendering {
            try await Task.sleep(for: .milliseconds(10))
        }
        try #require(!editor.isRendering && !editor.exportFailed)
    }
}

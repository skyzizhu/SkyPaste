import AppKit
import SwiftUI

/// The file detail header and the canvas must resolve exactly the same export.
/// A pending or failed render must never fall back to the unedited clipboard item.
@MainActor
final class ImageAnnotationSession: ObservableObject {
    private enum Change {
        case add(ImageAnnotationStroke)
        case editText(index: Int, from: ImageAnnotationStroke, to: ImageAnnotationStroke)
        case clear([ImageAnnotationStroke])
    }

    @Published private(set) var strokes: [ImageAnnotationStroke] = []
    @Published private(set) var rendered: NSImage?
    @Published private(set) var isRendering = false
    @Published var exportFailed = false
    private var undoStack: [Change] = []
    private var redoStack: [Change] = []
    private struct RenderOutput {
        let image: Data
        let background: Data?
    }
    // Only one full-size decode/filter/PNG encode may run per preview, even during rapid undo.
    private actor RenderQueue {
        func render(base: Data?, url: URL?, bytes: Data?, edits: [ImageAnnotationStroke], rasterCount: Int) -> RenderOutput? {
            guard !Task.isCancelled else { return nil }
            let steps = rasterCount > 0 ? Array(edits.prefix(rasterCount)) : edits
            let data: Data?
            if let base { data = ImageAnnotationRenderer.pngData(for: base, strokes: steps) }
            else if let url { data = ImageAnnotationRenderer.pngData(for: url, strokes: steps) }
            else if let bytes { data = ImageAnnotationRenderer.pngData(for: bytes, strokes: steps) }
            else { return nil }
            guard let data, !Task.isCancelled else { return nil }
            // Keep vector marks after the final crop/filter editable when restoring history.
            if steps.count == edits.count {
                return RenderOutput(image: data, background: rasterCount > 0 ? data : nil)
            }
            guard let output = ImageAnnotationRenderer.pngData(for: data, strokes: Array(edits.dropFirst(rasterCount)))
            else { return nil }
            return RenderOutput(image: output, background: data)
        }
    }
    private let renderQueue = RenderQueue()
    private var renderTask: Task<RenderOutput?, Never>?
    private var revision = UUID()
    private var result: ClipboardItem?
    private var renderedPNG: Data?
    private var renderedSteps: [ImageAnnotationStroke] = []
    var overlayStrokes: [ImageAnnotationStroke] {
        waitingForPreview ? [] : Array(strokes.dropFirst(renderedSteps.count))
    }

    var canUndo: Bool { !undoStack.isEmpty }
    var canRedo: Bool { !redoStack.isEmpty }
    var needsRaster: Bool { strokes.contains { $0.tool.usesRegion } }
    var waitingForPreview: Bool { needsRaster && rendered == nil }

    func add(_ stroke: ImageAnnotationStroke, to item: ClipboardItem) {
        redoStack.removeAll()
        apply(.add(stroke), to: item)
    }

    func editText(at overlayIndex: Int, to updated: ImageAnnotationStroke, in item: ClipboardItem) {
        guard !waitingForPreview, overlayIndex >= 0, overlayIndex < strokes.count - renderedSteps.count else { return }
        let index = renderedSteps.count + overlayIndex
        let previous = strokes[index]
        guard previous.tool == .text, updated.tool == .text, updated != previous else { return }
        redoStack.removeAll()
        apply(.editText(index: index, from: previous, to: updated), to: item)
    }

    func clear(_ item: ClipboardItem) {
        guard !strokes.isEmpty else { return }
        redoStack.removeAll()
        apply(.clear(strokes), to: item)
    }

    func undo(_ item: ClipboardItem) {
        guard let change = undoStack.popLast() else { return }
        redoStack.append(change)
        switch change {
        case .add: _ = strokes.popLast()
        case .editText(let index, let from, _): strokes[index] = from
        case .clear(let previous): strokes = previous
        }
        prepare(item)
    }

    func redo(_ item: ClipboardItem) {
        if let change = redoStack.popLast() { apply(change, to: item) }
    }

    private func apply(_ change: Change, to item: ClipboardItem) {
        undoStack.append(change)
        switch change {
        case .add(let stroke): strokes.append(stroke)
        case .editText(let index, _, let to): strokes[index] = to
        case .clear: strokes.removeAll()
        }
        prepare(item)
    }

    func cancel() {
        revision = UUID()
        renderTask?.cancel()
        renderTask = nil
        isRendering = false
    }

    func prepare(_ item: ClipboardItem) {
        cancel()
        result = nil
        // Reuse the exact preview pixels when extending an existing filter/crop chain.
        let edits = strokes
        let canReuse = renderedPNG != nil && edits.starts(with: renderedSteps)
        let base = canReuse ? renderedPNG : nil
        let pending = canReuse ? Array(edits.dropFirst(renderedSteps.count)) : edits
        let pendingRasterCount = pending.lastIndex(where: { $0.tool.usesRegion }).map { $0 + 1 } ?? 0
        let rasterCount = (canReuse ? renderedSteps.count : 0) + pendingRasterCount
        if !canReuse || pendingRasterCount > 0 {
            rendered = nil
            renderedPNG = nil
            renderedSteps = []
        }
        exportFailed = false
        guard !edits.isEmpty else { return }
        if let base, pending.isEmpty {
            result = output(item, data: base)
            return
        }
        let id = revision
        let url = item.singleFileURL
        let bytes = item.previewImageData
        isRendering = true
        let task = Task(priority: .userInitiated) { [renderQueue] in
            await renderQueue.render(base: base, url: url, bytes: bytes, edits: pending, rasterCount: pendingRasterCount)
        }
        renderTask = task
        Task { [weak self] in
            let data = await task.value
            guard let self, self.revision == id else { return }
            self.isRendering = false
            self.renderTask = nil
            guard let data else {
                self.exportFailed = true
                return
            }
            if let background = data.background {
                guard let preview = NSImage(data: background) else {
                    self.exportFailed = true
                    return
                }
                self.renderedPNG = background
                self.renderedSteps = Array(edits.prefix(rasterCount))
                self.rendered = preview
            }
            self.result = self.output(item, data: data.image)
        }
    }

    private func output(_ item: ClipboardItem, data: Data) -> ClipboardItem {
        let name: String
        if let url = item.singleFileURL {
            name = url.deletingPathExtension().lastPathComponent + "-annotated"
        } else if case .image(_, let original, _, _) = item.content, let original {
            name = (original as NSString).deletingPathExtension
        } else {
            name = "SkyPaste Image"
        }
        return ClipboardItem(
            id: revision,
            createdAt: item.createdAt,
            content: .image(data: data, name: "\(name).png", originalByteCount: data.count, previewOnly: false),
            fingerprint: revision.uuidString
        )
    }

    func dragItem(_ item: ClipboardItem) -> ClipboardItem? {
        strokes.isEmpty ? item : result
    }

    func perform(_ item: ClipboardItem, _ action: @escaping (ClipboardItem) -> Void) {
        if let ready = dragItem(item) { action(ready); return }
        guard let task = renderTask else { exportFailed = true; return }
        let id = revision
        Task { [weak self] in
            let data = await task.value
            guard let self, self.revision == id, let data else { return }
            action(self.output(item, data: data.image))
        }
    }
}

struct ImagePreviewWorkspace: View {
    let item: ClipboardItem
    let image: NSImage
    @ObservedObject var editor: ImageAnnotationSession
    @State private var zoomScale: CGFloat = 1
    @State private var zoomAnimationNonce = 0
    @State private var isAnnotating = false
    @State private var tool: ImageAnnotationTool = .pen
    @State private var text = ""
    @State private var color: ImageAnnotationColor = .red
    @State private var width = 4.0

    var body: some View {
        VStack(spacing: 0) {
            if isAnnotating {
                ImageAnnotationToolbarView(
                    tool: $tool, text: $text, color: $color, strokeWidth: $width,
                    canUndo: editor.canUndo, canRedo: editor.canRedo, canClear: !editor.strokes.isEmpty,
                    onUndo: { editor.undo(item) }, onRedo: { editor.redo(item) }, onClear: { editor.clear(item) }
                )
                Divider()
            }

            GeometryReader { proxy in
                let viewport = CGSize(width: max(proxy.size.width, 1), height: max(proxy.size.height, 1))
                MagnifiableImagePreviewRepresentable(
                    image: editor.rendered ?? image,
                    annotationStrokes: editor.overlayStrokes,
                    isAnnotating: isAnnotating, tool: tool, text: text,
                    annotationColor: color,
                    annotationStrokeWidth: CGFloat(width),
                    onStrokeCompleted: { stroke in
                        if stroke.tool == .text { text = "" }
                        editor.add(stroke, to: item)
                    },
                    onTextEdited: { editor.editText(at: $0, to: $1, in: item) },
                    onResolveDragItem: { editor.dragItem(item) },
                    zoomScale: $zoomScale,
                    zoomAnimationNonce: zoomAnimationNonce,
                    availableSize: viewport
                )
                .frame(width: viewport.width, height: viewport.height)
                .opacity(editor.waitingForPreview ? 0 : 1)
                .allowsHitTesting(!editor.waitingForPreview)
                .overlay {
                    if editor.waitingForPreview {
                        if editor.isRendering { ProgressView(L10n.tr("preview.annotation_preparing")) }
                        else {
                            Button(L10n.tr("file_sync.retry")) { editor.prepare(item) }
                        }
                    }
                }
                .overlay(alignment: .bottom) {
                    if !isAnnotating { canvasControls }
                }
                .clipped()
            }
            // Leave the bottom corners available for drawing, cropping and text dragging.
            if isAnnotating { canvasControls }
        }
        .onChange(of: editor.strokes.lastIndex { $0.tool == .crop }) { _, _ in
            zoomScale = 1
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .onAppear {
            if !editor.isRendering && editor.dragItem(item) == nil { editor.prepare(item) }
        }
        .onDisappear { editor.cancel() }
        .alert(L10n.tr("preview.annotation_export_error_title"), isPresented: $editor.exportFailed) {
            Button(L10n.tr("menu.ok"), role: .cancel) {}
        } message: {
            Text(L10n.tr("preview.annotation_export_error_message"))
        }
    }

    private var canvasControls: some View {
        ImagePreviewCanvasControls(
            scale: zoomScale, isAnnotating: isAnnotating, tool: tool, isPreparingExport: editor.isRendering,
            setScale: updateZoomScale, toggleAnnotation: { isAnnotating.toggle() }
        )
    }

    private func updateZoomScale(_ value: CGFloat) {
        let clamped = min(max(value, 0.4), 5)
        guard abs(zoomScale - clamped) > 0.001 else { return }
        zoomScale = clamped
        zoomAnimationNonce += 1
    }
}

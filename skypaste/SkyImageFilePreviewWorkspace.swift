import AppKit
import SwiftUI

/// The file detail header and the canvas must resolve exactly the same export.
/// A pending or failed render must never fall back to the unedited clipboard item.
@MainActor
final class ImageAnnotationSession: ObservableObject {
    private enum Change {
        case add(ImageAnnotationStroke)
        case clear([ImageAnnotationStroke])
    }

    @Published private(set) var strokes: [ImageAnnotationStroke] = []
    @Published private(set) var rendered: NSImage?
    @Published private(set) var isRendering = false
    @Published var exportFailed = false
    private var undoStack: [Change] = []
    private var redoStack: [Change] = []
    private var renderTask: Task<Data?, Never>?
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
        // Keep the last filtered preview while the user adds more vector marks.
        if !strokes.starts(with: renderedSteps) || strokes.dropFirst(renderedSteps.count).contains(where: { $0.tool.usesRegion }) {
            rendered = nil
            renderedPNG = nil
            renderedSteps = []
        }
        exportFailed = false
        guard !strokes.isEmpty else { return }

        // Use the same pixels as the canvas when drawing over an existing crop or filter.
        let edits = strokes
        let pending = overlayStrokes
        let base = renderedPNG
        if let base, pending.isEmpty {
            result = output(item, data: base)
            return
        }
        let id = revision
        let url = item.singleFileURL
        let bytes = item.previewImageData
        isRendering = true
        let task = Task.detached(priority: .userInitiated) { () -> Data? in
            if let base { return ImageAnnotationRenderer.pngData(for: base, strokes: pending) }
            if let url { return ImageAnnotationRenderer.pngData(for: url, strokes: edits) }
            guard let bytes else { return nil }
            return ImageAnnotationRenderer.pngData(for: bytes, strokes: edits)
        }
        renderTask = task
        Task { [weak self] in
            let data = await task.value
            guard let self, self.revision == id else { return }
            self.isRendering = false
            self.renderTask = nil
            guard let data, let preview = NSImage(data: data) else {
                self.exportFailed = true
                return
            }
            self.result = self.output(item, data: data)
            if self.waitingForPreview {
                self.renderedPNG = data
                self.renderedSteps = edits
                self.rendered = preview
            }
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
            action(self.output(item, data: data))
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
                    onStrokeCompleted: { editor.add($0, to: item) },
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
                    ImagePreviewCanvasControls(
                        scale: zoomScale, isAnnotating: isAnnotating, isPreparingExport: editor.isRendering,
                        setScale: updateZoomScale, toggleAnnotation: { isAnnotating.toggle() }
                    )
                }
                .clipped()
            }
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

    private func updateZoomScale(_ value: CGFloat) {
        let clamped = min(max(value, 0.4), 5)
        guard abs(zoomScale - clamped) > 0.001 else { return }
        zoomScale = clamped
        zoomAnimationNonce += 1
    }
}

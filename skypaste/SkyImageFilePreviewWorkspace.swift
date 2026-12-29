import AppKit
import SwiftUI

struct ImageFilePreviewWorkspace: View {
    let item: ClipboardItem
    let image: NSImage

    @State private var zoomScale: CGFloat = 1
    @State private var zoomAnimationNonce = 0
    @State private var isAnnotating = false
    @State private var annotationColor: ImageAnnotationColor = .red
    @State private var annotationStrokeWidth = 4.0
    @State private var annotationStrokes: [ImageAnnotationStroke] = []
    @State private var annotatedPNG: Data?
    @State private var annotationRenderTask: Task<Data?, Never>?
    @State private var annotationExportID = UUID()
    @State private var annotationExportFailed = false

    var body: some View {
        VStack(spacing: 0) {
            if isAnnotating {
                ImageAnnotationToolbarView(
                    color: $annotationColor,
                    strokeWidth: $annotationStrokeWidth,
                    canUndo: !annotationStrokes.isEmpty,
                    onUndo: {
                        _ = annotationStrokes.popLast()
                        prepareAnnotationExport()
                    },
                    onClear: {
                        annotationStrokes.removeAll()
                        prepareAnnotationExport()
                    }
                )
                Divider()
            }

            GeometryReader { proxy in
                let viewport = CGSize(width: max(proxy.size.width, 1), height: max(proxy.size.height, 1))

                MagnifiableImagePreviewRepresentable(
                    image: image,
                    annotationStrokes: annotationStrokes,
                    isAnnotating: isAnnotating,
                    annotationColor: annotationColor,
                    annotationStrokeWidth: CGFloat(annotationStrokeWidth),
                    onStrokeCompleted: addAnnotationStroke,
                    onResolveDragItem: dragItem,
                    zoomScale: $zoomScale,
                    zoomAnimationNonce: zoomAnimationNonce,
                    availableSize: viewport
                )
                .frame(width: viewport.width, height: viewport.height)
                .overlay(alignment: .bottom) {
                    ImagePreviewCanvasControls(
                        scale: zoomScale,
                        isAnnotating: isAnnotating,
                        isPreparingExport: !annotationStrokes.isEmpty && annotatedPNG == nil,
                        setScale: updateZoomScale,
                        toggleAnnotation: { isAnnotating.toggle() }
                    )
                }
                .clipped()
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .onDisappear { annotationRenderTask?.cancel() }
        .alert(L10n.tr("preview.annotation_export_error_title"), isPresented: $annotationExportFailed) {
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

    private func addAnnotationStroke(_ stroke: ImageAnnotationStroke) {
        annotationStrokes.append(stroke)
        prepareAnnotationExport()
    }

    private func prepareAnnotationExport() {
        annotationRenderTask?.cancel()
        annotatedPNG = nil
        annotationExportID = UUID()
        guard !annotationStrokes.isEmpty, let url = item.singleFileURL else {
            annotationRenderTask = nil
            return
        }

        let strokes = annotationStrokes
        let task = Task.detached(priority: .userInitiated) {
            ImageAnnotationRenderer.pngData(for: url, strokes: strokes)
        }
        annotationRenderTask = task
        Task {
            let data = await task.value
            guard annotationStrokes == strokes else { return }
            annotatedPNG = data
            if data == nil, !task.isCancelled {
                annotationExportFailed = true
            }
        }
    }

    private func dragItem() -> ClipboardItem? {
        guard !annotationStrokes.isEmpty else { return item }
        guard let annotatedPNG else { return nil }
        let name = item.singleFileURL?.deletingPathExtension().lastPathComponent ?? "SkyPaste Image"
        return ClipboardItem(
            id: annotationExportID,
            createdAt: item.createdAt,
            content: .image(data: annotatedPNG, name: "\(name)-annotated.png", originalByteCount: annotatedPNG.count, previewOnly: false),
            fingerprint: annotationExportID.uuidString
        )
    }
}

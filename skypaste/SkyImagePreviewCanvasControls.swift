import SwiftUI

struct ImagePreviewCanvasControls: View {
    let scale: CGFloat
    let isAnnotating: Bool
    let tool: ImageAnnotationTool
    let isPreparingExport: Bool
    let setScale: (CGFloat) -> Void
    let toggleAnnotation: () -> Void

    var body: some View {
        HStack(alignment: .center, spacing: 10) {
            HStack(spacing: 2) {
                iconButton("minus.magnifyingglass", title: "preview.zoom_out") { setScale(scale - 0.2) }
                    .disabled(scale <= 0.401)
                Button { setScale(1) } label: {
                    Text(abs(scale - 1) < 0.01 ? L10n.tr("preview.fit") : Double(scale).formatted(.percent.locale(L10n.locale).precision(.fractionLength(0))))
                        .monospacedDigit()
                        .padding(.horizontal, 6)
                        .frame(minWidth: 42, minHeight: 25)
                        .contentShape(Rectangle())
                }
                .help(L10n.tr("preview.fit"))
                iconButton("plus.magnifyingglass", title: "preview.zoom_in") { setScale(scale + 0.2) }
                    .disabled(scale >= 4.999)
            }
            .buttonStyle(.borderless)
            .padding(.horizontal, 5)
            .padding(.vertical, 3)
            .modifier(CanvasPill())

            if !isAnnotating {
                Button(action: toggleAnnotation) {
                    PreviewActionLabel(L10n.tr("preview.annotate"), systemImage: "pencil.tip")
                        .font(.system(size: 12, weight: .semibold, design: .rounded))
                        .padding(.horizontal, 6)
                        .frame(minHeight: 22)
                }
                .buttonStyle(.borderedProminent)
                .buttonBorderShape(.capsule)
                .controlSize(.large)
                .fixedSize()
            }

            Spacer(minLength: 0)

            if isAnnotating, let hint = annotationHint {
                ViewThatFits(in: .horizontal) {
                    Text(hint).fixedSize()
                    Image(systemName: "info.circle").help(hint).accessibilityLabel(hint)
                }
                .foregroundStyle(.secondary)
                Spacer(minLength: 0)
            }

            if isAnnotating {
                Button(action: toggleAnnotation) {
                    PreviewActionLabel(L10n.tr("preview.annotation_done"), systemImage: "checkmark")
                        .foregroundStyle(.white)
                        .padding(.horizontal, 11)
                        .frame(minHeight: 29)
                        .background(Color.accentColor, in: Capsule())
                }
                .buttonStyle(.plain)
            } else {
                PreviewActionLabel(
                    L10n.tr(isPreparingExport ? "preview.annotation_preparing"
                        : scale > 1.01 ? "preview.drag_zoomed_hint" : "preview.drag_hint"),
                    systemImage: "hand.point.up.left"
                )
                .padding(.horizontal, 10)
                .frame(minHeight: 29)
                .modifier(CanvasPill())
                .allowsHitTesting(false)
            }
        }
        .font(.system(size: 11, weight: .medium, design: .rounded))
        .padding(.horizontal, 12)
        .padding(.vertical, isAnnotating ? 5 : 12)
    }

    private var annotationHint: String? {
        switch tool {
        case .text: L10n.tr("preview.mark_text_hint")
        case .rectangle, .ellipse: L10n.tr("preview.mark_square_hint")
        default: nil
        }
    }

    private func iconButton(_ symbol: String, title: String, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Image(systemName: symbol)
                .frame(width: 25, height: 25)
                .contentShape(Rectangle())
        }
        .accessibilityLabel(L10n.tr(title))
        .help(L10n.tr(title))
    }
}

private struct CanvasPill: ViewModifier {
    func body(content: Content) -> some View {
        content
            .background(.regularMaterial, in: Capsule())
            .overlay { Capsule().strokeBorder(.primary.opacity(0.12)).allowsHitTesting(false) }
    }
}

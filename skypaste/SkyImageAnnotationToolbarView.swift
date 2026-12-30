import SwiftUI

struct ImageAnnotationToolbarView: View {
    @Binding var tool: ImageAnnotationTool
    @Binding var text: String
    @Binding var color: ImageAnnotationColor
    @Binding var strokeWidth: Double
    let canUndo: Bool
    let canRedo: Bool
    let canClear: Bool
    let onUndo: () -> Void
    let onRedo: () -> Void
    let onClear: () -> Void
    @FocusState private var textFocused: Bool

    var body: some View {
        VStack(spacing: 6) {
            HStack(spacing: 5) {
                ForEach(ImageAnnotationTool.allCases, id: \.self) { option in
                    Button {
                        tool = option
                    } label: {
                        Image(systemName: option.symbol)
                            .font(.system(size: 15, weight: .medium))
                            .foregroundStyle(tool == option ? Color.accentColor : Color.primary)
                            .frame(width: 34, height: 28)
                            .background(tool == option ? Color.accentColor.opacity(0.15) : .clear,
                                        in: RoundedRectangle(cornerRadius: 7))
                            .contentShape(Rectangle())
                    }
                    .buttonStyle(.plain)
                    .accessibilityLabel(L10n.tr(option.titleKey))
                    .accessibilityAddTraits(tool == option ? .isSelected : [])
                    .help(L10n.tr(option.titleKey))
                }

                Divider().frame(height: 18).padding(.horizontal, 6)
                Button(action: onUndo) {
                    PreviewActionLabel(L10n.tr("preview.annotation_undo"), systemImage: "arrow.uturn.backward")
                }
                .keyboardShortcut("z", modifiers: .command)
                .disabled(!canUndo)
                Button(action: onRedo) {
                    PreviewActionLabel(L10n.tr("preview.annotation_redo"), systemImage: "arrow.uturn.forward")
                }
                .keyboardShortcut("z", modifiers: [.command, .shift])
                .disabled(!canRedo)
                Button(action: onClear) {
                    PreviewActionLabel(L10n.tr("preview.annotation_clear"), systemImage: "trash")
                }
                .disabled(!canClear)
            }
            .buttonStyle(.bordered)
            .controlSize(.small)

            HStack(spacing: 8) {
                Text(L10n.tr(tool.titleKey)).fontWeight(.semibold)
                if tool == .text {
                    TextField(L10n.tr(tool.titleKey), text: $text)
                        .textFieldStyle(.roundedBorder)
                        .frame(width: 148)
                        .focused($textFocused)
                        .onSubmit { textFocused = false }
                        .onAppear { textFocused = true }
                        .onChange(of: text) { _, value in
                            if value.count > 160 { text = String(value.prefix(160)) }
                        }
                        .help(L10n.tr("preview.mark_text_hint"))
                }
                if !tool.usesRegion { swatches }
                if tool != .crop {
                    Text(L10n.tr(widthLabel)).foregroundStyle(.secondary)
                    Slider(value: $strokeWidth, in: 2...12, step: 1)
                        .frame(width: 100)
                        .accessibilityLabel(L10n.tr(widthLabel))
                    Text("\(Int(strokeWidth) * (tool == .text ? 6 : 1))")
                        .monospacedDigit().frame(width: 20)
                }
                if tool.usesRegion {
                    Text(L10n.tr(tool == .crop ? "preview.mark_crop_hint" : "preview.mark_region_hint"))
                        .foregroundStyle(.secondary)
                }
            }
            .font(.system(size: 12))
            .frame(minHeight: 26)
            if tool == .text || tool == .rectangle || tool == .ellipse {
                Text(L10n.tr(tool == .text ? "preview.mark_text_hint" : "preview.mark_square_hint"))
                    .font(.caption).foregroundStyle(.secondary)
            }
        }
        .padding(.vertical, 7)
        .frame(maxWidth: .infinity)
    }

    private var widthLabel: String {
        if tool.isFilter { return "preview.mark_strength" }
        return tool == .text ? "preview.mark_size" : "preview.annotation_width"
    }

    private var swatches: some View {
        HStack(spacing: 4) {
            ForEach(ImageAnnotationColor.allCases, id: \.self) { option in
                Button { color = option } label: {
                    Circle()
                        .fill(Color(nsColor: option.nsColor))
                        .frame(width: 16, height: 16)
                        .overlay { Circle().stroke(Color.primary.opacity(0.3), lineWidth: 0.8) }
                        .padding(3)
                        .overlay { Circle().stroke(color == option ? Color.accentColor : .clear, lineWidth: 2) }
                }
                .buttonStyle(.plain)
                .accessibilityLabel(L10n.tr(option.localizationKey))
                .help(L10n.tr(option.localizationKey))
            }
        }
    }
}

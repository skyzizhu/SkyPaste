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
        VStack(spacing: 5) {
            HStack(spacing: 12) {
                toolPicker
                Divider().frame(height: 17)
                HStack(spacing: 10) {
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
                .buttonStyle(.borderless)
                .controlSize(.small)
                .fixedSize()
            }

            HStack(spacing: 10) {
                Text(L10n.tr(tool.titleKey)).fontWeight(.semibold)
                if tool == .text {
                    TextField(L10n.tr(tool.titleKey), text: $text)
                        .textFieldStyle(.roundedBorder)
                        .frame(minWidth: 112, idealWidth: 168, maxWidth: 200)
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
                    Divider().frame(height: 14)
                    Text(L10n.tr(widthLabel)).foregroundStyle(.secondary)
                    Slider(value: $strokeWidth, in: 2...12, step: 1)
                        .frame(width: 100)
                        .accessibilityLabel(L10n.tr(widthLabel))
                        .accessibilityValue(widthValue)
                    Text(widthValue)
                        .monospacedDigit()
                        .frame(width: 26, height: 20)
                        .background(Color.primary.opacity(0.055), in: RoundedRectangle(cornerRadius: 5))
                }
                if tool.usesRegion {
                    Text(L10n.tr(tool == .crop ? "preview.mark_crop_hint" : "preview.mark_region_hint"))
                        .foregroundStyle(.secondary)
                }
            }
            .font(.system(size: 12))
            .frame(height: 26)
        }
        .padding(.vertical, 7)
        .frame(maxWidth: .infinity)
        .background(Color(nsColor: .windowBackgroundColor))
    }

    private var toolPicker: some View {
        HStack(spacing: 3) {
            ForEach(ImageAnnotationTool.allCases, id: \.self) { option in
                if option == .mosaic {
                    Divider().frame(height: 14).padding(.horizontal, 3)
                }
                Button {
                    tool = option
                    if option == .text { textFocused = true }
                } label: {
                    Image(systemName: option.symbol)
                        .font(.system(size: 14, weight: .medium))
                        .foregroundStyle(tool == option ? Color.white : Color.primary)
                        .frame(width: 34, height: 26)
                        .background(tool == option ? Color.accentColor : .clear,
                                    in: RoundedRectangle(cornerRadius: 7))
                        .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .accessibilityLabel(L10n.tr(option.titleKey))
                .accessibilityAddTraits(tool == option ? .isSelected : [])
                .help(L10n.tr(option.titleKey))
            }
        }
        .padding(3)
        .background(Color.primary.opacity(0.06), in: RoundedRectangle(cornerRadius: 10))
    }

    private var widthValue: String {
        String(Int(strokeWidth) * (tool == .text ? 6 : 1))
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
                        .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .accessibilityAddTraits(color == option ? .isSelected : [])
                .accessibilityLabel(L10n.tr(option.localizationKey))
                .help(L10n.tr(option.localizationKey))
            }
        }
    }
}

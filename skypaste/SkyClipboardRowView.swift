import AppKit
import SwiftUI

struct ClipboardRowView: View {
    @Environment(\.colorScheme) private var colorScheme
    @Environment(\.displayScale) private var displayScale

    enum Style {
        case popover
        case panel
    }

    let item: ClipboardItem
    let timeText: String
    var transfer: TransferJob? = nil
    var isSelected: Bool = false
    var showsSelectionIndicator: Bool = false
    var style: Style = .panel
    var iconSize: CGFloat = 40
    var onEditNote: (() -> Void)? = nil
    var onPrimaryMouseDown: (() -> Void)? = nil
    var onSecondaryMouseDown: (() -> Void)? = nil
    var onAnchorViewChange: ((NSView?) -> Void)? = nil
    var onResolveDragItem: ((ClipboardItem) -> ClipboardItem)? = nil
    var onPreview: (() -> Void)? = nil
    var onPreviewDoubleTap: (() -> Void)? = nil
    @State private var loadedPreview: NSImage?
    @State private var sourceBadgeIcon: NSImage?
    @State private var previewRequestKey: String?
    @State private var sourceBadgeRequestKey: String?
    @State private var isHovered = false
    @State private var isDragActive = false

    var body: some View {
        HStack(spacing: 10) {
            if showsImageThumbnail {
                previewThumbnail
            }

            HStack(alignment: .top, spacing: 8) {
                VStack(alignment: .leading, spacing: 4) {
                    HStack(alignment: .firstTextBaseline, spacing: 7) {
                        if !item.isImage {
                            titleTypeIcon
                        }

                        Text(item.title)
                            .font(.system(size: item.isCode ? 12 : 13, weight: .semibold, design: item.isCode ? .monospaced : .default))
                            .lineLimit(item.isCode ? 2 : 1)
                            .truncationMode(titleTruncationMode)
                            .fixedSize(horizontal: false, vertical: item.isCode)
                    }

                    if !item.note.isEmpty {
                        if let onEditNote, !showsSelectionIndicator {
                            Button(action: onEditNote) { noteLabel }
                                .buttonStyle(.plain)
                                .accessibilityHint(L10n.tr("note.edit"))
                        } else {
                            noteLabel
                        }
                    }

                    HStack(spacing: 6) {
                        if let transfer {
                            TransferRowStatus(job: transfer, time: timeText)
                        } else {
                            Text(metadataText).lineLimit(1)
                        }

                        sourceBadgeView
                    }
                    .font(.system(size: 11, weight: .medium, design: .rounded))
                    .foregroundStyle(.secondary)
                }
                .frame(maxWidth: .infinity, alignment: .leading)

                trailingBadges
            }
        }
        .padding(.horizontal, horizontalPadding)
        .padding(.vertical, verticalPadding)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(selectionBackground)
        .background(
            RowMouseDownObserver(
                item: item,
                onPrimaryMouseDown: onPrimaryMouseDown,
                onSecondaryMouseDown: onSecondaryMouseDown,
                onAnchorViewChange: onAnchorViewChange,
                onDragStateChange: { active in
                    isDragActive = active
                },
                onResolveDragItem: onResolveDragItem
            )
        )
        .clipShape(RoundedRectangle(cornerRadius: cornerRadius, style: .continuous))
        .overlay {
            RoundedRectangle(cornerRadius: cornerRadius, style: .continuous)
                .stroke(isDragActive ? Color.accentColor.opacity(0.78) : borderColor, lineWidth: isDragActive ? 1.5 : 1)
        }
        .overlay {
            if isDragActive {
                dragHint
                    .transition(.opacity.combined(with: .scale(scale: 0.96)))
            }
        }
        .overlay(alignment: .bottomTrailing) {
            if showSelectionCopyHint {
                selectionCopyHint
                    .padding(.bottom, 4)
                    .padding(.trailing, 4)
                    .transition(.opacity.combined(with: .scale(scale: 0.98)))
            }
        }
        .shadow(color: isDragActive ? Color.accentColor.opacity(colorScheme == .dark ? 0.28 : 0.20) : .clear, radius: isDragActive ? 12 : 0, y: isDragActive ? 5 : 0)
        .opacity(isDragActive ? 0.88 : 1)
        .scaleEffect(isDragActive ? 1.015 : 1)
        .animation(.easeOut(duration: 0.12), value: isDragActive)
        .onHover { hovering in
            isHovered = hovering
        }
        .onAppear {
            loadPreviewIfNeeded()
            loadSourceBadgeIfNeeded()
        }
        .onDisappear {
            loadedPreview = nil
            previewRequestKey = nil
            sourceBadgeIcon = nil
            sourceBadgeRequestKey = nil
        }
        .onChange(of: ThumbnailRequest(id: item.id, url: item.singleFileURL, pixels: thumbnailPixels)) {
            loadedPreview = nil
            previewRequestKey = nil
            loadPreviewIfNeeded()
        }
        .onChange(of: item.id) {
            sourceBadgeIcon = nil
            sourceBadgeRequestKey = nil
            loadSourceBadgeIfNeeded()
        }
    }

    private var noteLabel: some View {
        HStack(spacing: 5) {
            Image(systemName: "note.text")
                .font(.system(size: 11, weight: .medium))
                .foregroundStyle(Color.accentColor)
                .frame(width: 16)
            Text(verbatim: item.noteSummary)
                .font(.system(size: 12))
                .lineLimit(1)
                .foregroundStyle(Color.primary.opacity(0.8))
        }
        .contentShape(Rectangle())
        .help(item.note)
    }

    private var showSelectionCopyHint: Bool {
        isSelected
    }

    private var selectionCopyHint: some View {
        Text(L10n.tr(item.desktopFileOffer == nil ? "menu.command_c_copy" : "transfer.title"))
            .font(.system(size: 8.5, weight: .regular, design: .rounded))
            .foregroundStyle(colorScheme == .dark ? Color.white.opacity(0.76) : Color.primary.opacity(0.55))
            .lineLimit(1)
    }

    private var dragHint: some View {
        Label(L10n.tr("drag.row_hint"), systemImage: "arrow.up.left.and.arrow.down.right")
            .font(.system(size: 11, weight: .semibold, design: .rounded))
            .foregroundStyle(colorScheme == .dark ? Color.black.opacity(0.86) : Color.white.opacity(0.96))
            .padding(.horizontal, 12)
            .padding(.vertical, 7)
            .background(
                Capsule(style: .continuous)
                    .fill(colorScheme == .dark ? Color.white.opacity(0.94) : Color.black.opacity(0.82))
            )
            .shadow(color: Color.black.opacity(colorScheme == .dark ? 0.28 : 0.18), radius: 10, y: 4)
    }

    @ViewBuilder
    private var trailingBadges: some View {
        HStack(spacing: 6) {
            if item.isFavorite {
                Image(systemName: "star.fill")
                    .font(.system(size: 12))
                    .foregroundStyle(Color.yellow)
                    .frame(width: 14, alignment: .center)
            }

            if showsSelectionIndicator {
                Image(systemName: isSelected ? "checkmark.circle.fill" : "circle")
                    .font(.system(size: 14, weight: .semibold))
                    .foregroundStyle(
                        isSelected
                            ? Color.accentColor
                            : Color.secondary.opacity(colorScheme == .dark ? 0.84 : 0.64)
                    )
                    .frame(width: 16, alignment: .center)
            }
        }
    }

    @ViewBuilder
    private var selectionBackground: some View {
        if isSelected {
            RoundedRectangle(cornerRadius: cornerRadius, style: .continuous)
                .fill(Color.accentColor.opacity(colorScheme == .dark ? (style == .popover ? 0.22 : 0.18) : (style == .popover ? 0.11 : 0.10)))
        } else if isHovered {
            RoundedRectangle(cornerRadius: cornerRadius, style: .continuous)
                .fill(colorScheme == .dark ? Color.white.opacity(style == .popover ? 0.10 : 0.08) : Color.white.opacity(style == .popover ? 0.52 : 0.42))
        } else {
            Color.clear
        }
    }

    @ViewBuilder
    private var previewThumbnail: some View {
        let thumbnail = Group {
            if let loadedPreview {
                Image(nsImage: loadedPreview)
                    .resizable()
                    .aspectRatio(contentMode: .fill)
            } else {
                RoundedRectangle(cornerRadius: 8, style: .continuous)
                    .fill(Color.secondary.opacity(0.08))
                    .overlay {
                        Image(systemName: "photo")
                            .font(.system(size: 14))
                            .foregroundStyle(.secondary)
                    }
            }
        }
        .frame(width: iconSize, height: iconSize)
        .clipShape(RoundedRectangle(cornerRadius: 8, style: .continuous))
        .overlay {
            RoundedRectangle(cornerRadius: 8, style: .continuous)
                .stroke(Color.primary.opacity(0.08), lineWidth: 1)
        }
        .overlay(alignment: .bottomTrailing) {
            if item.isSingleImageFile {
                ZStack {
                    Circle()
                        .fill(Color(nsColor: .windowBackgroundColor).opacity(0.95))
                    Image(systemName: "doc.fill")
                        .font(.system(size: 8, weight: .semibold))
                        .foregroundStyle(Color.indigo.opacity(0.92))
                }
                .frame(width: 16, height: 16)
                .padding(4)
            }
        }

        if let onPreview {
            Button(action: onPreview) {
                thumbnail
            }
            .buttonStyle(.plain)
            .help(L10n.tr("preview.open"))
            .simultaneousGesture(
                TapGesture(count: 2)
                    .onEnded {
                        onPreviewDoubleTap?()
                    }
            )
        } else {
            thumbnail
        }
    }

    private var titleTypeIcon: some View {
        ZStack {
            RoundedRectangle(cornerRadius: 6, style: .continuous)
                .fill(iconBackgroundColor)

            Image(systemName: iconSystemName)
                .font(.system(size: titleIconSymbolSize, weight: .semibold))
                .foregroundStyle(iconForegroundColor)
        }
        .frame(width: titleIconSize, height: titleIconSize)
        .overlay {
            RoundedRectangle(cornerRadius: 6, style: .continuous)
                .stroke(Color.primary.opacity(0.08), lineWidth: 1)
        }
    }

    private var cornerRadius: CGFloat {
        style == .popover ? 12 : 8
    }

    private var horizontalPadding: CGFloat {
        style == .popover ? 10 : 1
    }

    private var verticalPadding: CGFloat {
        style == .popover ? 9 : 6
    }

    private var borderColor: Color {
        if isSelected {
            return Color.accentColor.opacity(colorScheme == .dark ? 0.32 : (style == .popover ? 0.18 : 0.16))
        }
        return isHovered ? Color.primary.opacity(colorScheme == .dark ? 0.12 : 0.05) : .clear
    }

    private var metadataText: String {
        [item.subtitle, timeText].joined(separator: " • ")
    }

    private var titleTruncationMode: Text.TruncationMode {
        if item.singleFileSystemItemKind == .file || item.singleFileSystemItemKind == .folder {
            return .middle
        }
        return .tail
    }

    @ViewBuilder
    private var sourceBadgeView: some View {
        if item.source == .desktopDevice {
            HStack(spacing: 4) {
                Image(systemName: "desktopcomputer")
                    .font(.system(size: 10.5, weight: .semibold))
                    .foregroundStyle(Color.accentColor.opacity(0.9))
                if let platform = item.desktopPlatformLabel {
                    Text(platform)
                        .font(.system(size: 11))
                        .foregroundStyle(.secondary)
                }
            }
            .fixedSize(horizontal: true, vertical: false)
            .help(item.sourceApp?.name ?? L10n.tr("clipboard.source.desktop"))
        } else if let sourceApp = item.sourceApp {
            Group {
                if let sourceBadgeIcon {
                    Image(nsImage: sourceBadgeIcon)
                        .resizable()
                        .interpolation(.high)
                        .frame(width: 13, height: 13)
                        .clipShape(RoundedRectangle(cornerRadius: 3, style: .continuous))
                } else {
                    Image(systemName: "app.badge")
                        .font(.system(size: 10.5, weight: .semibold))
                        .foregroundStyle(Color.accentColor.opacity(0.9))
                }
            }
            .help(sourceApp.name)
        } else if let deviceIcon = item.source.deviceIconSystemName {
            Image(systemName: deviceIcon)
                .font(.system(size: 10.5, weight: .semibold))
                .foregroundStyle(Color.accentColor.opacity(0.9))
                .help(item.source.badgeText ?? "")
        }
    }

    private var iconSystemName: String {
        if item.desktopFileOffer != nil { return "arrow.down.document" }
        if item.isEmail {
            return "envelope.fill"
        }
        if item.isURL {
            return "link"
        }
        if item.isCode {
            return "chevron.left.forwardslash.chevron.right"
        }
        if item.isFileCollection {
            if item.singleFileSystemItemKind == .folder {
                return "folder.fill"
            }
            return item.fileURLs?.count ?? 0 > 1 ? "doc.on.doc.fill" : "doc.fill"
        }
        return "text.alignleft"
    }

    private var iconBackgroundColor: Color {
        switch iconPalette {
        case .text:
            return Color.secondary.opacity(colorScheme == .dark ? 0.18 : 0.10)
        case .email:
            return Color.blue.opacity(colorScheme == .dark ? 0.23 : 0.13)
        case .url:
            return Color.cyan.opacity(colorScheme == .dark ? 0.24 : 0.16)
        case .code:
            return Color.teal.opacity(colorScheme == .dark ? 0.22 : 0.14)
        case .file:
            return Color.indigo.opacity(colorScheme == .dark ? 0.24 : 0.14)
        case .folder:
            return Color.orange.opacity(colorScheme == .dark ? 0.24 : 0.16)
        }
    }

    private var iconForegroundColor: Color {
        switch iconPalette {
        case .text:
            return Color.primary.opacity(colorScheme == .dark ? 0.82 : 0.72)
        case .email:
            return Color.blue.opacity(colorScheme == .dark ? 0.94 : 0.86)
        case .url:
            return Color.cyan.opacity(colorScheme == .dark ? 0.96 : 0.9)
        case .code:
            return Color.teal.opacity(colorScheme == .dark ? 0.96 : 0.9)
        case .file:
            return Color.indigo.opacity(colorScheme == .dark ? 0.95 : 0.9)
        case .folder:
            return Color.orange.opacity(colorScheme == .dark ? 0.96 : 0.9)
        }
    }

    private enum TypeIconPalette {
        case text
        case email
        case url
        case code
        case file
        case folder
    }

    private var iconPalette: TypeIconPalette {
        if item.desktopFileOffer != nil { return item.containsFolders ? .folder : .file }
        if item.isEmail {
            return .email
        }
        if item.isURL {
            return .url
        }
        if item.isCode {
            return .code
        }
        if item.isFileCollection {
            return item.singleFileSystemItemKind == .folder ? .folder : .file
        }
        return .text
    }

    private var titleIconSize: CGFloat {
        item.isCode ? 18 : 16
    }

    private var titleIconSymbolSize: CGFloat {
        switch iconSystemName {
        case "chevron.left.forwardslash.chevron.right":
            return 9.5
        case "doc.on.doc.fill":
            return 9
        default:
            return 8.5
        }
    }

    // A transfer gains a local URL without changing its ID; a recopy can do the reverse.
    private struct ThumbnailRequest: Equatable {
        let id: UUID
        let url: URL?
        let pixels: Int
    }

    private var thumbnailPixels: Int {
        // Leave room for aspect-fill cropping of wide screenshots.
        max(1, Int((iconSize * displayScale * 2).rounded(.up)))
    }

    private func loadPreviewIfNeeded() {
        guard loadedPreview == nil else { return }
        if let data = item.previewImageData {
            let requestKey = "\(item.id.uuidString)#image-data#\(thumbnailPixels)"
            previewRequestKey = requestKey
            ClipboardPreviewImageProvider.shared.loadThumbnail(from: data, cacheKey: requestKey, maxPixelSize: thumbnailPixels) { image in
                guard previewRequestKey == requestKey else { return }
                loadedPreview = image
            }
            return
        }
        if item.isSingleImageFile, let url = item.singleFileURL {
            let requestKey = "\(item.id.uuidString)#\(url.path)#\(thumbnailPixels)"
            previewRequestKey = requestKey
            ClipboardPreviewImageProvider.shared.loadThumbnail(at: url, cacheKey: requestKey, maxPixelSize: thumbnailPixels) { image in
                guard previewRequestKey == requestKey else { return }
                loadedPreview = image
            }
        }
    }

    private func loadSourceBadgeIfNeeded() {
        guard sourceBadgeIcon == nil, let sourceApp = item.sourceApp else { return }
        let requestKey = sourceApp.bundleID
        sourceBadgeRequestKey = requestKey
        ClipboardSourceAppIconProvider.shared.loadIcon(for: sourceApp) { icon in
            guard sourceBadgeRequestKey == requestKey else { return }
            sourceBadgeIcon = icon
        }
    }

    private var showsImageThumbnail: Bool {
        item.isImage || item.isSingleImageFile
    }
}

final class ClipboardRowAnchor {
    weak var view: NSView?

    init(_ view: NSView?) {
        self.view = view
    }
}

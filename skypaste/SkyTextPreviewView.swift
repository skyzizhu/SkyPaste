import AppKit
import SwiftUI
import Translation

struct TextPreviewView: View {
    @ObservedObject var store: ClipboardStore
    let item: ClipboardItem
    let text: String
    let onCopy: () -> Void
    let onOpenURL: (() -> Void)?
    let onOpenEmail: (() -> Void)?
    let startTranslation: Bool

    @State private var isTranslationPresented = false

    private var currentItem: ClipboardItem {
        store.items.first(where: { $0.id == item.id }) ?? item
    }

    private var headerActions: [PreviewHeaderAction] {
        var actions = [
            PreviewHeaderAction(
                title: currentItem.isURL ? L10n.tr("menu.copy_link") : L10n.tr("menu.copy"),
                systemImage: "doc.on.doc",
                action: onCopy
            )
        ]

        if let onOpenURL {
            actions.append(
                PreviewHeaderAction(
                    title: L10n.tr("menu.open_in_browser"),
                    systemImage: "safari",
                    action: onOpenURL
                )
            )
        }

        if let onOpenEmail {
            actions.append(
                PreviewHeaderAction(
                    title: L10n.tr("menu.open_email"),
                    systemImage: "envelope",
                    action: onOpenEmail
                )
            )
        }

        if currentItem.isCode {
            actions.append(
                PreviewHeaderAction(
                    title: L10n.tr("menu.open_in_editor"),
                    systemImage: "curlybraces.square",
                    action: { CodeEditorService.open(currentItem) }
                )
            )
        }

        if currentItem.supportsTranslation {
            actions.append(
                PreviewHeaderAction(
                    title: L10n.tr("menu.translate"),
                    systemImage: "translate",
                    action: { isTranslationPresented = true }
                )
            )
        }

        return actions
    }

    private var previewTitle: String {
        if currentItem.isEmail {
            return L10n.tr("preview.email_title")
        }

        if currentItem.isURL {
            return L10n.tr("preview.url_title")
        }

        if currentItem.isCode {
            return L10n.tr("preview.code_title")
        }

        return L10n.tr("preview.text_title")
    }

    var body: some View {
        VStack(spacing: 0) {
            PreviewHeaderView(
                store: store,
                title: previewTitle,
                secondaryText: currentItem.subtitle,
                item: currentItem
            ) {
                Group {
                    PreviewHeaderFavoriteButton(isFavorite: currentItem.isFavorite) {
                        store.toggleFavorite(for: item.id)
                    }

                    ForEach(headerActions) { PreviewHeaderActionButton(action: $0) }

                    if currentItem.supportsSharing {
                        PreviewHeaderShareButton(item: currentItem)
                    }
                }
            }

            Divider()

            ScrollView {
                Text(verbatim: text)
                    .font(.system(size: currentItem.isCode ? 13 : 14, weight: .regular, design: currentItem.isCode ? .monospaced : .default))
                    .lineSpacing(currentItem.isCode ? 3 : 5)
                    .foregroundStyle(.primary)
                    .textSelection(.enabled)
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .padding(.horizontal, 20)
                    .padding(.vertical, 16)
            }
            .translationPresentation(isPresented: $isTranslationPresented, text: text)
            .background(
                LinearGradient(
                    colors: [
                        Color(nsColor: .windowBackgroundColor),
                        Color.accentColor.opacity(0.05)
                    ],
                    startPoint: .topLeading,
                    endPoint: .bottomTrailing
                )
            )
        }
        .frame(minWidth: 680, minHeight: 480)
        .background(Color(nsColor: .windowBackgroundColor))
        .task(id: item.id) {
            guard startTranslation && currentItem.supportsTranslation else { return }
            await Task.yield()
            isTranslationPresented = true
        }
    }
}

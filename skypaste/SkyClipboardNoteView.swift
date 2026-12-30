import SwiftUI

struct ClipboardNoteButton: View {
    let item: ClipboardItem
    let action: () -> Void

    var body: some View {
        Button(action: action) {
            Label(L10n.tr(item.note.isEmpty ? "note.add" : "note.edit"),
                  systemImage: item.note.isEmpty ? "note.text.badge.plus" : "square.and.pencil")
        }
    }
}

struct PreviewNoteButton: View {
    @ObservedObject var store: ClipboardStore
    let fingerprint: String
    var compact = false
    @State private var editing: ClipboardItem?

    var body: some View {
        content.sheet(item: $editing) { ClipboardNoteEditor(item: $0, store: store) }
    }

    @ViewBuilder private var content: some View {
        if let live = store.items.first(where: { $0.fingerprint == fingerprint }) {
            let title = L10n.tr(live.note.isEmpty ? "note.add" : "note.edit")
            Button { editing = live } label: {
                HStack(spacing: 5) {
                    Image(systemName: live.note.isEmpty ? "note.text.badge.plus" : "note.text")
                        .foregroundStyle(Color.accentColor)
                    if !compact {
                        Text(verbatim: live.note.isEmpty ? title : live.noteSummary)
                            .lineLimit(1)
                            .foregroundStyle(live.note.isEmpty ? Color.accentColor : Color.primary)
                    }
                    if !compact && !live.note.isEmpty {
                        Image(systemName: "pencil").font(.caption).foregroundStyle(.secondary)
                    }
                }
                .font(.system(size: 12, weight: .medium))
                .padding(.horizontal, compact ? 7 : 10)
                .padding(.vertical, 6)
                .background(Color.primary.opacity(0.055), in: RoundedRectangle(cornerRadius: 9))
                .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .frame(maxWidth: compact ? 30 : 220, alignment: .trailing)
            .help(live.note.isEmpty ? title : live.note)
            .accessibilityLabel(title)
            .accessibilityValue(live.note)
        }
    }
}

struct ClipboardNoteEditor: View {
    let item: ClipboardItem
    let store: ClipboardStore
    @Environment(\.dismiss) private var dismiss
    @FocusState private var focused: Bool
    @State private var draft: String
    @State private var confirmingDeletion = false
    @State private var errorKey: String?

    init(item: ClipboardItem, store: ClipboardStore) {
        self.item = item
        self.store = store
        _draft = State(initialValue: item.note)
    }

    var body: some View {
        let trimmed = draft.trimmingCharacters(in: .whitespacesAndNewlines)
        let title = L10n.tr(item.note.isEmpty ? "note.add" : "note.edit")
        VStack(alignment: .leading, spacing: 14) {
            HStack(spacing: 10) {
                Image(systemName: confirmingDeletion ? "trash" : "note.text")
                    .font(.system(size: 16, weight: .medium))
                    .foregroundStyle(confirmingDeletion ? Color.red : Color.accentColor)
                    .frame(width: 34, height: 34)
                    .background((confirmingDeletion ? Color.red : Color.accentColor).opacity(0.10),
                                in: RoundedRectangle(cornerRadius: 10))
                VStack(alignment: .leading, spacing: 3) {
                    Text(confirmingDeletion ? L10n.tr("note.confirm_delete") : title)
                        .font(.system(size: 15, weight: .semibold, design: .rounded))
                    Text(verbatim: item.title)
                        .font(.callout)
                        .foregroundStyle(.secondary)
                        .lineLimit(1)
                        .truncationMode(.middle)
                }
            }

            TextEditor(text: $draft)
                .font(.system(size: 14))
                .lineSpacing(3)
                .scrollContentBackground(.hidden)
                .padding(9)
                .frame(height: 120)
                .background(Color(nsColor: .textBackgroundColor), in: RoundedRectangle(cornerRadius: 10))
                .overlay {
                    RoundedRectangle(cornerRadius: 10)
                        .strokeBorder(focused ? Color.accentColor.opacity(0.6) : Color.primary.opacity(0.12))
                        .allowsHitTesting(false)
                }
                .focused($focused)
                .disabled(confirmingDeletion)
                .accessibilityLabel(title)

            if let errorKey {
                Text(L10n.tr(errorKey)).font(.callout).foregroundStyle(.red).fixedSize(horizontal: false, vertical: true)
            }

            HStack(spacing: 10) {
                if !item.note.isEmpty && !confirmingDeletion {
                    Button {
                        focused = false
                        confirmingDeletion = true
                    } label: {
                        Image(systemName: "trash")
                            .frame(width: 28, height: 26)
                            .contentShape(Rectangle())
                    }
                    .buttonStyle(.borderless)
                    .foregroundStyle(.secondary)
                    .help(L10n.tr("note.delete"))
                    .accessibilityLabel(L10n.tr("note.delete"))
                }
                Spacer()
                Button(L10n.tr("menu.cancel")) {
                    if confirmingDeletion {
                        confirmingDeletion = false
                        focused = true
                    } else {
                        dismiss()
                    }
                }
                .keyboardShortcut(.cancelAction)

                if confirmingDeletion {
                    Button(L10n.tr("note.delete"), role: .destructive) { save("") }
                        .buttonStyle(.borderedProminent)
                        .tint(.red)
                } else {
                    Button(L10n.tr("note.save")) { save(trimmed) }
                        .buttonStyle(.borderedProminent)
                        .keyboardShortcut("s", modifiers: .command)
                        .disabled(trimmed.isEmpty || trimmed == item.note)
                }
            }
            .frame(height: 28)
        }
        .frame(width: 312)
        .padding(18)
        .onAppear { focused = true }
    }

    private func save(_ text: String) {
        do {
            try store.updateNote(text, for: item)
            dismiss()
        } catch ClipboardStore.NoteError.missing {
            errorKey = "note.missing"
        } catch ClipboardStore.NoteError.changed {
            errorKey = "note.changed"
        } catch {
            errorKey = "note.failed"
        }
    }
}

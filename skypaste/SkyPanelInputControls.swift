import SwiftUI

struct ClipboardHeaderButtonBackground: View {
    let fill: Color
    var stroke: Color? = nil
    @Environment(\.colorScheme) private var scheme

    var body: some View {
        let dark = scheme == .dark
        let shape = RoundedRectangle(cornerRadius: 9, style: .continuous)
        shape.fill(fill)
            .overlay {
                shape.stroke(stroke ?? Color.primary.opacity(dark ? 0.08 : 0.06), lineWidth: dark ? 1 : 0.9)
            }
    }
}

struct CapturePauseButton: View {
    let fill: Color
    @Binding var paused: Bool
    @Environment(\.colorScheme) private var scheme

    var body: some View {
        let dark = scheme == .dark
        let title = L10n.tr(paused ? "history.resume" : "history.pause")
        Button { paused.toggle() } label: {
            Image(systemName: paused ? "play.circle.fill" : "pause.circle")
                .font(.system(size: 15, weight: .medium))
                .foregroundStyle(paused ? Color.accentColor : Color.primary.opacity(dark ? 0.88 : 0.76))
                .frame(width: 24, height: 24)
                .background(ClipboardHeaderButtonBackground(fill: fill))
                .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .help(title)
        .accessibilityLabel(title)
    }
}

struct HistoryStatusView: View {
    @ObservedObject var store: ClipboardStore
    @ObservedObject var settings: AppSettings

    var body: some View {
        if store.undoCount > 0 || settings.capturePaused {
            HStack(spacing: 12) {
                if store.undoCount > 0 {
                    Text(L10n.format("history.deleted", store.undoCount))
                    Button(L10n.tr("history.undo")) { store.undoDelete() }
                } else {
                    Text(L10n.tr("history.paused"))
                    Button(L10n.tr("history.resume")) { settings.capturePaused = false }
                }
            }
            .font(.system(size: 12, weight: .medium))
            .buttonStyle(.borderedProminent)
            .controlSize(.small)
            .padding(.leading, 14)
            .padding(.trailing, 6)
            .padding(.vertical, 5)
            .background(.regularMaterial, in: Capsule())
        }
    }
}

struct DeferredSearchField: View {
    let placeholder: String
    let query: String
    let font: Font
    let iconFont: Font
    let clearIconFont: Font
    let horizontalPadding: CGFloat
    let verticalPadding: CGFloat
    let cornerRadius: CGFloat
    let onQueryChange: (String) -> Void
    let onClose: () -> Void

    @FocusState private var isFocused: Bool
    @State private var draft: String
    @State private var pendingUpdate: DispatchWorkItem?

    init(
        placeholder: String,
        query: String,
        font: Font,
        iconFont: Font,
        clearIconFont: Font,
        horizontalPadding: CGFloat,
        verticalPadding: CGFloat,
        cornerRadius: CGFloat,
        onQueryChange: @escaping (String) -> Void,
        onClose: @escaping () -> Void
    ) {
        self.placeholder = placeholder
        self.query = query
        self.font = font
        self.iconFont = iconFont
        self.clearIconFont = clearIconFont
        self.horizontalPadding = horizontalPadding
        self.verticalPadding = verticalPadding
        self.cornerRadius = cornerRadius
        self.onQueryChange = onQueryChange
        self.onClose = onClose
        _draft = State(initialValue: query)
    }

    private func option(_ token: String, _ key: String) -> some View {
        let tokens = ClipboardSearchQuery.tokens(draft)
        let index = tokens.firstIndex { $0.lowercased() == token }
        return Button {
            var updated = tokens
            if let index { updated.remove(at: index) } else { updated.append(token) }
            draft = updated.joined(separator: " ")
            isFocused = true
        } label: {
            Label(L10n.tr(key), systemImage: index == nil ? "plus" : "checkmark")
        }
    }

    var body: some View {
        HStack(spacing: 10) {
            Image(systemName: "magnifyingglass")
                .font(iconFont)
                .foregroundStyle(.secondary)

            TextField(placeholder, text: $draft)
                .textFieldStyle(.plain)
                .font(font)
                .focused($isFocused)
                .help(L10n.tr("history.example"))

            Menu {
                option("fav", "filter.favorites")
                option("today", "section.today")
                option("yesterday", "section.yesterday")
                option("date:7d", "history.week")
                Divider()
                option("source:local", "history.local")
                option("source:phone", "filter.source_phone")
                option("source:desktop", "clipboard.source.desktop")
                Divider()
                ForEach(["text", "image", "file", "folder", "code", "url", "email"], id: \.self) { type in
                    option("type:" + type, "filter." + type)
                }
            } label: {
                Image(systemName: "line.3.horizontal.decrease.circle")
            }
            .menuStyle(.borderlessButton)
            .menuIndicator(.hidden)
            .fixedSize()
            .help(L10n.tr("history.filters"))
            .accessibilityLabel(L10n.tr("history.filters"))

            Button {
                pendingUpdate?.cancel()
                draft = ""
                onQueryChange("")
                onClose()
            } label: {
                Image(systemName: "xmark.circle.fill")
                    .font(clearIconFont)
                    .foregroundStyle(.secondary)
            }
            .buttonStyle(.plain)
        }
        .padding(.horizontal, horizontalPadding)
        .padding(.vertical, verticalPadding)
        .background(
            RoundedRectangle(cornerRadius: cornerRadius, style: .continuous)
                .fill(.thinMaterial)
        )
        .overlay {
            RoundedRectangle(cornerRadius: cornerRadius, style: .continuous)
                .stroke(Color.primary.opacity(0.08), lineWidth: 1)
        }
        .onAppear {
            draft = query
            DispatchQueue.main.async {
                isFocused = true
            }
        }
        .onChange(of: query) { _, newValue in
            if newValue != draft {
                draft = newValue
            }
        }
        .onChange(of: draft) { _, newValue in
            scheduleQueryUpdate(for: newValue)
        }
        .onDisappear {
            pendingUpdate?.cancel()
        }
    }

    private func scheduleQueryUpdate(for value: String) {
        pendingUpdate?.cancel()

        let task = DispatchWorkItem {
            onQueryChange(value)
        }
        pendingUpdate = task
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.10, execute: task)
    }
}

struct QuickPasteShortcuts: View {
    let onCopyAtIndex: (Int) -> Void

    var body: some View {
        VStack(spacing: 0) {
            Button("") { onCopyAtIndex(0) }.keyboardShortcut("1", modifiers: .command)
            Button("") { onCopyAtIndex(1) }.keyboardShortcut("2", modifiers: .command)
            Button("") { onCopyAtIndex(2) }.keyboardShortcut("3", modifiers: .command)
            Button("") { onCopyAtIndex(3) }.keyboardShortcut("4", modifiers: .command)
            Button("") { onCopyAtIndex(4) }.keyboardShortcut("5", modifiers: .command)
            Button("") { onCopyAtIndex(5) }.keyboardShortcut("6", modifiers: .command)
            Button("") { onCopyAtIndex(6) }.keyboardShortcut("7", modifiers: .command)
            Button("") { onCopyAtIndex(7) }.keyboardShortcut("8", modifiers: .command)
            Button("") { onCopyAtIndex(8) }.keyboardShortcut("9", modifiers: .command)
        }
    }
}

struct CopySelectionShortcut: View {
    let onCopySelected: () -> Void

    var body: some View {
        Button("") {
            onCopySelected()
        }
        .keyboardShortcut("c", modifiers: .command)
    }
}

import AppKit
import SwiftUI
import UniformTypeIdentifiers

struct PanelView: View {
    @Environment(\.colorScheme) private var colorScheme

    private struct DaySection: Identifiable {
        let day: Date
        let items: [ClipboardItem]

        var id: Date { day }
    }

    private struct Presentation {
        let favoriteItems: [ClipboardItem]
        let orderedItems: [ClipboardItem]
        let daySections: [DaySection]

        static let empty = Presentation(favoriteItems: [], orderedItems: [], daySections: [])
    }

    @ObservedObject var store: ClipboardStore
    @ObservedObject var settings: AppSettings
    @ObservedObject var transfers: TransferCenter
    let onPick: (ClipboardItem) -> Void
    let onCopy: (ClipboardItem) -> Void
    let onPreview: (ClipboardItem) -> Void
    let onTextPreview: (ClipboardItem) -> Void
    let onTranslateText: (ClipboardItem) -> Void
    let onFileSystemPreview: (ClipboardItem) -> Void
    let onOpenFileItem: (ClipboardItem) -> Void
    let onOpenContainingFolder: (ClipboardItem) -> Void
    let onCopyFileSystemPath: (ClipboardItem) -> Void
    let onOpenURL: (ClipboardItem) -> Void
    let onOpenEmail: (ClipboardItem) -> Void
    let onSaveAs: (ClipboardItem) -> Void
    let onClose: () -> Void

    @State private var selectedID: ClipboardItem.ID?
    @State private var pendingDeleteDay: DayDeletion?
    @State private var selectedFilter: ClipboardFilter = .all
    @State private var isSearchVisible = false
    @State private var pendingPrimaryAction: DispatchWorkItem?
    @State private var draggedFilter: ClipboardFilter?
    @State private var displayedFilters = ClipboardFilter.defaultDisplayOrder
    @State private var sourceSelection: ClipboardSourceSelection = .allApps
    @State private var sourceAppIcons: [String: NSImage] = [:]
    @State private var presentation = Presentation.empty
    @State private var isBatchSelectionMode = false
    @State private var batchSelection = Set<ClipboardItem.ID>()
    @State private var batchFeedbackMessage: String?
    @State private var pendingBatchFeedbackDismiss: DispatchWorkItem?
    @State private var rowAnchors: [ClipboardItem.ID: ClipboardRowAnchor] = [:]
    @State private var pendingSourceAppIconLoad: DispatchWorkItem?

    private func copyTimeText(_ date: Date) -> String {
        L10n.timeText(date)
    }

    private var startupNoticeFill: Color {
        colorScheme == .dark ? Color(nsColor: .controlBackgroundColor) : Color.white.opacity(0.6)
    }

    private var filterChipFill: Color {
        colorScheme == .dark ? Color(nsColor: .controlBackgroundColor) : Color.white.opacity(0.94)
    }

    private var selectedFilterChipFill: Color {
        Color.accentColor.opacity(colorScheme == .dark ? 0.32 : 0.16)
    }

    private var selectedFilterChipText: Color {
        Color.primary
    }

    private func filterChipTextColor(for filter: ClipboardFilter) -> Color {
        selectedFilter == filter ? selectedFilterChipText : Color.primary.opacity(colorScheme == .dark ? 0.82 : 0.72)
    }

    private func filterChipStrokeColor(for filter: ClipboardFilter) -> Color {
        if selectedFilter == filter {
            return colorScheme == .dark ? Color.primary.opacity(0.24) : Color.accentColor.opacity(0.16)
        }
        return colorScheme == .dark ? Color.primary.opacity(0.08) : Color.black.opacity(0.05)
    }

    private func filterChipShadowColor(for filter: ClipboardFilter) -> Color {
        guard selectedFilter == filter, colorScheme != .dark else { return .clear }
        return Color.accentColor.opacity(0.10)
    }

    private func filterChipHorizontalPadding(for filter: ClipboardFilter) -> CGFloat {
        filter == .favorites ? 9 : 11
    }

    private func selectFilter(_ filter: ClipboardFilter) {
        guard selectedFilter != filter else { return }
        selectedFilter = filter
    }

    private func persistDisplayedFilterOrder() {
        settings.saveFilterOrder(displayedFilters.filter(\.isUserReorderable))
    }

    private func moveFilterToFront(_ filter: ClipboardFilter) {
        guard filter.isUserReorderable else { return }
        var reorderable = displayedFilters.filter(\.isUserReorderable)
        reorderable.removeAll { $0 == filter }
        reorderable.insert(filter, at: 0)
        displayedFilters = ClipboardFilter.displayOrder(from: reorderable)
        persistDisplayedFilterOrder()
    }

    private func moveFilterToBack(_ filter: ClipboardFilter) {
        guard filter.isUserReorderable else { return }
        var reorderable = displayedFilters.filter(\.isUserReorderable)
        reorderable.removeAll { $0 == filter }
        reorderable.append(filter)
        displayedFilters = ClipboardFilter.displayOrder(from: reorderable)
        persistDisplayedFilterOrder()
    }

    private func resetDisplayedFilterOrder() {
        displayedFilters = ClipboardFilter.defaultDisplayOrder
        persistDisplayedFilterOrder()
    }

    private func refreshPresentation() {
        presentation = Self.makePresentation(
            filteredItems: filteredItemsForSelectedScope,
            selectedFilter: selectedFilter
        )
    }

    private func delete(_ item: ClipboardItem) {
        pendingPrimaryAction?.cancel()
        store.deleteItem(item.id)
        refreshPresentation()
        selectedID = presentation.orderedItems.first?.id
    }

    private func share(_ item: ClipboardItem) {
        selectedID = item.id
        DispatchQueue.main.async {
            ClipboardSharingService.presentPicker(
                for: store.itemForPreview(item),
                relativeTo: rowAnchors[item.id]?.view
            )
        }
    }

    private var selectedBatchItems: [ClipboardItem] {
        presentation.orderedItems.filter { batchSelection.contains($0.id) }
    }

    private var batchActionHasSelection: Bool {
        !batchSelection.isEmpty
    }

    private var batchFavoriteActionTitle: String {
        let selectedItems = selectedBatchItems
        guard !selectedItems.isEmpty else { return L10n.tr("panel.batch_favorite_selected") }
        return selectedItems.allSatisfy(\.isFavorite)
            ? L10n.tr("panel.batch_unfavorite_selected")
            : L10n.tr("panel.batch_favorite_selected")
    }

    private var batchFavoriteActionValue: Bool {
        let selectedItems = selectedBatchItems
        guard !selectedItems.isEmpty else { return true }
        return !selectedItems.allSatisfy(\.isFavorite)
    }

    private var allVisibleItemsSelected: Bool {
        !presentation.orderedItems.isEmpty && batchSelection.count == presentation.orderedItems.count
    }

    private func toggleBatchSelectionMode() {
        withAnimation(.easeOut(duration: 0.12)) {
            isBatchSelectionMode.toggle()
        }

        pendingPrimaryAction?.cancel()
        pendingBatchFeedbackDismiss?.cancel()

        if isBatchSelectionMode {
            if let selectedID {
                batchSelection = [selectedID]
            } else {
                batchSelection.removeAll()
            }
        } else {
            batchSelection.removeAll()
            batchFeedbackMessage = nil
        }
    }

    private func toggleBatchSelection(for item: ClipboardItem) {
        if batchSelection.contains(item.id) {
            batchSelection.remove(item.id)
        } else {
            batchSelection.insert(item.id)
        }
        selectedID = item.id
    }

    private func selectAllVisibleItems() {
        batchSelection = Set(presentation.orderedItems.map(\.id))
        selectedID = presentation.orderedItems.first?.id
    }

    private func clearBatchSelection() {
        batchSelection.removeAll()
    }

    private func applyBatchFavorite() {
        guard batchActionHasSelection else { return }
        let affectedCount = batchSelection.count
        let willFavorite = batchFavoriteActionValue
        store.setFavorite(batchFavoriteActionValue, for: batchSelection)
        refreshPresentation()
        showBatchFeedback(
            willFavorite
                ? L10n.format("panel.batch_favorite_success", affectedCount)
                : L10n.format("panel.batch_unfavorite_success", affectedCount)
        )
    }

    private func deleteSelectedItems() {
        guard batchActionHasSelection else { return }
        batchFeedbackMessage = nil
        store.deleteItems(batchSelection)
        batchSelection.removeAll()
        refreshPresentation()
        selectedID = presentation.orderedItems.first?.id
        if presentation.orderedItems.isEmpty {
            withAnimation(.easeOut(duration: 0.12)) {
                isBatchSelectionMode = false
            }
        }
    }

    private func showBatchFeedback(_ message: String) {
        pendingBatchFeedbackDismiss?.cancel()

        withAnimation(.easeOut(duration: 0.14)) {
            batchFeedbackMessage = message
        }

        let dismissWorkItem = DispatchWorkItem {
            withAnimation(.easeInOut(duration: 0.16)) {
                batchFeedbackMessage = nil
            }
        }
        pendingBatchFeedbackDismiss = dismissWorkItem
        DispatchQueue.main.asyncAfter(deadline: .now() + 1.7, execute: dismissWorkItem)
    }

    private static func makePresentation(filteredItems: [ClipboardItem], selectedFilter: ClipboardFilter) -> Presentation {
        let favoriteItems: [ClipboardItem]
        let daySource: [ClipboardItem]

        switch selectedFilter {
        case .all:
            favoriteItems = []
            daySource = filteredItems
        case .favorites:
            favoriteItems = filteredItems
            daySource = []
        default:
            favoriteItems = []
            daySource = filteredItems
        }

        let calendar = Calendar.current
        var daySections: [DaySection] = []
        var currentDay: Date?
        var currentItems: [ClipboardItem] = []

        for item in daySource {
            let day = calendar.startOfDay(for: item.createdAt)
            if let currentDay, currentDay != day {
                daySections.append(DaySection(day: currentDay, items: currentItems))
                currentItems.removeAll(keepingCapacity: true)
            }

            currentDay = day
            currentItems.append(item)
        }

        if let currentDay {
            daySections.append(DaySection(day: currentDay, items: currentItems))
        }

        return Presentation(
            favoriteItems: favoriteItems,
            orderedItems: filteredItems,
            daySections: daySections
        )
    }

    private func separatorInset(after item: ClipboardItem) -> CGFloat {
        item.isImage ? 64 : 12
    }

    private var contentAreaFill: Color {
        colorScheme == .dark ? Color(nsColor: .underPageBackgroundColor) : Color.white.opacity(0.76)
    }

    private var sectionCardFill: Color {
        colorScheme == .dark ? Color(nsColor: .controlBackgroundColor) : Color.white.opacity(0.84)
    }

    private var actionButtonFill: Color {
        colorScheme == .dark ? Color(nsColor: .controlBackgroundColor) : Color.white.opacity(0.56)
    }

    private var isSearchActive: Bool {
        isSearchVisible || !store.appliedSearchText.isEmpty
    }

    private var contentScrollResetID: String {
        "\(selectedFilter.id)|\(store.appliedSearchText)|\(sourceSelection.cacheKey)"
    }

    private var baseItemsForSelectedFilter: [ClipboardItem] {
        store.items(for: selectedFilter)
    }

    private var availableSourceAppOptions: [ClipboardSourceAppOption] {
        store.sourceAppOptions(for: selectedFilter)
    }

    private var hasPhoneSourceItems: Bool {
        baseItemsForSelectedFilter.contains { $0.source.isDeviceSynced }
    }

    private var hasDesktopSourceItems: Bool {
        baseItemsForSelectedFilter.contains(where: ClipboardSourceSelection.desktop.matches)
    }

    private var filteredItemsForSelectedScope: [ClipboardItem] {
        baseItemsForSelectedFilter.filter(sourceSelection.matches)
    }

    private func validateSourceAppSelection() {
        switch sourceSelection {
        case .allApps:
            return
        case .phone:
            if !hasPhoneSourceItems {
                sourceSelection = .allApps
            }
        case .desktop:
            if !hasDesktopSourceItems {
                sourceSelection = .allApps
            }
        case .app(let bundleID):
            if !availableSourceAppOptions.contains(where: { $0.bundleID == bundleID }) {
                sourceSelection = .allApps
            }
        }
    }

    private var searchButtonFill: Color {
        if isSearchActive {
            return selectedFilterChipFill
        }
        return colorScheme == .dark ? Color(nsColor: .controlBackgroundColor) : Color.white.opacity(0.84)
    }

    private var searchButtonForeground: Color {
        if isSearchActive {
            return selectedFilterChipText
        }
        return Color.primary.opacity(colorScheme == .dark ? 0.84 : 0.76)
    }

    private var searchButtonStroke: Color {
        if isSearchActive {
            return colorScheme == .dark ? Color.white.opacity(0.18) : Color.accentColor.opacity(0.24)
        }
        return colorScheme == .dark ? Color.white.opacity(0.08) : Color.black.opacity(0.06)
    }

    private var searchButtonShadow: Color {
        guard isSearchActive else { return .clear }
        return colorScheme == .dark ? Color.black.opacity(0.18) : Color.accentColor.opacity(0.12)
    }

    var body: some View {
        ZStack {
            VStack(spacing: 14) {
                header
                if let startupNotice = store.startupNotice {
                    startupNoticeBanner(startupNotice)
                }
                if isSearchVisible {
                    searchBar
                        .transition(.move(edge: .top).combined(with: .opacity))
                }
                filterBar
                contentArea
                    .frame(maxHeight: .infinity, alignment: .top)
                if let batchFeedbackMessage, isBatchSelectionMode {
                    batchFeedbackBanner(batchFeedbackMessage)
                        .transition(.move(edge: .bottom).combined(with: .opacity))
                }
                HistoryStatusView(store: store, settings: settings)
                footer
            }

            QuickPasteShortcuts(onCopyAtIndex: copyItemAtIndex)
                .frame(width: 0, height: 0)
                .opacity(0.01)
                .allowsHitTesting(false)

            CopySelectionShortcut {
                copySelected()
            }
            .frame(width: 0, height: 0)
            .opacity(0.01)
            .allowsHitTesting(false)
        }
        .padding(.top, 16)
        .padding(.horizontal, 16)
        .padding(.bottom, 16)
        .frame(minWidth: 700, minHeight: 620, alignment: .top)
        .background(
            ZStack {
                Color(nsColor: .windowBackgroundColor)
                LinearGradient(
                    colors: [
                        Color.accentColor.opacity(0.08),
                        Color.clear,
                        Color.primary.opacity(0.03)
                    ],
                    startPoint: .topLeading,
                    endPoint: .bottomTrailing
                )
            }
        )
        .overlay {
            if let pendingDeleteDay {
                deleteDayConfirmationOverlay(for: pendingDeleteDay)
            }
        }
        .onAppear {
            displayedFilters = settings.orderedFilters
            refreshPresentation()
            selectedID = presentation.orderedItems.first?.id
            isSearchVisible = !store.appliedSearchText.isEmpty
            loadSourceAppIconsSoon()
        }
        .onChange(of: store.presentationRevision) { _, _ in
            validateSourceAppSelection()
            refreshPresentation()
        }
        .onReceive(NotificationCenter.default.publisher(for: .filterOrderSettingsChanged)) { _ in
            guard draggedFilter == nil else { return }
            displayedFilters = settings.orderedFilters
        }
        .onChange(of: presentation.orderedItems.map(\.id)) { _, ids in
            batchSelection = batchSelection.intersection(Set(ids))
            guard let selectedID else {
                self.selectedID = ids.first
                return
            }

            if !ids.contains(selectedID) {
                self.selectedID = ids.first
            }
        }
        .onChange(of: selectedFilter) { _, _ in
            batchFeedbackMessage = nil
            validateSourceAppSelection()
            refreshPresentation()
            selectedID = presentation.orderedItems.first?.id
        }
        .onChange(of: store.appliedSearchText) { _, _ in
            if !store.appliedSearchText.isEmpty {
                isSearchVisible = true
            }
            validateSourceAppSelection()
            refreshPresentation()
            selectedID = presentation.orderedItems.first?.id
        }
        .onChange(of: sourceSelection) { _, _ in
            refreshPresentation()
            selectedID = presentation.orderedItems.first?.id
        }
        .onChange(of: availableSourceAppOptions.map(\.bundleID)) { _, _ in
            loadSourceAppIconsSoon()
        }
        .onMoveCommand(perform: moveSelection)
        .onExitCommand {
            onClose()
        }
    }

    private func batchFeedbackBanner(_ text: String) -> some View {
        HStack(spacing: 8) {
            Image(systemName: "checkmark.circle.fill")
                .font(.system(size: 12, weight: .semibold))
                .foregroundStyle(Color.accentColor)

            Text(text)
                .font(.system(size: 12, weight: .medium, design: .rounded))
                .foregroundStyle(.secondary)
                .lineLimit(1)
                .minimumScaleFactor(0.8)

            Spacer(minLength: 0)
        }
        .padding(.horizontal, 12)
        .padding(.vertical, 9)
        .background(
            RoundedRectangle(cornerRadius: 14, style: .continuous)
                .fill(startupNoticeFill)
        )
        .overlay {
            RoundedRectangle(cornerRadius: 14, style: .continuous)
                .stroke(Color.primary.opacity(0.06), lineWidth: 1)
        }
    }

    private func deleteDayConfirmationOverlay(for selection: DayDeletion) -> some View {
        ZStack {
            Color.black
                .opacity(colorScheme == .dark ? 0.30 : 0.12)
                .ignoresSafeArea()
                .onTapGesture {
                    dismissDeleteConfirmation()
                }

            VStack(alignment: .leading, spacing: 12) {
                Text(L10n.tr("menu.delete_day_title"))
                    .font(.system(size: 16, weight: .semibold, design: .rounded))
                    .foregroundStyle(Color.primary)

                Text(L10n.format("menu.delete_day_message", selection.ids.count, selection.favoriteCount))
                    .font(.system(size: 13, weight: .medium, design: .rounded))
                    .foregroundStyle(Color.secondary)
                    .fixedSize(horizontal: false, vertical: true)

                HStack(spacing: 10) {
                    Spacer()
                    confirmationButton(title: L10n.tr("menu.cancel"), role: .cancel) {
                        dismissDeleteConfirmation()
                    }
                    confirmationButton(title: L10n.tr("menu.delete"), role: .destructive) {
                        dismissDeleteConfirmation()
                        DispatchQueue.main.async {
                            store.deleteItems(selection.ids)
                        }
                    }
                }
                .padding(.top, 4)
            }
            .padding(18)
            .frame(width: 380)
            .background(
                RoundedRectangle(cornerRadius: 20, style: .continuous)
                    .fill(.regularMaterial)
                    .overlay {
                        RoundedRectangle(cornerRadius: 20, style: .continuous)
                            .fill(deleteConfirmationCardTint)
                    }
                    .shadow(color: Color.black.opacity(colorScheme == .dark ? 0.38 : 0.12), radius: 24, y: 12)
            )
            .overlay {
                RoundedRectangle(cornerRadius: 20, style: .continuous)
                    .stroke(Color.primary.opacity(colorScheme == .dark ? 0.12 : 0.08), lineWidth: 1)
            }
        }
        .zIndex(50)
    }

    private func dismissDeleteConfirmation() {
        // Avoid an animated removal here: a fading overlay can keep intercepting clicks in popovers.
        pendingDeleteDay = nil
    }

    private var deleteConfirmationCardTint: Color {
        colorScheme == .dark
            ? Color(nsColor: .controlBackgroundColor).opacity(0.72)
            : Color(nsColor: .windowBackgroundColor).opacity(0.88)
    }

    private func confirmationButton(title: String, role: ButtonRole?, action: @escaping () -> Void) -> some View {
        Button(role: role, action: action) {
            Text(title)
                .font(.system(size: 12, weight: .semibold, design: .rounded))
                .foregroundStyle(role == .destructive ? Color(nsColor: .systemRed) : Color.primary.opacity(0.84))
                .lineLimit(1)
                .minimumScaleFactor(0.78)
                .padding(.horizontal, 14)
                .padding(.vertical, 8)
                .background(
                    Capsule(style: .continuous)
                        .fill(role == .destructive ? Color(nsColor: .systemRed).opacity(colorScheme == .dark ? 0.20 : 0.10) : actionButtonFill)
                )
                .overlay {
                    Capsule(style: .continuous)
                        .stroke(role == .destructive ? Color(nsColor: .systemRed).opacity(0.18) : Color.primary.opacity(0.08), lineWidth: 1)
                }
        }
        .buttonStyle(.plain)
    }

    private var header: some View {
        HStack(alignment: .top) {
            HStack(alignment: .top, spacing: 12) {
                appIconBadge(size: 44, cornerRadius: 10)

                VStack(alignment: .leading, spacing: 4) {
                    Text(L10n.tr("app.title"))
                        .font(.system(size: 22, weight: .semibold, design: .rounded))
                    Text(presentation.orderedItems.first(where: { $0.id == selectedID })?.desktopFileOffer != nil
                        ? L10n.tr("panel.transferHint")
                        : L10n.tr(settings.autoPasteEnabled ? "panel.shortcut_hint" : "panel.shortcut_hint_copy_only"))
                        .font(.system(size: 10, weight: .medium, design: .rounded))
                        .foregroundStyle(.secondary)
                }
            }
            .offset(y: -2)

            Spacer()

            Button { settings.capturePaused.toggle() } label: {
                Image(systemName: settings.capturePaused ? "play.circle.fill" : "pause.circle")
                    .font(.system(size: 15, weight: .medium))
                    .foregroundStyle(settings.capturePaused ? Color.accentColor : Color.secondary)
                    .frame(width: 24, height: 24)
            }
            .buttonStyle(.plain)
            .help(L10n.tr(settings.capturePaused ? "history.resume" : "history.pause"))
            .accessibilityLabel(L10n.tr(settings.capturePaused ? "history.resume" : "history.pause"))

            Button {
                toggleSearch()
            } label: {
                Image(systemName: isSearchActive ? "magnifyingglass.circle.fill" : "magnifyingglass")
                    .font(.system(size: 10, weight: .medium))
                    .foregroundStyle(searchButtonForeground)
                    .frame(width: 24, height: 24)
                    .background(
                        RoundedRectangle(cornerRadius: 9, style: .continuous)
                            .fill(searchButtonFill)
                    )
                    .overlay {
                        RoundedRectangle(cornerRadius: 9, style: .continuous)
                            .stroke(searchButtonStroke, lineWidth: colorScheme == .dark ? 1 : 0.9)
                    }
                    .shadow(color: searchButtonShadow, radius: 7, y: 2)
            }
            .buttonStyle(.plain)
            .help(L10n.tr("menu.search"))

            Button {
                toggleBatchSelectionMode()
            } label: {
                Image(systemName: isBatchSelectionMode ? "checklist.checked" : "checklist")
                    .font(.system(size: 10, weight: .medium))
                    .foregroundStyle(isBatchSelectionMode ? searchButtonForeground : Color.primary.opacity(colorScheme == .dark ? 0.84 : 0.76))
                    .frame(width: 24, height: 24)
                    .background(
                        RoundedRectangle(cornerRadius: 9, style: .continuous)
                            .fill(isBatchSelectionMode ? searchButtonFill : actionButtonFill)
                    )
                    .overlay {
                        RoundedRectangle(cornerRadius: 9, style: .continuous)
                            .stroke(
                                isBatchSelectionMode ? searchButtonStroke : Color.primary.opacity(colorScheme == .dark ? 0.08 : 0.06),
                                lineWidth: colorScheme == .dark ? 1 : 0.9
                            )
                    }
            }
            .buttonStyle(.plain)
            .help(L10n.tr("panel.batch_select"))

            Button {
                onClose()
            } label: {
                Image(systemName: "xmark")
                    .font(.system(size: 10, weight: .medium))
                    .frame(width: 24, height: 24)
                    .background(.thinMaterial, in: RoundedRectangle(cornerRadius: 9, style: .continuous))
            }
            .buttonStyle(.plain)
        }
    }

    private func appIconBadge(size: CGFloat, cornerRadius: CGFloat) -> some View {
        Image(nsImage: NSApp.applicationIconImage)
            .resizable()
            .interpolation(.high)
            .frame(width: size, height: size)
            .clipShape(RoundedRectangle(cornerRadius: cornerRadius, style: .continuous))
            .shadow(color: .black.opacity(colorScheme == .dark ? 0.18 : 0.08), radius: 6, y: 2)
    }

    private var searchBar: some View {
        DeferredSearchField(
            placeholder: L10n.tr("panel.search_placeholder"),
            query: store.appliedSearchText,
            font: .system(size: 15, weight: .medium),
            iconFont: .system(size: 14, weight: .medium),
            clearIconFont: .system(size: 13, weight: .semibold),
            horizontalPadding: 14,
            verticalPadding: 12,
            cornerRadius: 16,
            onQueryChange: store.setSearchQuery,
            onClose: closeSearch
        )
    }

    private var sourceAppFilterTitle: String {
        switch sourceSelection {
        case .allApps:
            return L10n.tr("filter.source_label")
        case .phone:
            return L10n.tr("filter.source_phone")
        case .desktop:
            return L10n.tr("clipboard.source.desktop")
        case .app(let bundleID):
            return availableSourceAppOptions.first(where: { $0.bundleID == bundleID })?.name
                ?? L10n.tr("filter.source_label")
        }
    }

    private var selectedSourceAppOption: ClipboardSourceAppOption? {
        guard case .app(let bundleID) = sourceSelection else { return nil }
        return availableSourceAppOptions.first(where: { $0.bundleID == bundleID })
    }

    private func toggleSearch() {
        if isSearchVisible {
            closeSearch()
            return
        }

        withAnimation(.snappy(duration: 0.18)) {
            isSearchVisible = true
        }
    }

    private func closeSearch() {
        store.setSearchQuery("")
        withAnimation(.snappy(duration: 0.18)) {
            isSearchVisible = false
        }
    }

    private func startupNoticeBanner(_ text: String) -> some View {
        HStack(spacing: 10) {
            Image(systemName: "info.circle")
                .font(.system(size: 13, weight: .semibold))
                .foregroundStyle(Color.accentColor)

            Text(text)
                .font(.system(size: 12, weight: .medium, design: .rounded))
                .foregroundStyle(.secondary)
                .frame(maxWidth: .infinity, alignment: .leading)

            Button {
                store.dismissStartupNotice()
            } label: {
                Image(systemName: "xmark")
                    .font(.system(size: 10, weight: .bold))
                    .foregroundStyle(.secondary)
                    .frame(width: 18, height: 18)
            }
            .buttonStyle(.plain)
        }
        .padding(.horizontal, 14)
        .padding(.vertical, 11)
        .background(
            RoundedRectangle(cornerRadius: 16, style: .continuous)
                .fill(startupNoticeFill)
        )
        .overlay {
            RoundedRectangle(cornerRadius: 16, style: .continuous)
                .stroke(Color.primary.opacity(0.06), lineWidth: 1)
        }
    }

    private var filterBar: some View {
        HStack(spacing: 10) {
            ScrollViewReader { proxy in
                ScrollView(.horizontal, showsIndicators: false) {
                    HStack(spacing: 8) {
                        ForEach(displayedFilters) { filter in
                            filterChip(for: filter)
                                .id(filter)
                        }
                    }
                    .padding(.horizontal, 2)
                }
                .onAppear {
                    proxy.scrollTo(selectedFilter, anchor: .center)
                }
                .onChange(of: selectedFilter) { _, filter in
                    withAnimation(.easeOut(duration: 0.12)) {
                        proxy.scrollTo(filter, anchor: .center)
                    }
                }
            }
            sourceAppMenu
        }
    }

    private var sourceAppMenu: some View {
        let isActive = sourceSelection != .allApps

        return Menu {
            Button {
                withAnimation(.easeOut(duration: 0.1)) {
                    sourceSelection = .allApps
                }
            } label: {
                HStack(spacing: 8) {
                    sourceAppMenuIcon(bundleID: nil, size: 14)
                    Text(L10n.tr("filter.source_all"))
                    if sourceSelection == .allApps {
                        Spacer()
                        Image(systemName: "checkmark")
                    }
                }
            }

            Divider()

            Button {
                withAnimation(.easeOut(duration: 0.1)) {
                    sourceSelection = .phone
                }
            } label: {
                HStack(spacing: 8) {
                    Image(systemName: "iphone.gen3")
                        .font(.system(size: 12, weight: .semibold))
                        .frame(width: 14, height: 14)
                    Text(L10n.tr("filter.source_phone"))
                    if sourceSelection == .phone {
                        Spacer()
                        Image(systemName: "checkmark")
                    }
                }
            }
            .disabled(!hasPhoneSourceItems)

            Button {
                withAnimation(.easeOut(duration: 0.1)) {
                    sourceSelection = .desktop
                }
            } label: {
                HStack(spacing: 8) {
                    Image(systemName: "desktopcomputer")
                        .font(.system(size: 12, weight: .semibold))
                        .frame(width: 14, height: 14)
                    Text(L10n.tr("clipboard.source.desktop"))
                    if sourceSelection == .desktop {
                        Spacer()
                        Image(systemName: "checkmark")
                    }
                }
            }
            .disabled(!hasDesktopSourceItems)

            if !availableSourceAppOptions.isEmpty {
                Divider()

                ForEach(availableSourceAppOptions) { app in
                    Button {
                        withAnimation(.easeOut(duration: 0.1)) {
                            sourceSelection = .app(bundleID: app.bundleID)
                        }
                    } label: {
                        HStack(spacing: 8) {
                            sourceAppMenuIcon(bundleID: app.bundleID, size: 14)
                            Text(app.name)
                            if sourceSelection == .app(bundleID: app.bundleID) {
                                Spacer()
                                Image(systemName: "checkmark")
                            }
                        }
                    }
                }
            }
        } label: {
            sourceAppButtonIcon(size: 16)
            .foregroundStyle(isActive ? selectedFilterChipText : Color.primary.opacity(colorScheme == .dark ? 0.82 : 0.72))
            .padding(.horizontal, 10)
            .padding(.vertical, 7)
            .background(
                Capsule(style: .continuous)
                    .fill(isActive ? selectedFilterChipFill : filterChipFill)
            )
            .overlay {
                Capsule(style: .continuous)
                    .stroke(
                        isActive
                            ? (colorScheme == .dark ? Color.primary.opacity(0.24) : Color.accentColor.opacity(0.16))
                            : Color.primary.opacity(colorScheme == .dark ? 0.08 : 0.05),
                        lineWidth: 1
                    )
            }
            .shadow(color: isActive ? filterChipShadowColor(for: .all) : .clear, radius: 6, y: 2)
        }
        .menuStyle(.borderlessButton)
        .menuIndicator(.hidden)
        .fixedSize(horizontal: true, vertical: false)
        .help(selectedSourceAppOption?.name ?? sourceAppFilterTitle)
    }

    @ViewBuilder
    private func sourceAppButtonIcon(size: CGFloat) -> some View {
        if sourceSelection == .phone {
            Image(systemName: "iphone.gen3")
                .font(.system(size: size - 2, weight: .semibold))
        } else if sourceSelection == .desktop {
            Image(systemName: "desktopcomputer")
                .font(.system(size: size - 2, weight: .semibold))
        } else if let selectedSourceAppOption, let icon = sourceAppIcons[selectedSourceAppOption.bundleID] {
            Image(nsImage: icon)
                .resizable()
                .interpolation(.high)
                .frame(width: size, height: size)
                .clipShape(RoundedRectangle(cornerRadius: 4, style: .continuous))
        } else {
            Image(systemName: "square.grid.2x2")
                .font(.system(size: size - 2, weight: .semibold))
        }
    }

    @ViewBuilder
    private func sourceAppMenuIcon(bundleID: String?, size: CGFloat) -> some View {
        if let bundleID, let icon = sourceAppIcons[bundleID] {
            Image(nsImage: icon)
                .resizable()
                .interpolation(.high)
                .frame(width: size, height: size)
                .clipShape(RoundedRectangle(cornerRadius: 4, style: .continuous))
        } else {
            Image(systemName: "square.grid.2x2")
                .font(.system(size: size - 2, weight: .semibold))
                .frame(width: size, height: size)
        }
    }

    private func loadSourceAppIconsIfNeeded() {
        for app in availableSourceAppOptions where sourceAppIcons[app.bundleID] == nil {
            ClipboardSourceAppIconProvider.shared.loadIcon(
                for: ClipboardSourceApp(bundleID: app.bundleID, name: app.name)
            ) { icon in
                guard let icon else { return }
                sourceAppIcons[app.bundleID] = icon
            }
        }
    }

    private func loadSourceAppIconsSoon() {
        pendingSourceAppIconLoad?.cancel()
        let task = DispatchWorkItem {
            loadSourceAppIconsIfNeeded()
        }
        pendingSourceAppIconLoad = task
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.35, execute: task)
    }

    @ViewBuilder
    private func filterChip(for filter: ClipboardFilter) -> some View {
        let chip = Button {
            selectFilter(filter)
        } label: {
            HStack(spacing: 5) {
                if let symbolSystemName = filter.symbolSystemName {
                    Image(systemName: symbolSystemName)
                        .font(.system(size: filter == .favorites ? 8 : 10, weight: .semibold))
                }
                Text(filter.title)
                    .font(.system(size: 11, weight: .medium, design: .rounded))
            }
            .foregroundStyle(filterChipTextColor(for: filter))
            .padding(.horizontal, filterChipHorizontalPadding(for: filter))
            .padding(.vertical, 6)
            .background(
                Capsule(style: .continuous)
                    .fill(selectedFilter == filter ? selectedFilterChipFill : filterChipFill)
            )
            .overlay {
                Capsule(style: .continuous)
                    .stroke(
                        filterChipStrokeColor(for: filter),
                        lineWidth: colorScheme == .dark ? 1 : 0.75
                    )
            }
            .shadow(color: filterChipShadowColor(for: filter), radius: 6, y: 2)
        }
        .buttonStyle(.plain)
        .contextMenu {
            if filter.isUserReorderable {
                Button(L10n.tr("filter.move_first")) {
                    moveFilterToFront(filter)
                }
                Button(L10n.tr("filter.move_last")) {
                    moveFilterToBack(filter)
                }
                Divider()
            }
            Button(L10n.tr("filter.reset_order")) {
                resetDisplayedFilterOrder()
            }
        }

        if filter.isUserReorderable {
            chip
                .opacity(draggedFilter == filter ? 0.78 : 1)
                .onDrag {
                    draggedFilter = filter
                    return NSItemProvider(object: filter.rawValue as NSString)
                }
                .onDrop(
                    of: [UTType.plainText.identifier],
                    delegate: ClipboardFilterDropDelegate(
                        destinationFilter: filter,
                        displayedFilters: $displayedFilters,
                        draggedFilter: $draggedFilter,
                        onCommit: { _ in
                            persistDisplayedFilterOrder()
                        }
                    )
                )
        } else {
            chip
        }
    }

    private var contentArea: some View {
        ScrollViewReader { proxy in
            ScrollView {
                LazyVStack(alignment: .leading, spacing: 16) {
                    if presentation.orderedItems.isEmpty {
                        emptyStateCard(
                            title: isSearchActive ? L10n.tr("panel.search_empty_title") : L10n.tr("panel.empty_title"),
                            message: emptyStateMessage,
                            showsClearSearch: isSearchActive
                        )
                    } else {
                        if !presentation.favoriteItems.isEmpty {
                            sectionCard(
                                title: L10n.tr("section.favorites"),
                                items: presentation.favoriteItems,
                                allowDeleteDay: false
                            )
                        }

                        ForEach(presentation.daySections) { section in
                            sectionCard(
                                title: L10n.sectionTitle(for: section.day),
                                items: section.items,
                                allowDeleteDay: true,
                                onDeleteDay: {
                                    pendingDeleteDay = DayDeletion(section.items)
                                }
                            )
                        }
                    }
                }
                .id("content-top")
                .padding(12)
                .frame(maxWidth: .infinity, alignment: .leading)
            }
            .onChange(of: contentScrollResetID) { _, _ in
                proxy.scrollTo("content-top", anchor: .top)
            }
        }
        .background(
            RoundedRectangle(cornerRadius: 20, style: .continuous)
                .fill(contentAreaFill)
        )
        .overlay {
            RoundedRectangle(cornerRadius: 20, style: .continuous)
                .stroke(Color.primary.opacity(0.05), lineWidth: 1)
        }
        .clipShape(RoundedRectangle(cornerRadius: 20, style: .continuous))
        .transaction { transaction in
            transaction.animation = nil
        }
    }

    private var emptyStateMessage: String {
        if isSearchActive {
            if selectedFilter == .all {
                return L10n.tr("panel.search_empty_message")
            }
            return L10n.format("panel.search_empty_message_scoped", selectedFilter.title)
        }

        if selectedFilter == .all {
            return L10n.tr("panel.empty_message")
        }

        return L10n.format("panel.empty_message_scoped", selectedFilter.title)
    }

    private func emptyStateCard(title: String, message: String, showsClearSearch: Bool) -> some View {
        VStack(spacing: 12) {
            Image(systemName: showsClearSearch ? "magnifyingglass.circle" : "tray")
                .font(.system(size: 30, weight: .medium))
                .foregroundStyle(Color.secondary.opacity(colorScheme == .dark ? 0.9 : 0.7))

            Text(title)
                .font(.system(size: 15, weight: .semibold, design: .rounded))

            Text(message)
                .font(.system(size: 12.5, weight: .medium, design: .rounded))
                .foregroundStyle(.secondary)
                .multilineTextAlignment(.center)
                .frame(maxWidth: 320)

            if showsClearSearch {
                actionButton(title: L10n.tr("panel.clear_search")) {
                    closeSearch()
                }
            }
        }
        .frame(maxWidth: .infinity)
        .frame(minHeight: 260)
        .padding(.horizontal, 20)
        .background(
            RoundedRectangle(cornerRadius: 18, style: .continuous)
                .fill(sectionCardFill)
        )
        .overlay {
            RoundedRectangle(cornerRadius: 18, style: .continuous)
                .stroke(Color.primary.opacity(0.04), lineWidth: 1)
        }
    }

    private var footer: some View {
        if isBatchSelectionMode {
            return AnyView(batchFooter)
        }

        return AnyView(defaultFooter)
    }

    private var defaultFooter: some View {
        let incoming = presentation.orderedItems.first { $0.id == selectedID }?.desktopFileOffer != nil
        return HStack(spacing: 10) {
            actionButton(title: incoming ? L10n.tr("transfer.title") : settings.autoPasteEnabled ? L10n.tr("panel.paste_selected") : L10n.tr("menu.copy_selected")) {
                performPrimaryAction()
            }
            .keyboardShortcut(.return, modifiers: [])
            .disabled(selectedID == nil)

            if !incoming {
                actionButton(title: L10n.tr("menu.copy")) {
                    copySelected()
                }
                .disabled(selectedID == nil)
            }

            Spacer(minLength: 0)
        }
    }

    private var batchFooter: some View {
        HStack(spacing: 10) {
            actionButton(title: allVisibleItemsSelected ? L10n.tr("panel.batch_clear_selection") : L10n.tr("panel.batch_select_all")) {
                if allVisibleItemsSelected {
                    clearBatchSelection()
                } else {
                    selectAllVisibleItems()
                }
            }

            actionButton(title: batchFavoriteActionTitle) {
                applyBatchFavorite()
            }
            .disabled(!batchActionHasSelection)

            actionButton(title: L10n.tr("panel.batch_delete_selected")) {
                deleteSelectedItems()
            }
            .disabled(!batchActionHasSelection)

            Spacer(minLength: 0)

            actionButton(title: L10n.tr("panel.batch_done")) {
                toggleBatchSelectionMode()
            }
        }
    }

    private func sectionCard(
        title: String,
        items: [ClipboardItem],
        allowDeleteDay: Bool,
        onDeleteDay: (() -> Void)? = nil
    ) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack(spacing: 8) {
                Text(title)
                    .font(.system(size: 13, weight: .semibold, design: .rounded))
                    .foregroundStyle(.secondary)

                Spacer()

                if allowDeleteDay, let onDeleteDay {
                    Button(action: onDeleteDay) {
                        Image(systemName: "trash")
                            .font(.system(size: 12, weight: .semibold))
                            .foregroundStyle(.secondary)
                    }
                    .buttonStyle(.plain)
                }
            }

            LazyVStack(spacing: 0) {
                ForEach(Array(items.enumerated()), id: \.element.id) { index, item in
                    rowView(for: item)

                    if index < items.count - 1 {
                        rowSeparator(inset: separatorInset(after: item))
                    }
                }
            }
            .padding(6)
            .background(
                RoundedRectangle(cornerRadius: 16, style: .continuous)
                    .fill(sectionCardFill)
            )
            .overlay {
                RoundedRectangle(cornerRadius: 16, style: .continuous)
                    .stroke(Color.primary.opacity(0.04), lineWidth: 1)
            }
        }
    }

    private func rowSeparator(inset: CGFloat) -> some View {
        Rectangle()
            .fill(Color.primary.opacity(0.08))
            .frame(height: 0.5)
            .padding(.leading, inset)
            .padding(.trailing, 12)
    }

    private func performPrimaryAction() {
        guard !isBatchSelectionMode else { return }
        pendingPrimaryAction?.cancel()
        guard let selected = presentation.orderedItems.first(where: { $0.id == selectedID }) else { return }
        if settings.autoPasteEnabled {
            onPick(selected)
        } else {
            onCopy(selected)
            onClose()
        }
    }

    private func copySelected() {
        guard !isBatchSelectionMode else { return }
        pendingPrimaryAction?.cancel()
        guard let selected = presentation.orderedItems.first(where: { $0.id == selectedID }) else { return }
        onCopy(selected)
    }

    private func copyItemAtIndex(_ index: Int) {
        guard !isBatchSelectionMode else { return }
        guard index >= 0, index < presentation.orderedItems.count else { return }
        let item = presentation.orderedItems[index]
        selectedID = item.id
        onCopy(item)
    }

    private func moveSelection(_ direction: MoveCommandDirection) {
        guard !presentation.orderedItems.isEmpty else {
            selectedID = nil
            return
        }

        guard let selectedID, let currentIndex = presentation.orderedItems.firstIndex(where: { $0.id == selectedID }) else {
            self.selectedID = presentation.orderedItems.first?.id
            return
        }

        switch direction {
        case .up:
            self.selectedID = presentation.orderedItems[max(0, currentIndex - 1)].id
        case .down:
            self.selectedID = presentation.orderedItems[min(presentation.orderedItems.count - 1, currentIndex + 1)].id
        default:
            break
        }
    }

    private func rowView(for item: ClipboardItem) -> some View {
        ClipboardRowView(
            item: item,
            timeText: copyTimeText(item.createdAt),
            transfer: item.desktopFileOffer == nil ? nil : transfers.jobs.first { $0.id == item.id },
            isSelected: isBatchSelectionMode ? batchSelection.contains(item.id) : selectedID == item.id,
            showsSelectionIndicator: isBatchSelectionMode,
            style: .popover,
            iconSize: 44,
            onPrimaryMouseDown: {
                pendingPrimaryAction?.cancel()
                selectedID = item.id
            },
            onSecondaryMouseDown: {
                pendingPrimaryAction?.cancel()
                selectedID = item.id
            },
            onAnchorViewChange: { view in
                DispatchQueue.main.async {
                    if let view {
                        rowAnchors[item.id] = ClipboardRowAnchor(view)
                    } else {
                        rowAnchors[item.id] = nil
                    }
                }
            },
            onResolveDragItem: { item in
                store.itemForPreview(item)
            },
            onPreview: item.isImage && !isBatchSelectionMode ? {
                pendingPrimaryAction?.cancel()
                selectedID = item.id
                onPreview(item)
            } : nil,
            onPreviewDoubleTap: item.isImage && !isBatchSelectionMode ? {
                handleRowDoubleTap(item)
            } : nil
        )
        .contentShape(Rectangle())
        .onTapGesture {
            handleRowTap(item)
        }
        .simultaneousGesture(
            TapGesture(count: 2)
                .onEnded {
                    handleRowDoubleTap(item)
                }
        )
        .contextMenu {
            Button {
                selectedID = item.id
                copySelected(item)
            } label: {
                Label(L10n.tr(item.desktopFileOffer == nil ? "menu.copy" : "file_sync.receive"),
                      systemImage: item.desktopFileOffer == nil ? "doc.on.doc" : "arrow.down.document")
            }
            if item.supportsSharing {
                Button {
                    share(item)
                } label: {
                    Label(L10n.tr("menu.share"), systemImage: "square.and.arrow.up")
                }
            }
            if item.supportsSaveAs {
                Button {
                    selectedID = item.id
                    onSaveAs(item)
                } label: {
                    Label(L10n.tr("menu.save_as"), systemImage: "square.and.arrow.down")
                }
            }
            if item.isFileCollection {
                Button {
                    selectedID = item.id
                    onOpenFileItem(item)
                } label: {
                    Label(
                        item.openActionTitle,
                        systemImage: item.singleFileSystemItemKind == .folder ? "folder" : "doc"
                    )
                }
            }
            if item.isSingleFile {
                Button {
                    selectedID = item.id
                    onOpenContainingFolder(item)
                } label: {
                    Label(L10n.tr("menu.reveal_in_finder"), systemImage: "folder.badge.gearshape")
                }
            }
            if item.isFileCollection {
                Button {
                    selectedID = item.id
                    onCopyFileSystemPath(item)
                } label: {
                    Label(L10n.tr("menu.copy_path"), systemImage: "text.alignleft")
                }
            }
            if item.isURL {
                Button {
                    selectedID = item.id
                    onOpenURL(item)
                } label: {
                    Label(L10n.tr("menu.open_in_browser"), systemImage: "safari")
                }
            }
            if item.isEmail {
                Button {
                    selectedID = item.id
                    onOpenEmail(item)
                } label: {
                    Label(L10n.tr("menu.open_email"), systemImage: "envelope")
                }
            }
            if item.isImage {
                Button {
                    selectedID = item.id
                    onPreview(item)
                } label: {
                    Label(L10n.tr("preview.open"), systemImage: "photo")
                }
            }
            if item.supportsTextPreview {
                Button {
                    selectedID = item.id
                    onTextPreview(item)
                } label: {
                    Label(L10n.tr("preview.text_open"), systemImage: "text.viewfinder")
                }
            }
            if item.isCode {
                Button {
                    selectedID = item.id
                    CodeEditorService.open(item)
                } label: {
                    Label(L10n.tr("menu.open_in_editor"), systemImage: "curlybraces.square")
                }
            }
            if item.supportsTranslation {
                Button {
                    selectedID = item.id
                    onTranslateText(item)
                } label: {
                    Label(L10n.tr("menu.translate"), systemImage: "translate")
                }
            }
            Button {
                selectedID = item.id
                store.toggleFavorite(for: item.id)
                refreshPresentation()
            } label: {
                Label(
                    item.isFavorite ? L10n.tr("menu.unfavorite") : L10n.tr("menu.favorite"),
                    systemImage: item.isFavorite ? "star.slash" : "star"
                )
            }
            Button(role: .destructive) {
                delete(item)
            } label: {
                Label(L10n.tr("menu.delete"), systemImage: "trash")
            }
        }
    }

    private func copySelected(_ item: ClipboardItem) {
        onCopy(item)
    }

    private func handleRowTap(_ item: ClipboardItem) {
        pendingPrimaryAction?.cancel()
        selectedID = item.id

        if isBatchSelectionMode {
            toggleBatchSelection(for: item)
            return
        }

        guard settings.autoPasteEnabled else { return }

        let task = DispatchWorkItem {
            if item.desktopFileOffer == nil { copySelected(item) }
        }
        pendingPrimaryAction = task
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.18, execute: task)
    }

    private func handleRowDoubleTap(_ item: ClipboardItem) {
        pendingPrimaryAction?.cancel()
        selectedID = item.id
        if isBatchSelectionMode {
            toggleBatchSelection(for: item)
            return
        }
        if item.isFileCollection || item.desktopFileOffer != nil {
            onFileSystemPreview(item)
            return
        }
        if item.isImage {
            onPreview(item)
            return
        }
        guard item.supportsTextPreview else { return }
        onTextPreview(item)
    }

    private func actionButton(title: String, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Text(title)
                .font(.system(size: 11, weight: .semibold, design: .rounded))
                .foregroundStyle(Color.primary.opacity(0.84))
                .lineLimit(1)
                .minimumScaleFactor(0.75)
                .padding(.horizontal, 12)
                .padding(.vertical, 8)
                .background(
                    Capsule(style: .continuous)
                        .fill(actionButtonFill)
                )
                .overlay {
                    Capsule(style: .continuous)
                        .stroke(Color.primary.opacity(0.08), lineWidth: 1)
                }
        }
        .buttonStyle(.plain)
    }
}

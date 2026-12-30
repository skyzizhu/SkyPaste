import AppKit
import Combine
import Foundation

// Freeze exactly the rendered rows when the confirmation opens.
struct DayDeletion {
    let ids: Set<UUID>
    let favoriteCount: Int

    init(_ items: [ClipboardItem]) {
        ids = Set(items.map(\.id))
        favoriteCount = items.filter(\.isFavorite).count
    }
}

@MainActor
final class ClipboardStore: ObservableObject {
    @Published private(set) var items: [ClipboardItem] = []
    @Published private(set) var filteredItems: [ClipboardItem] = []
    @Published private(set) var filteredItemsByFilter: [ClipboardFilter: [ClipboardItem]] = [:]
    @Published private(set) var sourceAppOptionsByFilter: [ClipboardFilter: [ClipboardSourceAppOption]] = [:]
    @Published private(set) var appliedSearchText: String = ""
    @Published private(set) var presentationRevision = 0
    @Published private(set) var statisticsRevision = 0
    @Published var startupNotice: String?
    var onLocalItemAdded: ((ClipboardItem) -> Void)?
    var onFreshLocalTextCopied: ((String) -> Void)?
    var onFreshLocalImageCopied: ((Data) -> Void)?
    var onFreshLocalFilesCopied: (([URL]) -> Void)?

    private let settings: AppSettings
    private let database: ClipboardDatabase?
    var historyURL: URL? { database?.fileURL }
    private let statisticsStore: ClipboardStatisticsStore?
    private let filterQueue = DispatchQueue(label: "com.huaibor.skypaste.search-filter", qos: .userInitiated)
    private let databaseWriteQueue = DispatchQueue(label: "com.huaibor.skypaste.database-write", qos: .utility)
    private var cancellables = Set<AnyCancellable>()
    private var filterWorkItem: DispatchWorkItem?
    private var filterGeneration: Int = 0
    private var suppressNextItemsFilterUpdate = false
    private var lastDesktopPasteboardWrite: Int?
    private var legacyImageKeys: [String: String] = [:]

    init(settings: AppSettings, database suppliedDatabase: ClipboardDatabase? = nil) {
        self.settings = settings
        let initialization = suppliedDatabase.map { DatabaseInitializationResult(database: $0, notice: nil) }
            ?? Self.makeDatabase()
        self.database = initialization.database
        self.statisticsStore = initialization.database.flatMap { database in
            let url = database.fileURL.deletingLastPathComponent().appendingPathComponent("statistics.sqlite")
            return try? ClipboardStatisticsStore(fileURL: url)
        }
        self.startupNotice = initialization.notice

        if let database {
            do {
                try database.clearAllSnippets()
                try database.trimToLimit(settings.historyLimit)
                items = try database.loadVisibleItems(historyLimit: settings.historyLimit).map { item in
                    var item = item
                    item.isSnippet = false
                    return ClipboardImageOptimizer.memoryOptimizedItem(item)
                }
            } catch {
                print("[ClipboardStore] Failed to load history: \(error)")
            }
        }

        if let statisticsStore {
            do {
                try statisticsStore.seedRetainedHistoryIfNeeded(items)
            } catch {
                print("[ClipboardStore] Failed to seed statistics from retained history: \(error)")
            }
        }

        settings.$capturePaused.dropFirst().removeDuplicates()
            .sink { [weak self] _ in
                // Skip remote probes of the pasteboard left behind during a pause.
                self?.lastDesktopPasteboardWrite = NSPasteboard.general.changeCount
            }
            .store(in: &cancellables)

        settings.$historyLimit
            .removeDuplicates()
            .dropFirst()
            .sink { [weak self] newLimit in
                self?.applyHistoryLimit(newLimit)
            }
            .store(in: &cancellables)

        // The initial publication builds the filter buckets once.
        $items
            .sink { [weak self] items in
                guard let self else { return }
                if self.suppressNextItemsFilterUpdate {
                    self.suppressNextItemsFilterUpdate = false
                    return
                }
                self.updateFilteredItems(items: items, query: self.appliedSearchText)
            }
            .store(in: &cancellables)

    }

    func itemsEligibleForCloudSync() -> [ClipboardItem] {
        CloudClipboardSyncPolicy.backfillUploadCandidates(from: items)
    }

    func add(_ item: ClipboardItem, publishLocalCopy: Bool = false) {
        var item = item
        guard !shouldFilterSensitiveContent(item) else { return }
        defer {
            if publishLocalCopy, item.source == .local {
                switch item.content {
                case .text(let text):
                    onFreshLocalTextCopied?(text)
                case .image(let data, _, _, false):
                    onFreshLocalImageCopied?(data)
                case .fileURLs(let urls, _) where !urls.isEmpty:
                    onFreshLocalFilesCopied?(urls)
                default:
                    break
                }
            }
        }
        preserveLocalMetadata(on: &item)

        let memoryItem = ClipboardImageOptimizer.memoryOptimizedItem(item)

        if let first = items.first, first.fingerprint == item.fingerprint {
            if publishLocalCopy || item.source == .desktopDevice || shouldRefreshTopItem(current: first, incoming: memoryItem) {
                persist(item)
                items[0] = memoryItem
                if item.source == .local {
                    onLocalItemAdded?(item)
                }
            }
            return
        }

        persist(item, recordStatistic: true)

        var updated = items.filter { $0.fingerprint != memoryItem.fingerprint }
        updated.insert(memoryItem, at: 0)
        replaceItemsForImmediateDisplay(applyingHistoryLimit(to: updated))

        if item.source == .local {
            onLocalItemAdded?(item)
        }
    }

    func addCloudSyncedItem(_ item: ClipboardItem) {
        var item = item
        guard !shouldFilterSensitiveContent(item) else { return }
        preserveLocalMetadata(on: &item)

        let existingItem = items.first { $0.fingerprint == item.fingerprint }
        guard CloudClipboardSyncPolicy.shouldApplyIncoming(item, over: existingItem) else {
            return
        }

        persist(item, recordStatistic: true)

        let memoryItem = ClipboardImageOptimizer.memoryOptimizedItem(item)
        var updated = items.filter { $0.fingerprint != memoryItem.fingerprint }
        let insertionIndex = updated.firstIndex { $0.createdAt < memoryItem.createdAt } ?? updated.endIndex
        updated.insert(memoryItem, at: insertionIndex)
        replaceItemsForImmediateDisplay(applyingHistoryLimit(to: updated))
    }

    func addDesktopText(id: UUID, text: String, deviceName: String, platform: String?) {
        addDesktopCopy(id: id, content: .text(text), fingerprint: "txt:\(text)", deviceName: deviceName, platform: platform)
    }

    private func imageKey(for data: Data) -> String {
        let key = ClipboardDecoder.imageFingerprint(data)
        let legacy = ClipboardDecoder.legacyImageFingerprint(data)
        // A legacy key only describes the header and length. Verify the original, not the thumbnail.
        guard let candidate = items.first(where: { $0.fingerprint == legacy }) else { return key }
        if legacyImageKeys[legacy] == nil,
           let bytes = try? database?.loadItem(id: candidate.id)?.previewImageData {
            legacyImageKeys[legacy] = ClipboardDecoder.imageFingerprint(bytes)
        }
        return legacyImageKeys[legacy] == key ? legacy : key
    }

    func addDesktopImage(id: UUID, png: Data, deviceName: String, platform: String?) {
        let content = ClipboardContent.image(data: png, name: nil, originalByteCount: png.count, previewOnly: false)
        addDesktopCopy(id: id, content: content, fingerprint: imageKey(for: png),
                       deviceName: deviceName, platform: platform)
    }

    func addDesktopFileOffer(id: UUID, offer: DesktopFileOffer, deviceName: String, platform: String?) {
        let payload = ClipboardFilePasteboardPayload(items: [], desktopOffer: offer)
        addDesktopCopy(id: id, content: .fileURLs(urls: [], pasteboardPayload: payload),
                       fingerprint: "desktop-file:\(id.uuidString)", deviceName: deviceName, platform: platform)
    }

    func completeDesktopFileOffer(id: UUID, urls: [URL]) -> ClipboardItem? {
        guard let index = items.firstIndex(where: { $0.id == id && $0.desktopFileOffer != nil }),
              let database else { return nil }
        let pending = items[index]
        let completed = ClipboardItem(id: id, createdAt: pending.createdAt,
            content: .fileURLs(urls: urls, pasteboardPayload: nil), fingerprint: pending.fingerprint,
            source: pending.source, sourceApp: pending.sourceApp, isFavorite: pending.isFavorite, note: pending.note)
        do {
            try database.save(completed, maxItems: settings.historyLimit)
            items[index] = completed
            return completed
        } catch {
            return nil
        }
    }

    private func addDesktopCopy(id: UUID, content: ClipboardContent, fingerprint: String, deviceName: String, platform: String?) {
        // A new message can deliberately repeat a previous copy. add() preserves
        // favorites and coalesces the content while refreshing origin and time.
        guard !items.contains(where: { $0.id == id }) else { return }
        let sourceID = switch platform ?? "" {
        case "mac": "desktop-platform:mac:\(deviceName)"
        case "windows": "desktop-platform:windows:\(deviceName)"
        default: "desktop:\(deviceName)"
        }
        let item = ClipboardItem(id: id, createdAt: Date(), content: content,
                                 fingerprint: fingerprint, source: .desktopDevice,
                                 sourceApp: ClipboardSourceApp(bundleID: sourceID, name: deviceName))
        add(item)
    }

    func captureCurrentPasteboardIfNeeded(acceptsLocalContent: Bool = true, publishLocalCopy: Bool = true) {
        guard !settings.capturePaused else { return }
        if lastDesktopPasteboardWrite == NSPasteboard.general.changeCount { return }
        switch ClipboardDecoder.decode(from: NSPasteboard.general, imageKey: imageKey(for:)) {
        case .none:
            return
        case .item(let decodedItem):
            var decodedItem = decodedItem
            if decodedItem.source == .local, !acceptsLocalContent {
                // Skip if this content is already in history anywhere: the pasteboard
            // still holds older copies, and re-adding would bump them to the top
            // with a wrong source tag.
            guard !items.contains(where: { $0.fingerprint == decodedItem.fingerprint }) else { return }
                // Universal Clipboard can arrive without a pasteboard changeCount bump or a stable remote marker.
                decodedItem = decodedItem.withSource(.universalClipboard)
            }
            if decodedItem.source == .universalClipboard, !settings.receiveUniversalClipboardEnabled {
                return
            }
            if decodedItem.source == .local, !acceptsLocalContent {
                return
            }
            if decodedItem.source == .local, shouldIgnoreCurrentFrontApp() {
                return
            }
            let item = attachCurrentFrontmostSourceApp(to: decodedItem)
            add(item, publishLocalCopy: publishLocalCopy)
        }
    }

    func copyToPasteboard(_ item: ClipboardItem) {
        let pasteboard = NSPasteboard.general
        ClipboardDecoder.write(fullResolutionItemIfNeeded(for: item) ?? item, to: pasteboard)
        if item.source == .desktopDevice {
            lastDesktopPasteboardWrite = pasteboard.changeCount
        }
    }

    func itemForPreview(_ item: ClipboardItem) -> ClipboardItem {
        fullResolutionItemIfNeeded(for: item) ?? item
    }

    enum NoteError: Error {
        case missing, changed, writeFailed
    }

    func updateNote(_ text: String, for original: ClipboardItem) throws {
        guard let index = items.firstIndex(where: { $0.fingerprint == original.fingerprint }) else {
            throw NoteError.missing
        }
        let note = text.replacingOccurrences(of: "\0", with: "").trimmingCharacters(in: .whitespacesAndNewlines)
        if items[index].note == note { return }
        guard items[index].note == original.note else { throw NoteError.changed }
        guard let database, try database.setNote(note, forID: items[index].id) else {
            throw NoteError.writeFailed
        }
        items[index].note = note
    }

    func toggleFavorite(for itemID: ClipboardItem.ID) {
        guard let index = items.firstIndex(where: { $0.id == itemID }) else { return }
        let newValue = !items[index].isFavorite

        if let database {
            do {
                try database.setFavorite(newValue, forID: itemID)
                if !newValue {
                    try database.trimToLimit(settings.historyLimit)
                }
            } catch {
                print("[ClipboardStore] Failed to update favorite: \(error)")
                return
            }
        }

        var updatedItems = items
        updatedItems[index].isFavorite = newValue
        replaceItemsForImmediateDisplay(applyingHistoryLimit(to: updatedItems))
    }

    @Published private(set) var undoCount = 0
    private var deletedItems: [ClipboardItem] = []
    private var undoTask: Task<Void, Never>?
    private var undoDeadline = ContinuousClock().now

    func deleteItem(_ itemID: ClipboardItem.ID) {
        deleteItems([itemID])
    }

    func deleteItems(_ itemIDs: Set<ClipboardItem.ID>) {
        let removed = items.filter { itemIDs.contains($0.id) }
        guard !removed.isEmpty else { return }
        do { try database?.deleteWithUndo(itemIDs) }
        catch {
            startupNotice = L10n.tr("history.delete_failed")
            return
        }
        if let first = items.first, itemIDs.contains(first.id) {
            lastDesktopPasteboardWrite = NSPasteboard.general.changeCount
        }
        undoTask?.cancel()
        deletedItems = removed
        undoCount = removed.count
        undoDeadline = ContinuousClock().now.advanced(by: .seconds(5))
        undoTask = Task { [weak self] in
            do { try await Task.sleep(for: .seconds(5)) } catch { return }
            guard !Task.isCancelled, let self else { return }
            self.database?.discardDeleted()
            self.deletedItems = []
            self.undoCount = 0
        }
        replaceItemsForImmediateDisplay(items.filter { !itemIDs.contains($0.id) })
    }

    func undoDelete() {
        guard undoCount > 0, ContinuousClock().now < undoDeadline else { return }
        do { try database?.restoreDeleted(limit: settings.historyLimit) }
        catch {
            startupNotice = L10n.tr("history.restore_failed")
            return
        }
        undoTask?.cancel()
        let ids = Set(items.map(\.id))
        let keys = Set(items.map(\.fingerprint))
        let restored = deletedItems.filter { !ids.contains($0.id) && !keys.contains($0.fingerprint) }
        deletedItems = []
        undoCount = 0
        let merged = (items + restored).sorted { $0.createdAt > $1.createdAt }
        replaceItemsForImmediateDisplay(applyingHistoryLimit(to: merged))
    }

    func setFavorite(_ isFavorite: Bool, for itemIDs: Set<ClipboardItem.ID>) {
        guard !itemIDs.isEmpty else { return }

        var updatedItems = items
        for index in updatedItems.indices where itemIDs.contains(updatedItems[index].id) {
            updatedItems[index].isFavorite = isFavorite
        }

        replaceItemsForImmediateDisplay(applyingHistoryLimit(to: updatedItems))

        guard let fileURL = database?.fileURL else { return }
        let idsToUpdate = Array(itemIDs)
        let historyLimit = isFavorite ? nil : settings.historyLimit
        databaseWriteQueue.async {
            do {
                try ClipboardDatabase.setFavorites(isFavorite, forIDs: idsToUpdate, in: fileURL, maxItems: historyLimit)
            } catch {
                print("[ClipboardStore] Failed to update selected favorites: \(error)")
            }
        }
    }

    func dismissStartupNotice() {
        startupNotice = nil
    }

    func setSearchQuery(_ query: String) {
        updateFilteredItems(items: items, query: query)
    }

    func items(for filter: ClipboardFilter) -> [ClipboardItem] {
        filteredItemsByFilter[filter] ?? []
    }

    func sourceAppOptions(for filter: ClipboardFilter) -> [ClipboardSourceAppOption] {
        sourceAppOptionsByFilter[filter] ?? []
    }

    private func replaceItemsForImmediateDisplay(_ newItems: [ClipboardItem]) {
        suppressNextItemsFilterUpdate = true
        items = newItems
        updateFilteredItems(items: newItems, query: appliedSearchText)
    }

    private func shouldIgnoreCurrentFrontApp() -> Bool {
        guard let app = NSWorkspace.shared.frontmostApplication else {
            return false
        }

        let candidates = [
            app.bundleIdentifier,
            app.localizedName
        ]
            .compactMap { $0?.trimmingCharacters(in: .whitespacesAndNewlines) }
            .map { $0.folding(options: [.caseInsensitive, .diacriticInsensitive], locale: .current) }

        return candidates.contains { settings.ignoredApps.contains($0) }
    }

    private func shouldFilterSensitiveContent(_ item: ClipboardItem) -> Bool {
        guard settings.privacyContentFilteringEnabled else {
            return false
        }

        return SensitiveClipboardContentFilter.shouldExclude(item)
    }

    private func attachCurrentFrontmostSourceApp(to item: ClipboardItem) -> ClipboardItem {
        guard item.source == .local else { return item }

        guard
            let app = NSWorkspace.shared.frontmostApplication,
            let bundleID = app.bundleIdentifier?.trimmingCharacters(in: .whitespacesAndNewlines),
            !bundleID.isEmpty
        else {
            return item.withSourceApp(nil)
        }

        let name = app.localizedName?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        guard !name.isEmpty else {
            return item.withSourceApp(nil)
        }

        return item.withSourceApp(ClipboardSourceApp(bundleID: bundleID, name: name))
    }

    var statisticsDatabaseURL: URL? {
        guard statisticsStore != nil, let database else { return nil }
        return database.fileURL.deletingLastPathComponent().appendingPathComponent("statistics.sqlite")
    }

    private func persist(_ item: ClipboardItem, recordStatistic: Bool = false) {
        guard let database else { return }

        do {
            try database.save(item, maxItems: settings.historyLimit)
            if recordStatistic {
                do {
                    try statisticsStore?.record(item)
                    if statisticsStore != nil {
                        statisticsRevision &+= 1
                    }
                } catch {
                    print("[ClipboardStore] Failed to record statistics: \(error)")
                }
            }
        } catch {
            print("[ClipboardStore] Failed to persist history: \(error)")
        }
    }

    private func applyHistoryLimit(_ limit: Int) {
        enforceHistoryLimit(limit: limit)

        guard let database else { return }

        do {
            try database.trimToLimit(limit)
        } catch {
            print("[ClipboardStore] Failed to trim history: \(error)")
        }
    }

    private func preserveLocalMetadata(on item: inout ClipboardItem) {
        item.isSnippet = false
        // Recopying can replace the UUID, but the local note belongs to the deduplicated content.
        if let existing = items.first(where: { $0.fingerprint == item.fingerprint }) {
            item.isFavorite = existing.isFavorite
            item.note = existing.note
            return
        }

        guard let database else { return }
        do {
            item.isFavorite = try database.favoriteState(forFingerprint: item.fingerprint) ?? item.isFavorite
        } catch {
            print("[ClipboardStore] Failed to load favorite state: \(error)")
        }
    }

    private func shouldRefreshTopItem(current: ClipboardItem, incoming: ClipboardItem) -> Bool {
        current.source != incoming.source ||
            current.title != incoming.title ||
            current.subtitle != incoming.subtitle ||
            current.isFavorite != incoming.isFavorite
    }

    private func fullResolutionItemIfNeeded(for item: ClipboardItem) -> ClipboardItem? {
        guard case .image(_, _, _, let previewOnly) = item.content, previewOnly else {
            return nil
        }

        guard let database else { return item }

        do {
            return try database.loadItem(id: item.id) ?? item
        } catch {
            print("[ClipboardStore] Failed to load full-resolution image: \(error)")
            return item
        }
    }

    private struct DatabaseInitializationResult {
        let database: ClipboardDatabase?
        let notice: String?
    }

    private static func makeDatabase() -> DatabaseInitializationResult {
        let fileManager = FileManager.default
        let baseDir = fileManager.urls(for: .applicationSupportDirectory, in: .userDomainMask).first ??
            URL(fileURLWithPath: NSTemporaryDirectory(), isDirectory: true)
        let appDir = baseDir.appendingPathComponent("SkyPaste", isDirectory: true)
        let dbURL = appDir.appendingPathComponent("history.sqlite", isDirectory: false)
        let legacyDir = baseDir.appendingPathComponent("mac-pastenow-clone", isDirectory: true)
        let legacyDBURL = legacyDir.appendingPathComponent("history.sqlite", isDirectory: false)

        do {
            try fileManager.createDirectory(at: appDir, withIntermediateDirectories: true)
            if !fileManager.fileExists(atPath: dbURL.path), fileManager.fileExists(atPath: legacyDBURL.path) {
                try fileManager.copyItem(at: legacyDBURL, to: dbURL)
            }
            return DatabaseInitializationResult(database: try ClipboardDatabase(fileURL: dbURL), notice: nil)
        } catch {
            if recoverCorruptedDatabaseIfNeeded(error, fileURL: dbURL, fileManager: fileManager) {
                do {
                    return DatabaseInitializationResult(
                        database: try ClipboardDatabase(fileURL: dbURL),
                        notice: L10n.tr("notice.database_recovered")
                    )
                } catch {
                    print("[ClipboardStore] Failed to initialize recovered db: \(error)")
                    return DatabaseInitializationResult(database: nil, notice: nil)
                }
            }

            print("[ClipboardStore] Failed to initialize db: \(error)")
            return DatabaseInitializationResult(database: nil, notice: nil)
        }
    }

    private static func recoverCorruptedDatabaseIfNeeded(_ error: Error, fileURL: URL, fileManager: FileManager) -> Bool {
        guard isDatabaseCorruption(error) else { return false }

        let timestamp = Self.recoveryTimestampFormatter.string(from: Date())
        let backupDir = fileURL.deletingLastPathComponent().appendingPathComponent("RecoveredDatabases", isDirectory: true)

        do {
            try fileManager.createDirectory(at: backupDir, withIntermediateDirectories: true)

            for candidate in sqliteSidecarURLs(for: fileURL) where fileManager.fileExists(atPath: candidate.path) {
                let backupURL = backupDir.appendingPathComponent(candidate.lastPathComponent + ".\(timestamp).bak")
                if fileManager.fileExists(atPath: backupURL.path) {
                    try fileManager.removeItem(at: backupURL)
                }
                try fileManager.copyItem(at: candidate, to: backupURL)
                try fileManager.removeItem(at: candidate)
            }

            print("[ClipboardStore] Recovered corrupted database. Backup saved under \(backupDir.path)")
            return true
        } catch {
            print("[ClipboardStore] Failed to recover corrupted database: \(error)")
            return false
        }
    }

    private static func isDatabaseCorruption(_ error: Error) -> Bool {
        if let dbError = error as? ClipboardDatabaseError {
            switch dbError {
            case .corruptionDetected:
                return true
            case .openFailed(let message), .prepareFailed(let message), .stepFailed(let message):
                return ClipboardDatabase.looksLikeCorruption(message)
            }
        }

        return ClipboardDatabase.looksLikeCorruption(String(describing: error))
    }

    private static func sqliteSidecarURLs(for fileURL: URL) -> [URL] {
        [
            fileURL,
            URL(fileURLWithPath: fileURL.path + "-wal"),
            URL(fileURLWithPath: fileURL.path + "-shm")
        ]
    }

    private static let recoveryTimestampFormatter: DateFormatter = {
        let formatter = DateFormatter()
        formatter.dateFormat = "yyyyMMdd-HHmmss"
        formatter.locale = Locale(identifier: "en_US_POSIX")
        return formatter
    }()

    private func updateFilteredItems(items: [ClipboardItem], query: String) {
        let trimmedQuery = query.trimmingCharacters(in: .whitespacesAndNewlines)
        appliedSearchText = trimmedQuery
        filterGeneration += 1
        let generation = filterGeneration

        filterWorkItem?.cancel()

        guard !trimmedQuery.isEmpty else {
            filteredItemsByFilter = Self.makeFilteredItemsByFilter(items: items, query: "")
            sourceAppOptionsByFilter = Self.makeSourceAppOptionsByFilter(itemsByFilter: filteredItemsByFilter)
            filteredItems = filteredItemsByFilter[.all] ?? items
            presentationRevision &+= 1
            return
        }

        let snapshot = items
        let workItem = DispatchWorkItem { [trimmedQuery] in
            let result = Self.makeFilteredItemsByFilter(items: snapshot, query: trimmedQuery)
            let sourceAppOptions = Self.makeSourceAppOptionsByFilter(itemsByFilter: result)
            DispatchQueue.main.async { [weak self] in
                guard let self else { return }
                guard self.filterGeneration == generation else { return }
                self.filteredItemsByFilter = result
                self.sourceAppOptionsByFilter = sourceAppOptions
                self.filteredItems = result[.all] ?? []
                self.presentationRevision &+= 1
            }
        }

        filterWorkItem = workItem
        filterQueue.async(execute: workItem)
    }

    private static func makeFilteredItemsByFilter(items: [ClipboardItem], query: String) -> [ClipboardFilter: [ClipboardItem]] {
        let parsedQuery = query.isEmpty ? nil : ClipboardSearchQuery(rawValue: query)
        var result = Dictionary(uniqueKeysWithValues: ClipboardFilter.allCases.map { ($0, [ClipboardItem]()) })

        for item in items {
            guard parsedQuery?.matches(item) ?? true else { continue }

            result[.all, default: []].append(item)

            if item.isFavorite {
                result[.favorites, default: []].append(item)
            }
            if ClipboardFilter.text.matches(item) {
                result[.text, default: []].append(item)
            }
            let kinds = item.fileSystemKinds
            if item.isImage || zip(item.fileURLs ?? [], kinds).contains(where: {
                $0.1 == .file && ClipboardItem.isImageFileURL($0.0)
            }) {
                result[.image, default: []].append(item)
            }
            if kinds.contains(.file) { result[.file, default: []].append(item) }
            if kinds.contains(.folder) { result[.folder, default: []].append(item) }
            if ClipboardFilter.code.matches(item) {
                result[.code, default: []].append(item)
            }
            if ClipboardFilter.url.matches(item) {
                result[.url, default: []].append(item)
            }
            if ClipboardFilter.email.matches(item) {
                result[.email, default: []].append(item)
            }
        }

        return result
    }

    private static func makeSourceAppOptionsByFilter(itemsByFilter: [ClipboardFilter: [ClipboardItem]]) -> [ClipboardFilter: [ClipboardSourceAppOption]] {
        var result = [ClipboardFilter: [ClipboardSourceAppOption]]()

        for filter in ClipboardFilter.allCases {
            var seen = Set<String>()
            let options = (itemsByFilter[filter] ?? [])
                .compactMap { item -> ClipboardSourceAppOption? in
                    guard item.source != .desktopDevice, let app = item.sourceApp,
                          seen.insert(app.bundleID).inserted else { return nil }
                    return ClipboardSourceAppOption(bundleID: app.bundleID, name: app.name)
                }
                .sorted { $0.name.localizedCaseInsensitiveCompare($1.name) == .orderedAscending }

            result[filter] = options
        }

        return result
    }

    private func enforceHistoryLimit(limit: Int? = nil) {
        items = applyingHistoryLimit(to: items, limit: limit)
    }

    private func applyingHistoryLimit(to sourceItems: [ClipboardItem], limit: Int? = nil) -> [ClipboardItem] {
        let resolvedLimit = max(0, limit ?? settings.historyLimit)
        guard resolvedLimit > 0 else {
            return sourceItems.filter(\.isFavorite)
        }

        var result: [ClipboardItem] = []
        result.reserveCapacity(min(sourceItems.count, resolvedLimit))

        var nonFavoriteCount = 0
        for item in sourceItems {
            if item.isFavorite {
                result.append(item)
                continue
            }

            guard nonFavoriteCount < resolvedLimit else { continue }
            result.append(item)
            nonFavoriteCount += 1
        }

        return result
    }
}

enum SensitiveClipboardContentFilter {
    private static let knownPasswordManagerFragments = [
        "1password",
        "agilebits",
        "bitwarden",
        "lastpass",
        "dashlane",
        "keeper",
        "enpass",
        "strongbox",
        "keychain access"
    ]

    private static let tokenPrefixes = [
        "sk-",
        "rk-",
        "ghp_",
        "github_pat_",
        "xoxb-",
        "xoxp-",
        "ya29.",
        "akia",
        "aiza",
        "bearer "
    ]

    static func shouldExclude(_ item: ClipboardItem) -> Bool {
        guard case .text(let rawText) = item.content else {
            return false
        }

        let text = rawText.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !text.isEmpty else {
            return false
        }

        if matchesKnownPasswordManager(item.sourceApp) {
            return true
        }

        return isVerificationCode(text)
            || isBankCardNumber(text)
            || isSensitiveToken(text)
    }

    private static func matchesKnownPasswordManager(_ sourceApp: ClipboardSourceApp?) -> Bool {
        guard let sourceApp else { return false }
        let haystack = [sourceApp.bundleID, sourceApp.name]
            .map {
                $0.folding(options: [.caseInsensitive, .diacriticInsensitive], locale: .current)
            }
            .joined(separator: " ")

        return knownPasswordManagerFragments.contains { haystack.contains($0) }
    }

    private static func isVerificationCode(_ text: String) -> Bool {
        let trimmed = text.trimmingCharacters(in: .whitespacesAndNewlines)
        if matches(trimmed, pattern: #"^\d{4,8}$"#) {
            return true
        }

        if matches(trimmed, pattern: #"^[A-Z0-9]{4,8}$"#) {
            return true
        }

        return matches(
            trimmed,
            pattern: #"(?i)(验证码|驗證碼|verification code|security code|otp|one[- ]time password)[^0-9A-Z]{0,12}[0-9A-Z]{4,8}"#
        )
    }

    private static func isBankCardNumber(_ text: String) -> Bool {
        let digits = text.unicodeScalars
            .filter(CharacterSet.decimalDigits.contains)
            .map(String.init)
            .joined()

        guard (13...19).contains(digits.count), luhnCheck(digits) else {
            return false
        }

        let allowed = CharacterSet(charactersIn: "0123456789 -")
        return text.unicodeScalars.allSatisfy { allowed.contains($0) || CharacterSet.whitespacesAndNewlines.contains($0) }
    }

    private static func isSensitiveToken(_ text: String) -> Bool {
        let trimmed = text.trimmingCharacters(in: .whitespacesAndNewlines)
        let lowercased = trimmed.lowercased()

        if tokenPrefixes.contains(where: { lowercased.hasPrefix($0) }) {
            return true
        }

        if matches(trimmed, pattern: #"^-----BEGIN [A-Z ]*PRIVATE KEY-----"#) {
            return true
        }

        if matches(trimmed, pattern: #"^[A-Za-z0-9\-_]+\.[A-Za-z0-9\-_]+\.[A-Za-z0-9\-_]+$"#) {
            return true
        }

        if matches(lowercased, pattern: #"(?i)(api[_ -]?key|access[_ -]?token|refresh[_ -]?token|secret[_ -]?key|client[_ -]?secret|private[_ -]?key|token)[:= ]+[A-Za-z0-9_\-\/+=]{12,}"#) {
            return true
        }

        return matches(trimmed, pattern: #"^[A-Za-z0-9_\-\/+=]{32,}$"#)
    }

    private static func matches(_ text: String, pattern: String) -> Bool {
        guard let regex = try? NSRegularExpression(pattern: pattern) else {
            return false
        }

        let range = NSRange(text.startIndex..<text.endIndex, in: text)
        return regex.firstMatch(in: text, options: [], range: range) != nil
    }

    private static func luhnCheck(_ digits: String) -> Bool {
        var sum = 0
        let reversedDigits = digits.reversed().compactMap { $0.wholeNumberValue }

        for (index, digit) in reversedDigits.enumerated() {
            if index.isMultiple(of: 2) {
                sum += digit
            } else {
                let doubled = digit * 2
                sum += doubled > 9 ? doubled - 9 : doubled
            }
        }

        return sum > 0 && sum.isMultiple(of: 10)
    }
}

final class ClipboardMonitor: @unchecked Sendable {
    private let queue = DispatchQueue(label: "com.huaibor.skypaste.clipboard-monitor", qos: .utility)
    private var timer: DispatchSourceTimer?
    private var lastChangeCount: Int = 0
    private var lastLocalChangeDate = Date.distantPast
    private var lastRemoteProbeDate = Date.distantPast
    private var scheduledPollInterval: TimeInterval = 0
    private let activePollInterval: TimeInterval = 0.35
    private let idlePollInterval: TimeInterval = 1.0
    private let activeRemoteProbeInterval: TimeInterval = 1.5
    private let idleRemoteProbeInterval: TimeInterval = 4.0
    private let activePollingWindow: TimeInterval = 8.0
    private let onChange: (_ acceptsLocalContent: Bool) -> Void

    init(onChange: @escaping (_ acceptsLocalContent: Bool) -> Void) {
        self.onChange = onChange
    }

    func start() {
        stop()
        lastChangeCount = currentPasteboardChangeCount()
        lastLocalChangeDate = Date()
        lastRemoteProbeDate = Date.distantPast

        let timer = DispatchSource.makeTimerSource(queue: queue)
        self.timer = timer
        rescheduleTimer(for: Date())
        timer.setEventHandler { [weak self] in
            self?.pollPasteboard()
        }
        timer.resume()
    }

    func stop() {
        timer?.setEventHandler {}
        timer?.cancel()
        timer = nil
        scheduledPollInterval = 0
    }

    private func pollPasteboard() {
        let now = Date()
        let currentCount = currentPasteboardChangeCount()

        if currentCount != lastChangeCount {
            lastChangeCount = currentCount
            lastLocalChangeDate = now
            lastRemoteProbeDate = now
            onChange(true)
            rescheduleTimer(for: now)
            return
        }

        let remoteProbeInterval = currentRemoteProbeInterval(for: now)
        guard now.timeIntervalSince(lastRemoteProbeDate) >= remoteProbeInterval else {
            rescheduleTimer(for: now)
            return
        }

        lastRemoteProbeDate = now
        onChange(false)
        rescheduleTimer(for: now)
    }

    private func currentPasteboardChangeCount() -> Int {
        if Thread.isMainThread {
            return NSPasteboard.general.changeCount
        }

        return DispatchQueue.main.sync {
            NSPasteboard.general.changeCount
        }
    }

    private func currentPollInterval(for date: Date) -> TimeInterval {
        isInActivePollingWindow(at: date) ? activePollInterval : idlePollInterval
    }

    private func currentRemoteProbeInterval(for date: Date) -> TimeInterval {
        isInActivePollingWindow(at: date) ? activeRemoteProbeInterval : idleRemoteProbeInterval
    }

    private func isInActivePollingWindow(at date: Date) -> Bool {
        date.timeIntervalSince(lastLocalChangeDate) < activePollingWindow
    }

    private func rescheduleTimer(for date: Date) {
        let interval = currentPollInterval(for: date)
        guard scheduledPollInterval != interval else { return }

        scheduledPollInterval = interval
        let leeway = interval >= 1 ? DispatchTimeInterval.milliseconds(300) : DispatchTimeInterval.milliseconds(120)
        timer?.schedule(deadline: .now() + interval, repeating: interval, leeway: leeway)
    }
}

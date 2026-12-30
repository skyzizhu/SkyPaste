import AppKit
import Combine
import UserNotifications

struct TransferResume: Codable {
    let folderID: UUID?
    let revision: String?
    let received: Int64
    let total: Int64
    let destination: Data?
}

struct TransferRecord: Codable, Identifiable {
    let id: UUID
    let date: Date
    let source: String
    let device: String
    let offer: DesktopFileOffer
    var urls: [URL] = []
    var bytes: Int64?
    var bookmark: Data?
    var resume: TransferResume?
    var expired: Bool { urls.isEmpty && Date().timeIntervalSince(date) > 86400 }
    var title: String {
        offer.entries.count == 1 ? offer.entries[0].path : L10n.format("clipboard.file_count", offer.entries.count)
    }
    var fingerprint: String { "desktop-file:" + id.uuidString }
    var item: ClipboardItem {
        let payload = ClipboardFilePasteboardPayload(items: [], desktopOffer: offer)
        return ClipboardItem(id: id, createdAt: date,
            content: .fileURLs(urls: urls, pasteboardPayload: urls.isEmpty ? payload : nil),
            fingerprint: fingerprint, source: .desktopDevice,
            sourceApp: ClipboardSourceApp(bundleID: source, name: device))
    }
}

@MainActor
final class TransferJob: ObservableObject, Identifiable {
    enum Phase { case pending, queued, running, paused, failed, complete }
    let id: UUID
    var record: TransferRecord
    @Published var phase: Phase
    @Published var progress: DesktopFileProgress?
    @Published var stopping = false
    @Published var status = "file_sync.pending"
    var speed = 0.0
    var worker: Task<Void, Never>?
    var awaitingDiscovery = false
    var pause = false
    var location: Data?
    let checkpoint = DesktopFileCheckpoint()
    private var sample: (Date, Int64)?
    private var access: URL?

    init(_ record: TransferRecord) {
        id = record.id
        self.record = record
        phase = record.urls.isEmpty ? .pending : .complete
        if phase == .complete { status = "transfer.done" }
        restoreAccess()
        restoreResume()
    }

    private func restoreResume() {
        guard phase == .pending, !record.expired, let saved = record.resume else { return }
        if saved.received > 0 {
            guard let id = saved.folderID, let revision = saved.revision, !revision.isEmpty,
                  saved.total >= saved.received, saved.total <= 1_099_511_627_776,
                  let root = try? DesktopFileTransfer.storageRoot() else { return }
            let folder = root.appendingPathComponent(".partial-" + id.uuidString, isDirectory: true)
            guard let values = try? folder.resourceValues(forKeys: [.isDirectoryKey, .isSymbolicLinkKey]),
                  values.isDirectory == true, values.isSymbolicLink != true else { return }
            checkpoint.staging = folder
            checkpoint.revision = revision
            checkpoint.received = saved.received
            checkpoint.total = saved.total
            progress = DesktopFileProgress(received: saved.received, total: saved.total)
        }
        location = saved.destination
        phase = .paused
        status = "transfer.paused"
    }

    // Read the checkpoint only after the network worker has released it.
    func saveResume() {
        record.resume = nil
        guard phase == .paused || (phase == .failed && checkpoint.received > 0) else { return }
        let name = checkpoint.staging?.lastPathComponent ?? ""
        if name.hasPrefix(".partial-"), let id = UUID(uuidString: String(name.dropFirst(9))),
           let revision = checkpoint.revision {
            record.resume = TransferResume(folderID: id, revision: revision, received: checkpoint.received,
                                           total: checkpoint.total, destination: location)
        } else if phase == .paused {
            record.resume = TransferResume(folderID: nil, revision: nil, received: 0, total: 0, destination: location)
        }
    }

    func restoreAccess() {
        guard access == nil, let data = record.bookmark else { return }
        var stale = false
        if let url = try? URL(resolvingBookmarkData: data, options: [.withSecurityScope, .withoutUI],
                              bookmarkDataIsStale: &stale), url.startAccessingSecurityScopedResource() {
            access = url
        }
    }

    deinit { access?.stopAccessingSecurityScopedResource() }

    func resetRate() {
        speed = 0
        sample = nil
    }

    func update(_ next: DesktopFileProgress) {
        let now = Date()
        if let (time, bytes) = sample, now.timeIntervalSince(time) > 0.1 {
            let rate = Double(next.received - bytes) / now.timeIntervalSince(time)
            speed = speed == 0 ? rate : speed * 0.65 + rate * 0.35
        }
        sample = (now, next.received)
        if status != "file_sync.receiving" { status = "file_sync.receiving" }
        progress = next
    }
}

@MainActor
final class TransferCenter: ObservableObject {
    @Published private(set) var jobs: [TransferJob] = []
    private let sync: DesktopClipboardSync
    private let store: ClipboardStore
    private var waiting: [TransferJob] = []
    private var closing = false
    var hasActiveTransfers: Bool { jobs.contains { $0.worker != nil || $0.phase == .queued } }

    func pauseForExit() async {
        closing = true
        let workers = jobs.compactMap(\.worker)
        for job in jobs where job.phase == .queued || job.phase == .running {
            stop(job, pause: true)
        }
        for worker in workers { await worker.value }
        save()
        flush()
    }
    private let archive = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
        .appendingPathComponent("SkyPaste/transfers.json")
    private let writer = DispatchQueue(label: "SkyPaste.transfer.records", qos: .utility)
    private var preferences: AnyCancellable?
    private var devices: AnyCancellable?

    var retained: [URL] { jobs.flatMap { $0.record.urls } }

    init(sync: DesktopClipboardSync, store: ClipboardStore) {
        self.sync = sync
        self.store = store
        if let data = try? Data(contentsOf: archive),
           let records = try? JSONDecoder().decode([TransferRecord].self, from: data) {
            jobs = records.map(TransferJob.init)
        } else {
            for item in store.items.reversed() where item.desktopFileOffer != nil {
                _ = register(item)
            }
        }
        preferences = NotificationCenter.default.publisher(for: UserDefaults.didChangeNotification)
            .receive(on: RunLoop.main).sink { [weak self] _ in self?.pump() }
        devices = sync.$devices.dropFirst().receive(on: RunLoop.main).sink { [weak self] _ in
            guard let self else { return }
            for job in self.jobs where job.awaitingDiscovery {
                if !self.sync.enabled || !self.sync.filesEnabled || !UserDefaults.standard.bool(forKey: "transfer.auto")
                    || UserDefaults.standard.bool(forKey: "transfer.ask") {
                    job.awaitingDiscovery = false
                } else if self.online(job) {
                    self.enqueue(job)
                }
            }
            for job in self.jobs where job.phase == .failed && job.status == "file_sync.offline" && self.online(job) {
                self.enqueue(job, retry: true)
            }
        }
    }

    func online(_ job: TransferJob) -> Bool {
        sync.canReceiveFiles(from: job.record.offer.peerKey)
    }

    @discardableResult
    func register(_ item: ClipboardItem, incoming: Bool = false) -> TransferJob? {
        guard let offer = item.desktopFileOffer else { return nil }
        if let job = jobs.first(where: { $0.id == item.id }) { return job }
        let job = TransferJob(TransferRecord(id: item.id, date: item.createdAt, source: item.sourceApp?.bundleID ?? "",
                                             device: item.sourceApp?.name ?? "", offer: offer))
        jobs.insert(job, at: 0)
        save()
        if incoming && UserDefaults.standard.bool(forKey: "transfer.auto") && !UserDefaults.standard.bool(forKey: "transfer.ask") {
            if online(job) { enqueue(job) } else { job.awaitingDiscovery = true }
        }
        return job
    }

    func enqueue(_ job: TransferJob, retry: Bool = false) {
        guard !closing, job.worker == nil, job.phase != .queued, job.phase != .complete, !job.record.expired else { return }
        if !retry && job.phase != .paused {
            if UserDefaults.standard.bool(forKey: "transfer.ask") {
                guard let (location, _) = TransferDestination.pick() else { return }
                job.location = location
            } else {
                job.location = UserDefaults.standard.data(forKey: "transfer.directory")
            }
        }
        job.awaitingDiscovery = false
        job.phase = .queued
        job.pause = false
        job.status = "transfer.queued"
        waiting.append(job)
        objectWillChange.send()
        pump()
    }

    func stop(_ job: TransferJob, pause: Bool) {
        guard !job.stopping, job.phase != .complete else { return }
        waiting.removeAll { $0.id == job.id }
        job.awaitingDiscovery = false
        job.pause = pause
        if let worker = job.worker {
            job.stopping = true
            worker.cancel()
        } else {
            stopped(job)
            job.saveResume()
            save()
        }
    }

    private func stopped(_ job: TransferJob) {
        if !job.pause {
            job.progress = nil
            let old = job.checkpoint
            let staging = old.staging
            old.staging = nil
            old.reset()
            if let staging { writer.async { try? FileManager.default.removeItem(at: staging) } }
        }
        job.phase = job.pause ? .paused : .pending
        job.status = job.pause ? "transfer.paused" : "file_sync.pending"
        objectWillChange.send()
    }

    func remove(_ job: TransferJob) {
        guard job.worker == nil else { return }
        stop(job, pause: false)
        jobs.removeAll { $0.id == job.id }
        save()
    }

    private func pump() {
        let maxActive = UserDefaults.standard.integer(forKey: "transfer.limit") == 1 ? 1 : 2
        while !closing && !waiting.isEmpty && jobs.filter({ $0.worker != nil }).count < maxActive {
            let job = waiting.removeFirst()
            job.phase = .running
            job.status = "file_sync.preparing"
            job.resetRate()
            job.worker = Task { await self.run(job) }
            objectWillChange.send()
        }
    }

    private func run(_ job: TransferJob) async {
        defer {
            job.worker = nil
            if job.phase != .complete {
                job.saveResume()
                save()
            }
            job.stopping = false
            objectWillChange.send()
            pump()
        }
        do {
            try Task.checkCancellation()
            let location = job.location
            let urls = try await sync.receiveFiles(id: job.id, offer: job.record.offer, checkpoint: job.checkpoint) {
                job.update($0)
            }
            job.stopping = true
            let output = await Task.detached { TransferDestination.export(urls, to: location) }.value
            job.record.resume = nil
            job.record.urls = output
            job.record.bookmark = output == urls ? nil : location
            job.restoreAccess()
            job.record.bytes = job.progress?.total
            job.status = location != nil && output == urls ? "transfer.fallback" : "transfer.done"
            job.phase = .complete
            save()
            // History is a secondary reference; its eviction must not destroy a successful download.
            _ = store.completeDesktopFileOffer(id: job.id, urls: output)
            if UserDefaults.standard.bool(forKey: "transfer.notify") {
                let content = UNMutableNotificationContent()
                content.title = L10n.tr("transfer.done")
                content.body = job.record.title
                try? await UNUserNotificationCenter.current().add(.init(identifier: job.id.uuidString, content: content, trigger: nil))
            }
        } catch {
            if Task.isCancelled { stopped(job); return }
            job.phase = .failed
            switch error as? DesktopFileError {
            case .offline: job.status = "file_sync.offline"
            case .disabled: job.status = "transfer.disabled"
            case .missing: job.status = "file_sync.missing"
            case .name: job.status = "transfer.name"
            case .limit: job.status = "transfer.limit"
            case .changed: job.status = "transfer.changed"
            case .noSpace: job.status = "file_sync.no_space"
            case .busy: job.status = "transfer.busy"
            default:
                let e = error as NSError
                job.status = e.code == NSFileWriteOutOfSpaceError || e.domain == NSPOSIXErrorDomain && e.code == ENOSPC
                    ? "file_sync.no_space" : (online(job) ? "file_sync.failed" : "file_sync.offline")
            }
            if let issue = error as? DesktopFileError, [.changed, .missing, .name, .limit, .invalid].contains(issue) {
                job.stopping = true
                let state = job.checkpoint
                await Task.detached { state.reset() }.value
                job.progress = nil
            }
        }
    }

    func flush() { writer.sync {} }

    private func save() {
        let records = jobs.map(\.record)
        writer.async { [archive] in
            do {
                try FileManager.default.createDirectory(at: archive.deletingLastPathComponent(), withIntermediateDirectories: true)
                try JSONEncoder().encode(records).write(to: archive, options: .atomic)
            } catch { NSLog("Cannot persist transfer history: %ld", (error as NSError).code) }
        }
    }
}

enum TransferDestination {
    @MainActor static func choose() {
        guard let (data, url) = pick() else { return }
        UserDefaults.standard.set(data, forKey: "transfer.directory")
        UserDefaults.standard.set(url.path, forKey: "transfer.path")
    }

    @MainActor static func pick() -> (Data, URL)? {
        let panel = NSOpenPanel()
        panel.canChooseDirectories = true
        panel.canChooseFiles = false
        panel.canCreateDirectories = true
        if panel.runModal() == .OK, let url = panel.url {
            do {
                let data = try url.bookmarkData(options: .withSecurityScope, includingResourceValuesForKeys: nil, relativeTo: nil)
                return (data, url)
            } catch { NSApp.presentError(error) }
        }
        return nil
    }

    static func export(_ urls: [URL], to bookmark: Data?) -> [URL] {
        var stale = false
        guard let bookmark, let first = urls.first,
              let folder = try? URL(resolvingBookmarkData: bookmark, options: [.withSecurityScope, .withoutUI],
                                    bookmarkDataIsStale: &stale), folder.startAccessingSecurityScopedResource() else { return urls }
        defer { folder.stopAccessingSecurityScopedResource() }
        let source = urls.count == 1 ? first : first.deletingLastPathComponent()
        let name = urls.count == 1 ? first.lastPathComponent : "SkyPaste"
        let file = urls.count == 1 && !first.hasDirectoryPath
        let ext = file && !first.pathExtension.isEmpty ? "." + first.pathExtension : ""
        let base = String(name.dropLast(ext.count))
        for n in 1...1000 {
            let out = folder.appendingPathComponent(n == 1 ? name : base + " (\(n))" + ext, isDirectory: !file)
            if FileManager.default.fileExists(atPath: out.path) { continue }
            do {
                try FileManager.default.moveItem(at: source, to: out)
                if urls.count == 1 {
                    try? FileManager.default.removeItem(at: first.deletingLastPathComponent())
                    return [out]
                }
                return urls.map { out.appendingPathComponent($0.lastPathComponent, isDirectory: $0.hasDirectoryPath) }
            } catch { return urls }
        }
        return urls
    }
}

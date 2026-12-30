import SwiftUI

struct TransferRowStatus: View {
    @ObservedObject var job: TransferJob
    let time: String

    var body: some View {
        let percent = job.phase == .running && (job.progress?.total ?? 0) > 0
            ? " " + (job.progress?.fraction ?? 0).formatted(.percent.locale(L10n.locale).precision(.fractionLength(0))) : ""
        Text(L10n.tr(job.record.expired ? "transfer.expired" : job.status) + percent + " • " + time)
            .lineLimit(1)
    }
}

struct TransferCenterView: View {
    @ObservedObject var center: TransferCenter
    let store: ClipboardStore
    @ObservedObject var sync: DesktopClipboardSync
    let focus: UUID?
    let preview: (ClipboardItem) -> Void
    @State private var filter = 0

    private var visible: [TransferJob] {
        center.jobs.filter {
            switch filter {
            case 1: return [.pending, .failed, .paused].contains($0.phase)
            case 2: return [.queued, .running].contains($0.phase)
            case 3: return $0.phase == .complete
            default: return true
            }
        }
    }

    var body: some View {
        VStack(spacing: 14) {
            Picker("", selection: $filter) {
                Text(L10n.tr("transfer.all")).tag(0)
                Text(L10n.tr("file_sync.pending")).tag(1)
                Text(L10n.tr("transfer.active")).tag(2)
                Text(L10n.tr("transfer.done")).tag(3)
            }.labelsHidden().pickerStyle(.segmented)
            if visible.isEmpty {
                ContentUnavailableView(L10n.tr("transfer.empty"), systemImage: "tray.and.arrow.down",
                                       description: Text(L10n.tr("file_sync.hint")))
            } else {
                ScrollViewReader { reader in
                    ScrollView {
                        LazyVStack(spacing: 12) {
                            ForEach(visible) { job in
                                DesktopFileOfferView(job: job, center: center, store: store, focused: job.id == focus,
                                                     enabled: sync.enabled && sync.filesEnabled, online: center.online(job), preview: preview)
                                    .id(job.id)
                            }
                        }
                    }
                    .onAppear { if let focus { reader.scrollTo(focus, anchor: .top) } }
                }
            }
            TransferLocationView()
        }
        .padding(20)
        .frame(minWidth: 580, minHeight: 360)
        .background(Color(nsColor: .windowBackgroundColor))
    }
}

struct DesktopFileOfferView: View {
    @ObservedObject var job: TransferJob
    let center: TransferCenter
    let store: ClipboardStore
    let focused: Bool
    let enabled: Bool
    let online: Bool
    let preview: (ClipboardItem) -> Void
    @State private var expanded = false

    private func size(_ value: Int64) -> String {
        L10n.fileSize(value)
    }

    private var summary: String {
        let record = job.record
        let entries = record.offer.entries
        let count = job.progress?.count ?? entries.count
        var text = L10n.format("preview.file_system_item_count", count)
        if let bytes = job.progress?.total ?? record.bytes {
            text += " · " + size(bytes)
        } else if !entries.contains(where: \.directory) {
            text += " · " + size(entries.reduce(0) { $0 + $1.size })
        }
        return text
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack(spacing: 12) {
                Image(systemName: job.record.offer.entries.contains(where: \.directory) ? "folder.fill" : "doc.fill")
                    .font(.title2).foregroundStyle(Color.accentColor)
                    .frame(width: 42, height: 42)
                    .background(Color.accentColor.opacity(0.10), in: RoundedRectangle(cornerRadius: 12))
                VStack(alignment: .leading, spacing: 4) {
                    Text(job.record.title).font(.headline).lineLimit(1).truncationMode(.middle).help(job.record.title)
                    HStack(spacing: 6) {
                        if job.phase != .complete {
                            Circle().fill(online ? Color.green : Color.secondary).frame(width: 7, height: 7)
                                .help(L10n.tr(online ? "transfer.online" : "file_sync.offline"))
                        }
                        PreviewSourceInfoView(item: job.record.item)
                        Text("· " + summary)
                    }.font(.caption).foregroundStyle(.secondary)
                }
                Spacer()
                PreviewNoteButton(store: store, fingerprint: job.record.fingerprint, compact: true)
                Text(job.record.date, format: .dateTime.month().day().hour().minute().locale(L10n.locale)).font(.caption).foregroundStyle(.secondary)
                if job.phase != .running {
                    Button { center.remove(job) } label: { Image(systemName: "xmark") }
                        .buttonStyle(.plain).foregroundStyle(.secondary).help(L10n.tr("transfer.dismiss"))
                }
            }
            if job.record.offer.entries.count > 1 {
                DisclosureGroup(L10n.tr("transfer.contents"), isExpanded: $expanded) {
                    ForEach(job.record.offer.entries, id: \.path) { entry in
                        HStack {
                            Label(entry.path, systemImage: entry.directory ? "folder" : "doc")
                                .lineLimit(1).truncationMode(.middle)
                            Spacer()
                            if !entry.directory { Text(size(entry.size)) }
                        }.font(.callout).padding(.vertical, 2)
                    }
                }
            }
            if let p = job.progress, job.phase != .complete {
                VStack(spacing: 6) {
                    ProgressView(value: p.fraction)
                    HStack {
                        if p.count > 0 { Text("\(p.index)/\(p.count) · " + p.path).lineLimit(1).truncationMode(.middle) }
                        Spacer()
                        let percent = p.fraction.formatted(.percent.locale(L10n.locale).precision(.fractionLength(0)))
                        Text("\(size(p.received)) / \(size(p.total)) · \(percent)")
                        if job.speed >= 1, job.phase == .running {
                            Text(L10n.format("transfer.rate", size(Int64(job.speed))))
                            let remaining = Duration.seconds(Double(p.total - p.received) / job.speed)
                            Text(L10n.format("transfer.remaining", remaining.formatted(.time(pattern: .hourMinuteSecond))))
                        }
                    }.font(.caption.monospacedDigit()).foregroundStyle(.secondary)
                }
            } else if job.phase == .running {
                ProgressView().progressViewStyle(.linear)
            }
            if let url = job.record.urls.first {
                Text(url.deletingLastPathComponent().path).font(.caption).foregroundStyle(.secondary)
                    .lineLimit(1).truncationMode(.middle).textSelection(.enabled)
            }
            ViewThatFits(in: .horizontal) {
                HStack { status; Spacer(); actions }
                VStack(alignment: .leading, spacing: 8) { status; actions }
            }
        }
        .padding(16)
        .background(.background, in: RoundedRectangle(cornerRadius: 16))
        .overlay(RoundedRectangle(cornerRadius: 16).strokeBorder(focused ? Color.accentColor.opacity(0.48) : Color.primary.opacity(0.07)))
    }

    private var statusKey: String {
        if job.phase != .running && job.record.expired { return "transfer.expired" }
        if job.phase == .pending && !enabled { return "transfer.disabled" }
        if job.phase == .pending && !online { return "file_sync.offline" }
        return job.status
    }

    private var status: some View {
        Text(L10n.tr(statusKey))
            .font(.callout).foregroundStyle(job.phase == .failed ? Color.orange : Color.secondary)
            .fixedSize(horizontal: false, vertical: true)
    }

    private var actions: some View {
        HStack {
            switch job.phase {
            case .complete:
                Button(L10n.tr("menu.reveal_in_finder")) { NSWorkspace.shared.activateFileViewerSelecting(job.record.urls) }
                Button(L10n.tr("transfer.preview")) { preview(job.record.item) }.buttonStyle(.borderedProminent)
            case .running, .queued:
                Button(L10n.tr("transfer.pause")) { center.stop(job, pause: true) }
                Button(L10n.tr("file_sync.cancel")) { center.stop(job, pause: false) }
            default:
                if job.phase == .paused || job.progress != nil {
                    Button(L10n.tr("file_sync.cancel")) { center.stop(job, pause: false) }
                }
                if online && !job.record.expired && job.status != "file_sync.missing" {
                    Button(L10n.tr(job.phase == .paused ? "transfer.resume" : job.phase == .failed ? "file_sync.retry" : "file_sync.receive")) {
                        center.enqueue(job)
                    }.buttonStyle(.borderedProminent)
                }
            }
        }.fixedSize().disabled(job.stopping)
    }
}

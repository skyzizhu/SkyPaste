import SwiftUI

@MainActor
struct DesktopFileOfferView: View {
    let item: ClipboardItem
    let offer: DesktopFileOffer
    let sync: DesktopClipboardSync
    let store: ClipboardStore
    let onComplete: (ClipboardItem) -> Void

    @State private var transfer: Task<Void, Never>?
    @State private var progress = 0.0
    @State private var status = "file_sync.pending"

    var body: some View {
        VStack(alignment: .leading, spacing: 16) {
            Text(item.title).font(.title2.bold())
            if let source = item.sourceApp?.name {
                Label(source, systemImage: "desktopcomputer").foregroundStyle(.secondary)
            }
            Text(L10n.tr(status)).foregroundStyle(.secondary)
            List(offer.entries, id: \.path) { entry in
                HStack {
                    Label(entry.path, systemImage: entry.directory ? "folder" : "doc")
                    Spacer()
                    if !entry.directory {
                        Text(ByteCountFormatter.string(fromByteCount: entry.size, countStyle: .file))
                            .foregroundStyle(.secondary)
                    }
                }
            }
            if transfer != nil { ProgressView(value: progress) }
            HStack {
                Spacer()
                if let transfer {
                    Button(L10n.tr("file_sync.cancel")) { transfer.cancel() }
                } else {
                    Button(L10n.tr("file_sync.receive"), action: receive)
                        .buttonStyle(.borderedProminent)
                }
            }
        }
        .padding(24)
        .padding(.top, 16)
        .onDisappear { transfer?.cancel() }
    }

    private func receive() {
        progress = 0
        status = "file_sync.receiving"
        transfer = Task { @MainActor in
            defer { transfer = nil }
            do {
                let urls = try await sync.receiveFiles(id: item.id, offer: offer) { progress = $0 }
                guard let completed = store.completeDesktopFileOffer(id: item.id, urls: urls) else {
                    DesktopFileTransfer.discard(urls)
                    throw DesktopFileError.missing
                }
                onComplete(completed)
            } catch {
                if Task.isCancelled {
                    status = "file_sync.pending"
                } else {
                    switch error as? DesktopFileError {
                    case .offline, .disabled: status = "file_sync.offline"
                    case .missing: status = "file_sync.missing"
                    case .name, .limit: status = "file_sync.unsupported"
                    default: status = "file_sync.failed"
                    }
                }
            }
        }
    }
}

import SwiftUI
import UserNotifications

struct TransferPreferences: View {
    private enum Mode { case manual, ask, automatic }

    @AppStorage("transfer.ask") private var ask = false
    @AppStorage("transfer.auto") private var auto = false
    @AppStorage("transfer.notify") private var notify = false
    @AppStorage("transfer.limit") private var limit = 2

    // Both flags predate the picker. Keep the stored format and give Ask precedence.
    private var mode: Binding<Mode> {
        Binding {
            ask ? .ask : (auto ? .automatic : .manual)
        } set: { selection in
            ask = selection == .ask
            auto = selection == .automatic
        }
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 9) {
            Divider()
            SettingsRow(title: L10n.tr("transfer.mode")) {
                ViewThatFits(in: .horizontal) {
                    modePicker.pickerStyle(.segmented).fixedSize()
                    modePicker.pickerStyle(.menu).fixedSize()
                }
            }
            if mode.wrappedValue == .automatic {
                Text(L10n.tr("transfer.autoHint"))
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
            if !ask {
                TransferLocationView(compact: true)
            }
            Divider()
            SettingsRow(title: L10n.tr("transfer.parallel")) {
                Picker(L10n.tr("transfer.parallel"), selection: $limit) {
                    Text("1").tag(1)
                    Text("2").tag(2)
                }
                .labelsHidden()
                .pickerStyle(.segmented)
                .frame(width: 88)
            }
            SettingsRow(title: L10n.tr("transfer.notify")) {
                Toggle(L10n.tr("transfer.notify"), isOn: $notify)
                    .toggleStyle(.switch)
                    .labelsHidden()
                    .onChange(of: notify) { _, enabled in
                        guard enabled else { return }
                        Task {
                            let granted = try? await UNUserNotificationCenter.current().requestAuthorization(options: [.alert, .sound])
                            if granted != true { notify = false }
                        }
                    }
            }
        }
    }

    private var modePicker: some View {
        Picker(L10n.tr("transfer.mode"), selection: mode) {
            Text(L10n.tr("transfer.manual")).tag(Mode.manual)
            Text(L10n.tr("transfer.askMode")).tag(Mode.ask).help(L10n.tr("transfer.ask"))
            Text(L10n.tr("transfer.autoMode")).tag(Mode.automatic).help(L10n.tr("transfer.autoHint"))
        }.labelsHidden()
    }
}

struct TransferLocationView: View {
    @AppStorage("transfer.path") private var path = ""
    var compact = false

    private var location: String {
        guard !path.isEmpty else { return L10n.tr("transfer.default") }
        return compact ? URL(fileURLWithPath: path, isDirectory: true).lastPathComponent : path
    }

    var body: some View {
        HStack(spacing: 8) {
            if compact {
                Text(L10n.tr("transfer.location"))
                    .font(.system(size: 12, weight: .medium, design: .rounded))
                    .fixedSize()
                Spacer(minLength: 0)
            }
            Label(location, systemImage: "folder")
                .lineLimit(1)
                .truncationMode(.middle)
                .help(path.isEmpty ? L10n.tr("transfer.default") : path)
                .foregroundStyle(.secondary)
            if !compact { Spacer() }
            Button(L10n.tr(compact ? "transfer.change" : "transfer.choose")) {
                TransferDestination.choose()
            }.fixedSize()
            if !path.isEmpty {
                Button {
                    UserDefaults.standard.removeObject(forKey: "transfer.directory")
                    path = ""
                } label: {
                    if compact {
                        Image(systemName: "arrow.counterclockwise")
                    } else {
                        Text(L10n.tr("transfer.reset"))
                    }
                }
                .help(L10n.tr("transfer.reset"))
                .accessibilityLabel(L10n.tr("transfer.reset"))
                .fixedSize()
            }
        }
        .font(.callout)
    }
}

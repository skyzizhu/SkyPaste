import SwiftUI

@MainActor
struct SettingsView: View {
    @Environment(\.colorScheme) private var colorScheme
    @ObservedObject var settings: AppSettings
    @ObservedObject var cloudSync: CloudClipboardSyncManager
    @ObservedObject var store: ClipboardStore
    @ObservedObject private var desktopSync = DesktopClipboardSync.shared
    @State private var selectedCategory: Category = .general

    private enum Category: String, CaseIterable, Identifiable {
        case general = "settings.general"
        case hotkey = "settings.hotkey"
        case sync = "settings.sync"
        case library = "settings.library"
        case support = "settings.support"

        var id: Self { self }

        var icon: String {
            switch self {
            case .general: "gearshape"
            case .hotkey: "keyboard"
            case .sync: "arrow.triangle.2.circlepath"
            case .library: "books.vertical"
            case .support: "heart"
            }
        }
    }

    init(settings: AppSettings, store: ClipboardStore? = nil, cloudSync: CloudClipboardSyncManager? = nil) {
        _settings = ObservedObject(wrappedValue: settings)

        let resolvedStore: ClipboardStore
        if let store {
            resolvedStore = store
        } else {
            resolvedStore = ClipboardStore(settings: settings)
        }

        let resolvedCloudSync: CloudClipboardSyncManager
        if let cloudSync {
            resolvedCloudSync = cloudSync
        } else {
            resolvedCloudSync = CloudClipboardSyncManager(store: resolvedStore, settings: settings)
        }

        _store = ObservedObject(wrappedValue: resolvedStore)
        _cloudSync = ObservedObject(wrappedValue: resolvedCloudSync)
    }

    var body: some View {
        HStack(spacing: 0) {
            sidebar
            Divider()
            ScrollView {
                selectedSettingsSection
                    .frame(maxWidth: 740, alignment: .leading)
                    .padding(22)
                    .frame(maxWidth: .infinity, alignment: .top)
            }
            .id(selectedCategory)
            .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
        }
        .background(Color(nsColor: .windowBackgroundColor))
        .frame(minWidth: 700, idealWidth: 820, minHeight: 620, idealHeight: 720)
    }

    private var sidebar: some View {
        VStack(alignment: .leading, spacing: 0) {
            HStack(spacing: 9) {
                Image(nsImage: Self.settingsAppIcon)
                    .resizable()
                    .interpolation(.high)
                    .frame(width: 34, height: 34)
                    .clipShape(RoundedRectangle(cornerRadius: 8, style: .continuous))
                    .accessibilityHidden(true)
                Text(L10n.tr("app.title"))
                    .font(.system(size: 17, weight: .semibold))
            }
            .padding(.leading, 4)
            .padding(.bottom, 20)

            ForEach(Category.allCases) { category in
                let isSelected = selectedCategory == category
                Button {
                    selectedCategory = category
                } label: {
                    HStack(spacing: 9) {
                        Image(systemName: category.icon)
                            .frame(width: 18)
                            .accessibilityHidden(true)
                        Text(L10n.tr(category.rawValue))
                            .lineLimit(2)
                            .multilineTextAlignment(.leading)
                        Spacer(minLength: 0)
                    }
                    .font(.system(size: 13, weight: isSelected ? .semibold : .medium))
                    .foregroundStyle(isSelected ? Color.accentColor : Color.primary)
                    .padding(.horizontal, 9)
                    .padding(.vertical, 8)
                    .frame(minHeight: 36)
                    .background {
                        RoundedRectangle(cornerRadius: 8, style: .continuous)
                            .fill(isSelected ? Color.accentColor.opacity(0.14) : Color.clear)
                    }
                    .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .accessibilityAddTraits(isSelected ? .isSelected : [])
                .padding(.bottom, 3)
            }

            Spacer(minLength: 12)

            Text(versionText)
                .font(.system(size: 10))
                .foregroundStyle(.secondary)
                .padding(.horizontal, 4)
        }
        .padding(.horizontal, 14)
        .padding(.top, 22)
        .padding(.bottom, 16)
        .frame(width: 190)
        .frame(maxHeight: .infinity, alignment: .topLeading)
        .background(Color(nsColor: .controlBackgroundColor))
    }

    @ViewBuilder
    private var selectedSettingsSection: some View {
        switch selectedCategory {
        case .general: generalSettingsSection
        case .hotkey: hotKeySection
        case .sync: syncSection
        case .library: librarySection
        case .support: supportSection
        }
    }

    private var generalSettingsSection: some View {
        SettingsSection(
            title: L10n.tr("settings.general"),
            contentSpacing: 10,
            contentPadding: 12
        ) {
            SettingsRow(title: L10n.tr("settings.appearance")) {
                Picker("", selection: $settings.appearanceMode) {
                    ForEach(AppAppearanceMode.allCases) { option in
                        Text(L10n.tr(option.titleKey)).tag(option)
                    }
                }
                .labelsHidden()
                .pickerStyle(.menu)
                .frame(width: 220, alignment: .trailing)
            }

            Divider()
                .padding(.vertical, 0.5)

            SettingsRow(title: L10n.tr("settings.language")) {
                Picker("", selection: $settings.languageCode) {
                    ForEach(LanguageCatalog.options) { option in
                        Text(L10n.tr(option.titleKey)).tag(option.id)
                    }
                }
                .labelsHidden()
                .pickerStyle(.menu)
                .frame(width: 220, alignment: .trailing)
            }

            Divider()
                .padding(.vertical, 0.5)

            SettingsRow(title: L10n.tr("settings.launch_at_login")) {
                Toggle("", isOn: animatedToggleBinding($settings.launchAtLogin))
                    .labelsHidden()
                    .toggleStyle(.switch)
            }

            Divider()
                .padding(.vertical, 0.5)

            SettingsRow(title: L10n.tr("settings.auto_paste")) {
                Toggle("", isOn: animatedToggleBinding($settings.autoPasteEnabled))
                    .labelsHidden()
                    .toggleStyle(.switch)
            }

            hint(L10n.tr("settings.auto_paste_hint"))
        }
    }

    private var hotKeySection: some View {
        VStack(alignment: .leading, spacing: 12) {
            SettingsSection(
                title: L10n.tr("hotkey.menu_bar"), icon: "menubar.rectangle",
                headingToggle: animatedToggleBinding($settings.hotKeys.menuBarEnabled)
            ) {
                if settings.hotKeys.menuBarEnabled {
                    hotKeyControls(.menuBar, binding: $settings.hotKeys.menuBar)
                }
            }
            SettingsSection(title: L10n.tr("menu.open_panel"), icon: "macwindow") {
                hotKeyControls(.panel, binding: $settings.hotKeys.panel)
            }
        }
    }

    @ViewBuilder
    private func hotKeyControls(_ action: HotKeyAction, binding: Binding<HotKeyBinding>) -> some View {
        SettingsRow(title: L10n.tr("settings.key")) {
            Picker(L10n.tr("settings.key"), selection: binding.keyCode) {
                ForEach(HotKeyCatalog.options) { option in
                    Text(option.title).tag(option.id)
                }
            }
            .labelsHidden()
            .pickerStyle(.menu)
            .frame(width: 96, alignment: .trailing)
        }
        LazyVGrid(columns: Array(repeating: GridItem(.flexible(minimum: 136), spacing: 8), count: 2),
                  alignment: .leading, spacing: 8) {
            modifierToggle(L10n.tr("settings.command"), isOn: binding.command)
            modifierToggle(L10n.tr("settings.shift"), isOn: binding.shift)
            modifierToggle(L10n.tr("settings.option"), isOn: binding.option)
            modifierToggle(L10n.tr("settings.control"), isOn: binding.control)
        }

        let unavailable = settings.unavailableHotKeys.contains(action)
        if let warning = settings.hotKeys.warning(for: action) ?? (unavailable ? "hotkey.unavailable" : nil) {
            Label(L10n.tr(warning), systemImage: "exclamationmark.triangle")
                .font(.callout)
                .foregroundStyle(.orange)
                .fixedSize(horizontal: false, vertical: true)
        } else {
            infoBadge(L10n.format("settings.current", binding.wrappedValue.displayText))
        }
    }

    private var syncSection: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text(L10n.tr("settings.sync"))
                .font(.system(size: 22, weight: .semibold, design: .rounded))
                .accessibilityAddTraits(.isHeader)
                .padding(.bottom, 2)

            SettingsSection(title: L10n.tr("settings.universal_clipboard"), icon: "iphone",
                            headingToggle: animatedToggleBinding($settings.receiveUniversalClipboardEnabled)) {
                hint(L10n.tr("settings.universal_clipboard_hint"))
            }

            SettingsSection(title: L10n.tr("settings.icloud_sync"), icon: "icloud",
                            headingToggle: animatedToggleBinding($settings.iCloudSyncEnabled)) {
                if settings.iCloudSyncEnabled {
                    syncOptions {
                        settingsToggle("settings.icloud_sync_upload", isOn: animatedToggleBinding($settings.iCloudSyncUploadEnabled))
                        Divider()
                        settingsToggle("settings.icloud_sync_receive", isOn: animatedToggleBinding($settings.iCloudSyncReceiveEnabled))
                        hint(L10n.tr("settings.icloud_sync_rules_hint"))
                    }
                }
            }

            desktopSyncSection

            SettingsSection(
                title: L10n.tr("transfer.title"), icon: "tray.and.arrow.down",
                headingToggle: Binding(get: { desktopSync.enabled && desktopSync.filesEnabled }, set: { desktopSync.setFilesEnabled($0) }),
                contentSpacing: 8
            ) {
                hint(L10n.tr(desktopSync.enabled ? "transfer.syncHint" : "transfer.requiresSync"))
                if desktopSync.enabled && desktopSync.filesEnabled {
                    TransferPreferences()
                }
            }
            .disabled(!desktopSync.enabled)

            SettingsSection(title: L10n.tr("settings.privacy_filter"), icon: "lock.shield",
                            headingToggle: animatedToggleBinding($settings.privacyContentFilteringEnabled)) {
                hint(L10n.tr("settings.privacy_filter_hint"))
            }
        }
    }

    private var desktopSyncSection: some View {
        SettingsSection(
            title: L10n.tr("settings.desktop_sync"), icon: "desktopcomputer",
            headingToggle: Binding(get: { desktopSync.enabled }, set: { desktopSync.setEnabled($0) }),
            contentSpacing: 8
        ) {
            hint(L10n.tr("transfer.deviceHint"))
            if desktopSync.enabled {
                if !desktopSync.running {
                    Label(L10n.tr("settings.desktop_sync_unavailable"), systemImage: "exclamationmark.circle")
                        .font(.callout).foregroundStyle(.secondary)
                } else {
                    Divider()
                    ViewThatFits(in: .horizontal) {
                        HStack(spacing: 12) {
                            localDevice
                            Spacer(minLength: 0)
                            discoveryStatus.fixedSize()
                        }
                        VStack(alignment: .leading, spacing: 6) {
                            localDevice
                            discoveryStatus
                        }
                    }
                    if desktopSync.enablesFilesOnTrust && desktopSync.devices.contains(where: { !$0.isTrusted && $0.isOnline }) {
                        hint(L10n.tr("file_sync.trust_hint"))
                    }
                    ForEach(desktopSync.devices) { device in
                        SettingsDesktopDeviceRow(device: device) {
                            desktopSync.setTrusted(device.id, !device.isTrusted)
                        }
                    }
                }
            }
        }
    }

    @ViewBuilder private var localDevice: some View {
        if let identifier = desktopSync.localIdentifier {
            Text(L10n.format("settings.desktop_sync_this_device", identifier))
                .font(.system(.caption, design: .monospaced))
                .textSelection(.enabled)
                .fixedSize()
        }
    }

    @ViewBuilder private var discoveryStatus: some View {
        if !desktopSync.devices.contains(where: \.isOnline) {
            Label(L10n.tr("settings.desktop_sync_searching"), systemImage: "antenna.radiowaves.left.and.right")
                .font(.caption)
                .foregroundStyle(.secondary)
        }
    }

    private func settingsToggle(_ key: String, isOn: Binding<Bool>) -> some View {
        let title = L10n.tr(key)
        return SettingsRow(title: title) {
            Toggle(title, isOn: isOn)
                .labelsHidden()
                .toggleStyle(.switch)
        }
    }

    private func syncOptions<Content: View>(@ViewBuilder content: () -> Content) -> some View {
        VStack(alignment: .leading, spacing: 8, content: content)
            .padding(10)
            .frame(maxWidth: .infinity, alignment: .leading)
            .background(infoBadgeFill, in: RoundedRectangle(cornerRadius: 12))
    }

    private var librarySection: some View {
        SettingsSection(title: L10n.tr("settings.library"), contentSpacing: 10) {
            settingsToggle("history.pause", isOn: $settings.capturePaused)
            Text(L10n.tr("history.pause_hint")).font(.caption).foregroundStyle(.secondary)
            Divider()
            SettingsRow(title: L10n.format("settings.max_records", settings.historyLimit)) {
                Stepper("", value: historyLimitBinding, in: 20...1000, step: 20)
                    .labelsHidden()
                    .frame(width: 120, alignment: .trailing)
            }

            Divider()
                .padding(.vertical, 0.5)

            LibraryStorageView(historyURL: store.historyURL)
            Divider()
            Text(L10n.tr("settings.ignore_apps"))
                .font(.system(size: 12, weight: .medium, design: .rounded))
                .foregroundStyle(.primary)

            TextEditor(text: $settings.ignoredAppsInput)
                .font(.system(size: 12, weight: .regular, design: .rounded))
                .scrollContentBackground(.hidden)
                .padding(.horizontal, 8)
                .padding(.vertical, 6)
                .frame(minHeight: 82, maxHeight: 82, alignment: .topLeading)
                .background(
                    RoundedRectangle(cornerRadius: 12, style: .continuous)
                        .fill(settingsControlFill)
                )
                .overlay {
                    RoundedRectangle(cornerRadius: 12, style: .continuous)
                        .stroke(Color.primary.opacity(0.06), lineWidth: 1)
                }

            hint("\(L10n.tr("settings.ignore_apps_hint")) \(L10n.tr("settings.ignore_apps_example"))")

            if !ignoredAppSuggestions.isEmpty {
                HStack(alignment: .center, spacing: 10) {
                    Text(L10n.tr("settings.ignore_apps_suggestions"))
                        .font(.system(size: 11, weight: .medium, design: .rounded))
                        .foregroundStyle(.secondary)
                        .lineLimit(1)

                    ScrollView(.horizontal, showsIndicators: false) {
                        HStack(spacing: 8) {
                            ForEach(ignoredAppSuggestions, id: \.self) { appName in
                                Button {
                                    appendIgnoredApp(appName)
                                } label: {
                                    Text(appName)
                                        .font(.system(size: 11, weight: .medium, design: .rounded))
                                        .foregroundStyle(.primary)
                                        .padding(.horizontal, 10)
                                        .padding(.vertical, 6)
                                        .background(
                                            Capsule(style: .continuous)
                                                .fill(settingsControlFill)
                                        )
                                }
                                .buttonStyle(.plain)
                            }
                        }
                        .padding(.vertical, 1)
                    }
                }
                .padding(.top, -2)
                .padding(.bottom, -3)
                .frame(maxWidth: .infinity, alignment: .leading)
            }
        }
    }

    private var supportSection: some View {
        SettingsSection(title: L10n.tr("settings.support"), contentSpacing: 10) {
            promotionalCard(
                icon: AnyView(appIcon),
                title: L10n.tr("app.title"),
                subtitle: L10n.tr("settings.rate_app_subtitle"),
                actionTitle: L10n.tr("settings.rate_app_action"),
                action: openAppReview
            )

            Divider()
                .padding(.vertical, 0.5)

            promotionalCard(
                icon: AnyView(yourToolsLogo),
                title: L10n.tr("yourtools.title"),
                subtitle: L10n.tr("yourtools.subtitle"),
                actionTitle: L10n.tr("yourtools.open"),
                action: openYourTools
            )

            Divider()
                .padding(.vertical, 0.5)

            promotionalCard(
                icon: AnyView(wenPaiLogo),
                title: L10n.tr("wenpai.title"),
                subtitle: L10n.tr("wenpai.subtitle"),
                actionTitle: L10n.tr("wenpai.open"),
                action: openWenPai
            )

            Divider()
                .padding(.vertical, 0.5)

            promotionalCard(
                icon: AnyView(promoIconContainer { promoIconImage(Self.launchSpaceLogo) }),
                title: L10n.tr("launchspace.title"),
                subtitle: L10n.tr("launchspace.subtitle"),
                actionTitle: L10n.tr("launchspace.open"),
                action: openLaunchSpace
            )
        }
    }

    private var versionText: String {
        let version = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "1.0"
        let build = Bundle.main.object(forInfoDictionaryKey: "CFBundleVersion") as? String ?? "1"
        return L10n.format("settings.version_format", version, build)
    }

    private var ignoredAppSuggestions: [String] {
        var seen = settings.ignoredApps
        var suggestions: [String] = []
        for item in store.items where item.source == .local {
            guard let name = item.sourceApp?.name.trimmingCharacters(in: .whitespacesAndNewlines),
                  !name.isEmpty else { continue }
            let key = name.folding(options: [.caseInsensitive, .diacriticInsensitive], locale: .current)
            guard seen.insert(key).inserted else { continue }
            suggestions.append(name)
            if suggestions.count == 8 { break }
        }
        return suggestions
    }

    private var yourToolsLogo: some View {
        promoIconContainer {
            if let image = Self.cachedYourToolsLogo {
                promoIconImage(image)
            } else {
                RoundedRectangle(cornerRadius: 16, style: .continuous)
                    .fill(Color.accentColor.opacity(0.12))
                    .overlay {
                        Image(systemName: "sparkles.rectangle.stack.fill")
                            .font(.system(size: 22, weight: .semibold))
                            .foregroundStyle(Color.accentColor)
                    }
            }
        }
    }

    private var appIcon: some View {
        promoIconContainer {
            promoIconImage(Self.settingsAppIcon, side: 60)
        }
    }

    private var wenPaiLogo: some View {
        promoIconContainer {
            if let image = Self.cachedWenPaiLogo {
                promoIconImage(image)
            } else {
                Image(systemName: "text.alignleft")
                    .font(.system(size: 26, weight: .medium))
                    .foregroundStyle(Color.accentColor)
            }
        }
    }

    private static let cachedYourToolsLogo: NSImage? = {
        guard let imageURL = Bundle.main.url(forResource: "yourtools-logo", withExtension: "jpg") else {
            return nil
        }
        return NSImage(contentsOf: imageURL)
    }()

    private static let launchSpaceLogo: NSImage = {
        NSImage(named: "launchspace-icon") ?? NSImage(systemSymbolName: "square.grid.3x3.fill", accessibilityDescription: nil) ?? NSImage()
    }()

    private static let cachedWenPaiLogo: NSImage? = {
        guard let imageURL = Bundle.main.url(forResource: "wenpai-icon", withExtension: "png") else {
            return nil
        }
        return NSImage(contentsOf: imageURL)
    }()

    private static let settingsAppIcon: NSImage = {
        NSImage(named: NSImage.Name("AppIcon")) ?? NSApp.applicationIconImage
    }()

    private func appendIgnoredApp(_ appName: String) {
        let trimmed = appName.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return }

        let normalized = trimmed.folding(options: [.caseInsensitive, .diacriticInsensitive], locale: .current)
        guard !settings.ignoredApps.contains(normalized) else { return }

        let current = settings.ignoredAppsInput.trimmingCharacters(in: .whitespacesAndNewlines)
        if current.isEmpty {
            settings.ignoredAppsInput = trimmed
        } else {
            settings.ignoredAppsInput = current + "\n" + trimmed
        }
    }

    private func openYourTools() {
        guard let url = URL(string: "https://apps.apple.com/us/app/your-tools-ai-toolbox/id6670400942") else { return }
        NSWorkspace.shared.open(url)
    }

    private func openLaunchSpace() {
        let code = L10n.currentLanguageCode.lowercased()
        let path = ["zh-hans", "zh-hant", "ja", "ko", "fr"].contains(code) ? code + "/" : ""
        if let url = URL(string: "https://microqtum.com/" + path) { NSWorkspace.shared.open(url) }
    }

    private func openWenPai() {
        guard let url = URL(string: "https://wol.yourtools.xyz/") else { return }
        NSWorkspace.shared.open(url)
    }

    private func openAppReview() {
        guard let url = URL(string: "https://apps.apple.com/app/id6760884520?action=write-review") else { return }
        NSWorkspace.shared.open(url)
    }

    private var syncStatusText: String {
        switch cloudSync.status {
        case .disabled:
            return L10n.tr("settings.icloud_sync_status_disabled")
        case .unavailable:
            return L10n.tr("settings.icloud_sync_status_unavailable")
        case .syncing:
            return L10n.tr("settings.icloud_sync_status_syncing")
        case .synced:
            return L10n.tr("settings.icloud_sync_status_synced")
        case .error(let message):
            return L10n.format("settings.icloud_sync_status_error", message)
        }
    }

    private var historyLimitBinding: Binding<Int> {
        Binding(
            get: { settings.historyLimit },
            set: { settings.setHistoryLimit($0) }
        )
    }

    private var settingsControlFill: Color {
        colorScheme == .dark ? Color(nsColor: .controlBackgroundColor) : Color.white.opacity(0.54)
    }

    private var infoBadgeFill: Color {
        colorScheme == .dark ? Color(nsColor: .underPageBackgroundColor) : Color.white.opacity(0.44)
    }

    private func modifierToggle(_ title: String, isOn: Binding<Bool>) -> some View {
        Toggle(isOn: animatedToggleBinding(isOn)) {
            Text(title)
                .font(.system(size: 12, weight: .medium, design: .rounded))
        }
        .toggleStyle(.switch)
        .padding(.horizontal, 10)
        .padding(.vertical, 8)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(
            RoundedRectangle(cornerRadius: 12, style: .continuous)
                .fill(settingsControlFill)
        )
        .overlay {
            RoundedRectangle(cornerRadius: 12, style: .continuous)
                .stroke(Color.primary.opacity(0.06), lineWidth: 1)
        }
    }

    private func infoBadge(_ text: String) -> some View {
        Text(text)
            .font(.system(size: 11, weight: .medium, design: .rounded))
            .foregroundStyle(.secondary)
            .frame(maxWidth: .infinity, alignment: .leading)
            .padding(.horizontal, 10)
            .padding(.vertical, 8)
            .background(
                RoundedRectangle(cornerRadius: 12, style: .continuous)
                    .fill(infoBadgeFill)
            )
            .overlay {
                RoundedRectangle(cornerRadius: 12, style: .continuous)
                    .stroke(Color.primary.opacity(0.05), lineWidth: 1)
            }
    }

    private func hint(_ text: String) -> some View {
        Text(text)
            .font(.system(size: 11, weight: .regular))
            .foregroundStyle(.secondary)
            .fixedSize(horizontal: false, vertical: true)
            .frame(maxWidth: .infinity, alignment: .leading)
    }

    private func promoIconContainer<Content: View>(@ViewBuilder content: () -> Content) -> some View {
        ZStack {
            content()
        }
        .frame(width: 64, height: 64)
        .shadow(color: .black.opacity(colorScheme == .dark ? 0.14 : 0.08), radius: 8, y: 4)
    }

    // A 60 pt macOS app icon includes padding around its 49 pt face.
    private func promoIconImage(_ image: NSImage, side: CGFloat = 49) -> some View {
        Image(nsImage: image)
            .resizable()
            .interpolation(.high)
            .aspectRatio(1, contentMode: .fill)
            .frame(width: side, height: side)
            .clipShape(RoundedRectangle(cornerRadius: 12, style: .continuous))
    }

    private func animatedToggleBinding(_ binding: Binding<Bool>) -> Binding<Bool> {
        Binding(
            get: { binding.wrappedValue },
            set: { newValue in
                withAnimation(.easeInOut(duration: 0.16)) {
                    binding.wrappedValue = newValue
                }
            }
        )
    }

    private func promotionalCard(
        icon: AnyView,
        title: String,
        subtitle: String,
        actionTitle: String,
        action: @escaping () -> Void
    ) -> some View {
        HStack(alignment: .center, spacing: 14) {
            icon

            VStack(alignment: .leading, spacing: 4) {
                Text(title)
                    .font(.system(size: 15, weight: .semibold, design: .rounded))
                    .foregroundStyle(.primary)

                Text(subtitle)
                    .font(.system(size: 12, weight: .medium, design: .rounded))
                    .foregroundStyle(.secondary)
            }

            Spacer(minLength: 12)

            Button(action: action) {
                Text(actionTitle)
                    .font(.system(size: 12, weight: .semibold, design: .rounded))
                    .padding(.horizontal, 14)
                    .padding(.vertical, 8)
                    .background(
                        Capsule(style: .continuous)
                            .fill(Color.accentColor.opacity(colorScheme == .dark ? 0.22 : 0.12))
                    )
            }
            .buttonStyle(.plain)
            .help(actionTitle)
        }
    }

    private func pickerOnlyRow<Content: View>(@ViewBuilder content: () -> Content) -> some View {
        HStack {
            Spacer(minLength: 0)
            content()
        }
    }
}

private struct SettingsSection<Content: View>: View {
    @Environment(\.colorScheme) private var colorScheme
    let title: String
    let icon: String?
    let headingToggle: Binding<Bool>?
    let contentSpacing: CGFloat
    let contentPadding: CGFloat
    @ViewBuilder let content: Content

    init(
        title: String,
        icon: String? = nil,
        headingToggle: Binding<Bool>? = nil,
        contentSpacing: CGFloat = 12,
        contentPadding: CGFloat = 14,
        @ViewBuilder content: () -> Content
    ) {
        self.title = title
        self.icon = icon
        self.headingToggle = headingToggle
        self.contentSpacing = contentSpacing
        self.contentPadding = contentPadding
        self.content = content()
    }

    private var sectionBackgroundColor: Color {
        colorScheme == .dark ? Color(nsColor: .controlBackgroundColor) : Color.white.opacity(0.62)
    }

    var body: some View {
        VStack(alignment: .leading, spacing: contentSpacing) {
            HStack(spacing: 9) {
                if let icon {
                    Image(systemName: icon)
                        .font(.system(size: 14, weight: .medium))
                        .foregroundStyle(Color.accentColor)
                        .frame(width: 29, height: 29)
                        .background(Color.accentColor.opacity(0.10), in: RoundedRectangle(cornerRadius: 8))
                        .accessibilityHidden(true)
                }
                Text(title)
                    .font(.system(size: 15, weight: .semibold, design: .rounded))
                    .accessibilityAddTraits(.isHeader)
                if let headingToggle {
                    Spacer(minLength: 10)
                    Toggle(title, isOn: headingToggle)
                        .labelsHidden()
                        .toggleStyle(.switch)
                }
            }

            content
        }
        .padding(contentPadding)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(
            RoundedRectangle(cornerRadius: 18, style: .continuous)
                .fill(sectionBackgroundColor)
        )
        .overlay {
            RoundedRectangle(cornerRadius: 18, style: .continuous)
                .stroke(Color.primary.opacity(0.06), lineWidth: 1)
        }
    }
}

private struct SettingsDesktopDeviceRow: View {
    let device: DesktopClipboardSync.Device
    let action: () -> Void

    var body: some View {
        HStack(spacing: 10) {
            Image(systemName: device.isTrusted ? "checkmark.shield" : "desktopcomputer")
                .font(.system(size: 15, weight: .medium))
                .foregroundStyle(device.isTrusted ? Color.accentColor : Color.secondary)
                .frame(width: 29)
                .accessibilityHidden(true)
            VStack(alignment: .leading, spacing: 3) {
                Text(device.name)
                    .font(.subheadline.weight(.medium))
                    .lineLimit(1)
                    .truncationMode(.middle)
                    .help(device.name)
                Text(device.identifier)
                    .font(.system(.caption, design: .monospaced))
                    .foregroundStyle(.secondary)
            }
            .frame(maxWidth: .infinity, alignment: .leading)

            HStack(spacing: 4) {
                Circle()
                    .fill(device.isOnline ? Color.green : Color.secondary.opacity(0.55))
                    .frame(width: 6, height: 6)
                    .accessibilityHidden(true)
                Text(L10n.tr(device.isOnline ? "transfer.online" : "settings.desktop_sync_offline"))
                    .font(.caption)
                    .foregroundStyle(.secondary)
            }
            .fixedSize()

            Button(L10n.tr(device.isTrusted ? "settings.desktop_sync_forget" : "settings.desktop_sync_trust"), action: action)
                .buttonStyle(.bordered)
                .controlSize(.small)
                .fixedSize()
                .disabled(!device.isOnline && !device.isTrusted)
        }
        .padding(.vertical, 2)
    }
}

private struct LibraryStorageView: View {
    let historyURL: URL?
    @State private var usage = LibraryStorage()
    @State private var busy = false
    @State private var cleared = false

    private func bytes(_ count: Int64) -> String {
        L10n.fileSize(count)
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 5) {
            HStack {
                Text(L10n.tr("library.storage")).fontWeight(.medium)
                Spacer()
                Button(L10n.tr("library.clear")) {
                    Task { await update(clear: true) }
                }
                .disabled(busy)
            }
            Text(L10n.format("library.summary", bytes(usage.history), bytes(usage.statistics),
                             bytes(usage.cache), bytes(usage.reclaimable)))
                .font(.system(size: 12))
            Text(L10n.tr(usage.partial ? "library.partial" : cleared ? "library.cleared" : "library.cache_hint"))
                .font(.caption).foregroundStyle(.secondary)
        }
        .task { await update(clear: false) }
    }

    @MainActor
    private func update(clear: Bool) async {
        guard !busy else { return }
        busy = true
        let url = historyURL
        if clear {
            ClipboardPreviewImageProvider.shared.clear()
            ClipboardSourceAppIconProvider.shared.clear()
        }
        usage = await Task.detached(priority: .utility) {
            LibraryStorage.inspect(history: url, cache: ClipboardRowDragPayload.temporaryImageDirectory, clear: clear)
        }.value
        cleared = clear
        busy = false
    }
}

struct SettingsRow<Content: View>: View {
    let title: String
    @ViewBuilder let content: Content

    var body: some View {
        HStack(alignment: .center, spacing: 12) {
            Text(title)
                .font(.system(size: 12, weight: .medium, design: .rounded))
                .foregroundStyle(.primary)
                .frame(maxWidth: .infinity, alignment: .leading)

            content
                .frame(alignment: .trailing)
        }
    }
}

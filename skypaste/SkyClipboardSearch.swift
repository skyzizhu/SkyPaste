import Foundation

struct ClipboardSourceAppOption: Identifiable, Hashable {
    let bundleID: String
    let name: String

    var id: String { bundleID }
}

enum ClipboardSourceSelection: Hashable {
    case allApps
    case phone
    case desktop
    case app(bundleID: String)

    var cacheKey: String {
        switch self {
        case .allApps:
            return "all-apps"
        case .phone:
            return "phone"
        case .desktop:
            return "desktop"
        case .app(let bundleID):
            return "app:\(bundleID)"
        }
    }

    func matches(_ item: ClipboardItem) -> Bool {
        switch self {
        case .allApps:
            return true
        case .phone:
            return item.source.isDeviceSynced
        case .desktop:
            return item.source == .desktopDevice
        case .app(let bundleID):
            return item.source != .desktopDevice && item.sourceApp?.bundleID == bundleID
        }
    }
}

struct ClipboardSearchQuery {
    enum ItemType: Hashable {
        case text
        case image
        case file
        case folder
        case code
        case url
        case email
    }

    enum SourceScope: Hashable {
        case local
        case phone
        case icloud
        case desktop
    }

    enum DateScope: Hashable {
        case today
        case yesterday
        case lastSevenDays
    }

    static func tokens(_ raw: String) -> [String] {
        var quoted = false
        return raw.split { character in
            if character == "\"" { quoted.toggle() }
            return !quoted && character.isWhitespace
        }.map(String.init)
    }

    private let apps: [String]
    private let excluded: [String]
    let terms: [String]
    let types: Set<ItemType>
    let sources: Set<SourceScope>
    let dates: Set<DateScope>
    let favoritesOnly: Bool

    init(rawValue: String) {
        var parsedApps: [String] = []
        var parsedExcluded: [String] = []
        var parsedTerms: [String] = []
        var parsedTypes = Set<ItemType>()
        var parsedSources = Set<SourceScope>()
        var parsedDates = Set<DateScope>()
        var parsedFavoritesOnly = false

        for token in Self.tokens(rawValue.lowercased()) {
            let trimmed = token.trimmingCharacters(in: .whitespacesAndNewlines)
            guard !trimmed.isEmpty else { continue }

            switch trimmed {
            case "fav", "favorite", "favorites", "收藏":
                parsedFavoritesOnly = true
            case "today", "今天":
                parsedDates.insert(.today)
            case "yesterday", "昨天":
                parsedDates.insert(.yesterday)
            case "date:7d":
                parsedDates.insert(.lastSevenDays)
            default:
                let quotes = CharacterSet(charactersIn: "\"")
                if trimmed.hasPrefix("app:"), trimmed.count > 4 {
                    parsedApps.append(String(trimmed.dropFirst(4)).trimmingCharacters(in: quotes))
                } else if trimmed.hasPrefix("exclude:"), trimmed.count > 8 {
                    parsedExcluded.append(String(trimmed.dropFirst(8)).trimmingCharacters(in: quotes))
                } else if let type = Self.parseTypeToken(trimmed) {
                    parsedTypes.insert(type)
                } else if let source = Self.parseSourceToken(trimmed) {
                    parsedSources.insert(source)
                } else {
                    let term = trimmed.trimmingCharacters(in: quotes)
                    if !term.isEmpty { parsedTerms.append(term) }
                }
            }
        }

        apps = parsedApps
        excluded = parsedExcluded
        terms = parsedTerms
        types = parsedTypes
        sources = parsedSources
        dates = parsedDates
        favoritesOnly = parsedFavoritesOnly
    }

    func matches(_ item: ClipboardItem) -> Bool {
        if favoritesOnly, !item.isFavorite {
            return false
        }

        if !types.isEmpty, !types.contains(where: { matches($0, item: item) }) {
            return false
        }

        if !sources.isEmpty, !sources.contains(where: { matches($0, item: item) }) {
            return false
        }

        if !dates.isEmpty, !dates.contains(where: { matches($0, item: item) }) {
            return false
        }

        if !apps.isEmpty {
            guard let source = item.sourceApp else { return false }
            let name = source.name.lowercased(), id = source.bundleID.lowercased()
            guard apps.contains(where: { name.contains($0) || id.contains($0) }) else { return false }
        }
        if terms.isEmpty && excluded.isEmpty { return true }
        let haystack = item.searchableText
        if excluded.contains(where: { !$0.isEmpty && haystack.contains($0) }) { return false }
        return terms.allSatisfy { haystack.contains($0) }
    }

    private static func parseTypeToken(_ token: String) -> ItemType? {
        switch token {
        case "type:text", "is:text":
            return .text
        case "type:image", "type:img", "is:image":
            return .image
        case "type:file", "type:files", "is:file":
            return .file
        case "type:folder", "type:directory", "type:dir", "is:folder", "is:directory":
            return .folder
        case "type:code", "is:code":
            return .code
        case "type:url", "type:link", "is:url":
            return .url
        case "type:email", "type:mail", "is:email", "is:mail":
            return .email
        default:
            return nil
        }
    }

    private static func parseSourceToken(_ token: String) -> SourceScope? {
        switch token {
        case "source:mac", "source:local":
            return .local
        case "source:desktop":
            return .desktop
        case "source:phone", "source:iphone", "source:universal", "source:device":
            return .phone
        case "source:icloud", "source:cloud":
            return .icloud
        default:
            return nil
        }
    }

    private func matches(_ type: ItemType, item: ClipboardItem) -> Bool {
        switch type {
        case .text:
            return item.isPlainText
        case .image:
            return item.isImage || item.containsImageFiles
        case .file:
            return item.containsFiles
        case .folder:
            return item.containsFolders
        case .code:
            return item.isCode
        case .url:
            return item.isURL
        case .email:
            return item.isEmail
        }
    }

    private func matches(_ source: SourceScope, item: ClipboardItem) -> Bool {
        switch source {
        case .local:
            return item.source == .local
        case .desktop:
            return item.source == .desktopDevice
        case .phone:
            return item.source == .universalClipboard || item.source == .lanDevice
        case .icloud:
            return item.source == .cloudKit
        }
    }

    private func matches(_ date: DateScope, item: ClipboardItem) -> Bool {
        let calendar = Calendar.current
        switch date {
        case .lastSevenDays:
            let today = calendar.startOfDay(for: Date())
            guard let first = calendar.date(byAdding: .day, value: -6, to: today) else { return false }
            return item.createdAt >= first && calendar.startOfDay(for: item.createdAt) <= today
        case .today:
            return calendar.isDateInToday(item.createdAt)
        case .yesterday:
            return calendar.isDateInYesterday(item.createdAt)
        }
    }
}

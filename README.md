# SkyPaste — Clipboard Manager for macOS & Windows

<p align="center">
  <img src="skypaste/Assets.xcassets/AppIcon.appiconset/icon_512x512@2x.png" alt="SkyPaste app icon" width="120">
</p>

<p align="center">
  <strong>A lightweight clipboard history manager for Mac and Windows.</strong><br>
  Save, search, preview, organize, and sync copied text, links, images, files, folders, code, and email addresses.
</p>

<p align="center">
  <a href="README.zh-CN.md">中文</a> | English
</p>

<p align="center">
  <a href="https://apps.apple.com/us/app/skypaste-clipboard-manager/id6760884520?mt=12">Mac App Store</a> ·
  <a href="https://github.com/skyzizhu/SkyPaste/releases/latest">Windows Downloads (x64)</a>
</p>

SkyPaste records searchable clipboard history, groups items by type, and provides quick access from the menu bar on macOS or the system tray on Windows.

## Downloads

| Platform | Package | Notes |
|---|---|---|
| macOS | [Mac App Store](https://apps.apple.com/us/app/skypaste-clipboard-manager/id6760884520?mt=12) · [SkyPaste-macOS.zip](https://github.com/skyzizhu/SkyPaste/releases/latest) | macOS 13+ |
| Windows 10/11 (x64) | `SkyPaste-windows-portable.zip` or `SkyPaste-Setup-*-x64.exe` from [Releases](https://github.com/skyzizhu/SkyPaste/releases/latest) | Portable or installer |

## Features (both platforms)

- Clipboard history for text, links, images, files, folders, code, and email addresses, with source-app badges and day-based groups.
- Filters: All / Text / Image / Files / Folders / Code / URL / Email / Favorites — reorderable, order persisted.
- Powerful search: case-insensitive substring matching, `type:` / `source:` tokens, `fav`, `today`, `yesterday`, plus **pinyin-initial search** (`jtgj` → 截图工具) on Windows.
- Quick access: menu-bar popover (macOS) / tray popover (Windows).
- Global hotkey (default ⌘⇧V on macOS, Ctrl+Shift+V on Windows), paste-back to the previous app, quick-copy shortcuts.
- Image preview with zoom, pan, pen annotation, and full-resolution PNG export.
- File/folder details with contents listing and an image-file dual view.
- Statistics: copy trends, category breakdown, and source-app stats across five time ranges.
- Favorites that survive history trimming, batch operations, delete-day with confirmation.
- Privacy content filtering (password managers, OTP codes, bank cards via Luhn, API tokens/JWT/private keys) and per-app ignore lists.
- Appearance: follow system / light / dark. Six UI languages: English, 简体中文, 繁體中文, 日本語, 한국어, Français.
- Local SQLite storage with automatic corruption recovery.

### Sync

- **macOS ↔ macOS**: iCloud (CloudKit) text sync, plus Universal Clipboard receive from iPhone.
- **Windows ↔ macOS**: Connect both computers to the same local network, enable **Computer sync** in **Sync & Privacy**, and match the device IDs before trusting the other computer on both sides. New text copies are encrypted in transit and appear in the other computer's SkyPaste history while both devices are online.
- **Phone → Windows**: SkyPaste records items that Windows Phone Link delivers to the Windows clipboard. See the [Windows setup guide](SkyPasteWindows/README.md#手机剪贴板).

### Local file transfers

Transfer files and folders between Macs, Windows PCs, or both. On the same LAN, enable computer and file sync on each device, verify the device IDs and trust each other. Copy files on the source computer. The receiver sees names and the source device before downloading anything by default.

- Open **File Transfers** from the menu bar, tray, or a pending item. Queue, pause, resume, cancel, or retry downloads. Closing the window keeps downloads running. When quitting normally, confirm the pause and choose Resume in File Transfers after relaunching.
- Under **Sync & Privacy**, choose a folder, ask where to save, enable notifications, or set concurrent downloads to one or two. Automatic reception from trusted devices is off by default and mutually exclusive with asking for a folder.
- Files stay in SkyPaste by default. Custom folders keep both copies on name conflicts; if the move fails, SkyPaste retains the download internally. Transfer records are separate from clipboard history. Removing a record does not delete files saved to a user folder.
- The sender retains up to 256 offers for up to 24 hours. Keep it online and the originals accessible. Copy again if an offer expires. Updated peers support resuming after pausing or quitting normally. Older peers, missing partial files or changes to the source may require starting over.

## Screenshots

### Menu Bar Clipboard History (macOS)

![SkyPaste menu bar clipboard history](docs/screen/screen_2.png)

### Main Clipboard Panel (macOS)

![SkyPaste main clipboard panel](docs/screen/screen_3.png)

### Preferences (macOS)

![SkyPaste preferences](docs/screen/screen_4.png)

## Local Storage

- macOS: `~/Library/Application Support/SkyPaste/history.sqlite`
- Windows: `%APPDATA%\SkyPaste\history.sqlite`

SkyPaste stores clipboard history locally by default. macOS can optionally sync text through iCloud.

## Building

| Platform | Requirements | Command |
|---|---|---|
| macOS | Xcode 16+ | `open skypaste.xcodeproj` → Run |
| Windows / cross-build | .NET 8 SDK | `cd SkyPasteWindows && dotnet build SkyPaste.sln && dotnet test tests/SkyPaste.Tests/SkyPaste.Tests.csproj` |

Windows publish (self-contained single-file):

```bash
cd SkyPasteWindows
dotnet publish src/SkyPaste/SkyPaste.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish
```

CI builds and tests every push on `windows-latest`; tag releases additionally produce an Inno Setup installer and attach all packages to the GitHub Release.

## Repository Layout

```
skypaste/            macOS app (Swift/SwiftUI, App Store)
SkyPasteWindows/     Windows app (WPF + .NET 8) — see its README for details
docs/                privacy policy, release checklists, screenshots
website/             landing page
```

## Permissions

- macOS: paste-back may request Accessibility; App Sandbox with iCloud + local network.
- Windows uses SendInput to paste back into the previous app.

## License

[MIT](LICENSE)

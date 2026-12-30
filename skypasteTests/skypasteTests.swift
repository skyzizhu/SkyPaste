import AppKit
import Foundation
import Testing
@testable import SkyPaste

@Suite("SkyPaste core models")
struct SkyPasteCoreModelTests {
    @Test func urlTextIsDetectedAsURLAndNotPlainText() {
        let item = ClipboardItem(
            content: .text("https://example.com/path"),
            fingerprint: "url"
        )

        #expect(item.isURL)
        #expect(!item.isPlainText)
        #expect(ClipboardFilter.url.matches(item))
        #expect(!ClipboardFilter.text.matches(item))
    }

    @Test func domainTextWithoutSchemeIsDetectedAsURL() {
        let item = ClipboardItem(
            content: .text("www.example.com/path"),
            fingerprint: "url-without-scheme"
        )

        #expect(item.isURL)
        #expect(ClipboardFilter.url.matches(item))
        #expect(item.browserURL?.absoluteString == "https://www.example.com/path")
    }

    @Test func ipAddressTextIsDetectedAsURL() {
        let item = ClipboardItem(
            content: .text("58.250.106.113"),
            fingerprint: "url-ip"
        )

        #expect(item.isURL)
        #expect(ClipboardFilter.url.matches(item))
        #expect(item.browserURL?.absoluteString == "https://58.250.106.113")
    }

    @Test func functionCallTextIsNotDetectedAsURL() {
        let item = ClipboardItem(
            content: .text("app.run()"),
            fingerprint: "function-call"
        )

        #expect(!item.isURL)
        #expect(!ClipboardFilter.url.matches(item))
        #expect(ClipboardFilter.text.matches(item))
    }

    @Test func regularTextStaysPlainText() {
        let item = ClipboardItem(
            content: .text("Hello SkyPaste"),
            fingerprint: "text"
        )

        #expect(item.isPlainText)
        #expect(!item.isURL)
        #expect(!item.isCode)
        #expect(ClipboardFilter.text.matches(item))
        #expect(item.supportsTranslation)
    }

    @Test func translationIsOnlyAvailableForNonemptyPlainText() {
        let url = ClipboardItem(content: .text("https://example.com"), fingerprint: "translate-url")
        let email = ClipboardItem(content: .text("hello@example.com"), fingerprint: "translate-email")
        let code = ClipboardItem(content: .text("func greet() { print(\"hello\") }"), fingerprint: "translate-code")
        let whitespace = ClipboardItem(content: .text("  \n "), fingerprint: "translate-whitespace")

        #expect(!url.supportsTranslation)
        #expect(!email.supportsTranslation)
        #expect(!code.supportsTranslation)
        #expect(!whitespace.supportsTranslation)
    }

    @Test func codeLikeTextIsDetectedAsCode() {
        let item = ClipboardItem(
            content: .text("""
            func greet() {
                print(\"hello\")
            }
            """),
            fingerprint: "code"
        )

        #expect(item.isCode)
        #expect(ClipboardFilter.code.matches(item))
    }

    @Test func naturalLanguageTextIsNotDetectedAsCode() {
        let item = ClipboardItem(
            content: .text("Let me know if this target looks good with the current product direction."),
            fingerprint: "english-not-code"
        )

        #expect(!item.isCode)
        #expect(!ClipboardFilter.code.matches(item))
        #expect(ClipboardFilter.text.matches(item))
    }

    @Test func warningMessageTextIsNotDetectedAsCode() {
        let item = ClipboardItem(
            content: .text("Publishing changes from within view updates is not allowed, this will cause undefined behavior."),
            fingerprint: "swiftui-warning-text"
        )

        #expect(!item.isCode)
        #expect(!ClipboardFilter.code.matches(item))
        #expect(ClipboardFilter.text.matches(item))
    }

    @Test func sqlStatementTextIsDetectedAsCode() {
        let item = ClipboardItem(
            content: .text("SELECT name FROM users WHERE id = 1;"),
            fingerprint: "sql-code"
        )

        #expect(item.isCode)
        #expect(ClipboardFilter.code.matches(item))
    }

    @Test func emailTextIsDetectedAsEmailOnly() {
        let item = ClipboardItem(
            content: .text("hello@example.com"),
            fingerprint: "email"
        )

        #expect(item.isEmail)
        #expect(!item.isURL)
        #expect(!item.isPlainText)
        #expect(ClipboardFilter.email.matches(item))
        #expect(!ClipboardFilter.url.matches(item))
        #expect(!ClipboardFilter.text.matches(item))
        #expect(item.title == "hello@example.com")
        #expect(item.mailtoURL?.absoluteString == "mailto:hello@example.com")
        #expect(ClipboardSearchQuery(rawValue: "type:email").matches(item))
    }

    @Test func textContainingEmailStaysPlainText() {
        let item = ClipboardItem(
            content: .text("Please contact hello@example.com for details."),
            fingerprint: "text-with-email"
        )

        #expect(!item.isEmail)
        #expect(!ClipboardFilter.email.matches(item))
        #expect(ClipboardFilter.text.matches(item))
    }

    @Test func favoritesFilterMatchesOnlyFavoriteItems() {
        let item = ClipboardItem(
            id: UUID(),
            createdAt: Date(),
            content: .text("Pinned note"),
            fingerprint: "favorite",
            isFavorite: true
        )

        #expect(item.isFavorite)
        #expect(ClipboardFilter.favorites.matches(item))
    }

    @Test func sharingItemsUseURLForURLText() {
        let item = ClipboardItem(
            content: .text("https://example.com/path?q=1"),
            fingerprint: "url-share"
        )

        let sharingItems = ClipboardSharingService.sharingItems(for: item)

        #expect(sharingItems.count == 1)
        #expect((sharingItems.first as? URL)?.absoluteString == "https://example.com/path?q=1")
    }

    @Test func sharingItemsNormalizeURLTextWithoutScheme() {
        let item = ClipboardItem(
            content: .text("www.example.com/path"),
            fingerprint: "url-share-without-scheme"
        )

        let sharingItems = ClipboardSharingService.sharingItems(for: item)

        #expect(sharingItems.count == 1)
        #expect((sharingItems.first as? URL)?.absoluteString == "https://www.example.com/path")
    }

    @Test func sharingItemsUseFileURLsForFileClipboardItems() {
        let fileURL = URL(fileURLWithPath: "/tmp/SkyPaste/Report.pdf")
        let item = ClipboardItem(
            content: .fileURLs(urls: [fileURL], pasteboardPayload: nil),
            fingerprint: "file-share"
        )

        let sharingItems = ClipboardSharingService.sharingItems(for: item)

        #expect(sharingItems.count == 1)
        #expect((sharingItems.first as? URL) == fileURL)
    }

    @Test func sharingItemsIgnoreBlankText() {
        let item = ClipboardItem(
            content: .text("   \n\t  "),
            fingerprint: "blank-share"
        )

        #expect(ClipboardSharingService.sharingItems(for: item).isEmpty)
    }

    @Test func sharingItemsKeepSingleWordTextAsText() {
        let item = ClipboardItem(
            content: .text("target"),
            fingerprint: "plain-share"
        )

        let sharingItems = ClipboardSharingService.sharingItems(for: item)

        #expect(sharingItems.count == 1)
        #expect((sharingItems.first as? String) == "target")
    }

    @Test func imageTitlePrefersExplicitName() {
        let item = ClipboardItem(
            content: .image(data: Data(), name: "Preview.png", originalByteCount: 2048, previewOnly: false),
            fingerprint: "image"
        )

        #expect(item.isImage)
        #expect(item.title == "Preview.png")
        #expect(ClipboardFilter.image.matches(item))
    }

    @Test @MainActor func imageAnnotationsExportRealPNGWithVisibleStroke() throws {
        let source = try #require(NSBitmapImageRep(
            bitmapDataPlanes: nil,
            pixelsWide: 64,
            pixelsHigh: 32,
            bitsPerSample: 8,
            samplesPerPixel: 4,
            hasAlpha: true,
            isPlanar: false,
            colorSpaceName: .deviceRGB,
            bytesPerRow: 0,
            bitsPerPixel: 0
        ))
        let graphics = try #require(NSGraphicsContext(bitmapImageRep: source))
        NSGraphicsContext.saveGraphicsState()
        NSGraphicsContext.current = graphics
        NSColor.white.setFill()
        NSRect(x: 0, y: 0, width: 64, height: 32).fill()
        graphics.flushGraphics()
        NSGraphicsContext.restoreGraphicsState()
        let image = NSImage(size: NSSize(width: 64, height: 32))
        image.addRepresentation(source)

        let stroke = ImageAnnotationStroke(
            points: [CGPoint(x: 0.25, y: 0.5), CGPoint(x: 0.75, y: 0.5)],
            color: .red,
            widthFraction: 0.125
        )
        let png = try #require(ImageAnnotationRenderer.pngData(for: image, strokes: [stroke]))
        #expect(png.prefix(8).elementsEqual([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
        let sourcePNG = try #require(source.representation(using: .png, properties: [:]))
        let backgroundPNG = try #require(ImageAnnotationRenderer.pngData(for: sourcePNG, strokes: [stroke]))
        #expect(backgroundPNG.prefix(8).elementsEqual([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))

        let rendered = try #require(NSBitmapImageRep(data: png))
        let backgroundRendered = try #require(NSBitmapImageRep(data: backgroundPNG))
        #expect(rendered.pixelsWide == 64)
        #expect(rendered.pixelsHigh == 32)
        #expect(backgroundRendered.pixelsWide == 64)
        #expect(backgroundRendered.pixelsHigh == 32)
        let markedPixel = try #require(rendered.colorAt(x: 32, y: 16)?.usingColorSpace(.deviceRGB))
        let backgroundMarkedPixel = try #require(backgroundRendered.colorAt(x: 32, y: 16)?.usingColorSpace(.deviceRGB))
        let untouchedPixel = try #require(rendered.colorAt(x: 2, y: 2)?.usingColorSpace(.deviceRGB))
        #expect(markedPixel.redComponent > markedPixel.greenComponent + 0.2)
        #expect(backgroundMarkedPixel.redComponent > backgroundMarkedPixel.greenComponent + 0.2)
        #expect(untouchedPixel.redComponent > 0.9)
        #expect(untouchedPixel.greenComponent > 0.9)

        let wideStroke = ImageAnnotationStroke(
            points: stroke.points,
            color: .red,
            widthFraction: 0.5
        )
        let widePNG = try #require(ImageAnnotationRenderer.pngData(for: image, strokes: [wideStroke]))
        let wideImage = try #require(NSBitmapImageRep(data: widePNG))
        let thinEdge = try #require(rendered.colorAt(x: 32, y: 11)?.usingColorSpace(.deviceRGB))
        let wideEdge = try #require(wideImage.colorAt(x: 32, y: 11)?.usingColorSpace(.deviceRGB))
        #expect(thinEdge.greenComponent > 0.9)
        #expect(wideEdge.redComponent > wideEdge.greenComponent + 0.2)
    }

    @Test @MainActor func cropThenAnnotateUsesCroppedCoordinates() throws {
        let image = NSImage(size: NSSize(width: 80, height: 64), flipped: false) { rect in
            NSColor.white.setFill()
            rect.fill()
            return true
        }
        let crop = ImageAnnotationStroke(
            points: [CGPoint(x: 0.75, y: 0.75), CGPoint(x: 0.25, y: 0.25)],
            color: .red, widthFraction: 0.1, tool: .crop
        )
        let mark = ImageAnnotationStroke(
            points: [CGPoint(x: 0.25, y: 0.5), CGPoint(x: 0.75, y: 0.5)],
            color: .red, widthFraction: 0.1, tool: .arrow
        )
        let data = try #require(ImageAnnotationRenderer.pngData(for: image, strokes: [crop, mark]))
        let result = try #require(NSBitmapImageRep(data: data))
        let original = try #require(image.cgImage(forProposedRect: nil, context: nil, hints: nil))
        #expect(result.pixelsWide * 2 == original.width)
        #expect(result.pixelsHigh * 2 == original.height)
        let pixel = try #require(result.colorAt(x: result.pixelsWide / 2, y: result.pixelsHigh / 2)?.usingColorSpace(.deviceRGB))
        #expect(pixel.redComponent > pixel.greenComponent + 0.2)
    }

    @Test @MainActor func imageFiltersStayWithinSelection() throws {
        let image = NSImage(size: NSSize(width: 64, height: 64), flipped: false) { rect in
            NSColor.white.setFill()
            rect.fill()
            NSColor.black.setFill()
            NSRect(x: 31, y: 0, width: 2, height: 64).fill()
            return true
        }
        for tool in [ImageAnnotationTool.blur, .mosaic] {
            let filter = ImageAnnotationStroke(points: [CGPoint(x: 0.25, y: 0.25), CGPoint(x: 0.75, y: 0.75)],
                                               color: .red, widthFraction: 0.08, tool: tool)
            let data = try #require(ImageAnnotationRenderer.pngData(for: image, strokes: [filter]))
            let result = try #require(NSBitmapImageRep(data: data))
            let x = result.pixelsWide / 2
            let y = result.pixelsHigh / 2
            let outside = try #require(result.colorAt(x: x, y: 1)?.usingColorSpace(.deviceRGB))
            let inside = try #require(result.colorAt(x: x + result.pixelsWide / 32, y: y)?.usingColorSpace(.deviceRGB))
            #expect(outside.redComponent < 0.1)
            #expect(inside.redComponent < 0.99)
        }
    }

    @Test @MainActor func editHistoryNeverExportsAnOriginalWhileRendering() {
        let item = ClipboardItem(content: .image(data: Data(), name: "test.png", originalByteCount: 0,
                                                  previewOnly: false), fingerprint: "image")
        let session = ImageAnnotationSession()
        let mark = ImageAnnotationStroke(points: [.zero, CGPoint(x: 1, y: 1)], color: .red,
                                         widthFraction: 0.1, tool: .mosaic)
        session.add(mark, to: item)
        #expect(session.dragItem(item) == nil)
        session.clear(item)
        #expect(session.dragItem(item)?.id == item.id)
        session.undo(item)
        #expect(session.strokes == [mark])
        #expect(session.dragItem(item) == nil)
        session.redo(item)
        #expect(session.strokes.isEmpty)
        session.undo(item)
        session.add(mark, to: item)
        #expect(!session.canRedo)
        session.cancel()
    }

    @Test @MainActor func nativeImageZoomKeepsClickedPointInPlace() {
        let scrollView = NSScrollView(frame: NSRect(x: 0, y: 0, width: 200, height: 100))
        scrollView.allowsMagnification = true
        scrollView.maxMagnification = 5
        scrollView.documentView = NSView(frame: NSRect(x: 0, y: 0, width: 200, height: 100))

        let point = CGPoint(x: 50, y: 50)
        scrollView.setMagnification(3, centeredAt: point)
        let viewportX = (point.x - scrollView.contentView.bounds.minX) * scrollView.magnification
        let viewportY = (point.y - scrollView.contentView.bounds.minY) * scrollView.magnification

        #expect(abs(viewportX - point.x) < 0.01)
        #expect(abs(viewportY - point.y) < 0.01)
    }

    @Test func urlSubtitleUsesURLLabelInsteadOfRawLink() {
        let item = ClipboardItem(
            content: .text("https://example.com/path?q=1"),
            fingerprint: "url"
        )

        #expect(item.isURL)
        #expect(item.subtitle == L10n.tr("filter.url"))
        #expect(item.browserURL?.absoluteString == "https://example.com/path?q=1")
    }

    @Test func imageOptimizerPreservesUniversalClipboardSource() {
        let item = ClipboardItem(
            id: UUID(),
            createdAt: Date(),
            content: .image(data: Data([0x1, 0x2, 0x3]), name: "shot.png", originalByteCount: 3, previewOnly: false),
            fingerprint: "img:test",
            source: .universalClipboard
        )

        let optimized = ClipboardImageOptimizer.memoryOptimizedItem(item)

        #expect(optimized.source == .universalClipboard)
    }

    @Test func imageOptimizerPreservesLocalSourceAppMetadata() {
        let item = ClipboardItem(
            id: UUID(),
            createdAt: Date(),
            content: .image(data: Data([0x1, 0x2, 0x3]), name: "shot.png", originalByteCount: 3, previewOnly: false),
            fingerprint: "img:local-source",
            source: .local,
            sourceApp: ClipboardSourceApp(bundleID: "com.apple.finder", name: "Finder")
        )

        let optimized = ClipboardImageOptimizer.memoryOptimizedItem(item)

        #expect(optimized.sourceApp == ClipboardSourceApp(bundleID: "com.apple.finder", name: "Finder"))
    }

    @Test func universalClipboardSourceClearsLocalSourceAppMetadata() {
        let item = ClipboardItem(
            id: UUID(),
            createdAt: Date(),
            content: .text("Copied from iPhone"),
            fingerprint: "txt:iphone",
            source: .local,
            sourceApp: ClipboardSourceApp(bundleID: "com.apple.finder", name: "Finder")
        )

        let universalItem = item.withSource(.universalClipboard)

        #expect(universalItem.source == .universalClipboard)
        #expect(universalItem.sourceApp == nil)
        #expect(ClipboardSearchQuery(rawValue: "source:phone").matches(universalItem))
    }

    @Test func phoneSourceSelectionIncludesOnlyDeviceSyncedItems() {
        let localItem = ClipboardItem(
            content: .text("Mac"),
            fingerprint: "txt:mac"
        )
        let universalItem = ClipboardItem(
            content: .text("iPhone"),
            fingerprint: "txt:iphone",
            source: .universalClipboard
        )
        let cloudItem = ClipboardItem(
            content: .text("Cloud"),
            fingerprint: "txt:cloud",
            source: .cloudKit
        )

        #expect(!ClipboardSourceSelection.phone.matches(localItem))
        #expect(ClipboardSourceSelection.phone.matches(universalItem))
        #expect(ClipboardSourceSelection.phone.matches(cloudItem))
    }

    @Test func desktopSourceSelectionKeepsRemoteComputersSeparateFromPhoneAndAppSources() {
        let windowsSource = ClipboardSourceApp(bundleID: "desktop-platform:windows:PC", name: "PC")
        let desktop = ClipboardItem(content: .text("From Windows"), fingerprint: "txt:windows", source: .desktopDevice)
            .withSourceApp(windowsSource)
        let olderDesktop = ClipboardItem(content: .text("Older desktop copy"), fingerprint: "txt:older", source: .desktopDevice)
        let phone = ClipboardItem(content: .text("From phone"), fingerprint: "txt:phone", source: .universalClipboard)
        let local = ClipboardItem(content: .text("From this Mac"), fingerprint: "txt:local")

        #expect([desktop, olderDesktop, phone, local].filter(ClipboardSourceSelection.desktop.matches) == [desktop, olderDesktop])
        #expect(!ClipboardSourceSelection.phone.matches(desktop))
        #expect(!ClipboardSourceSelection.app(bundleID: windowsSource.bundleID).matches(desktop))
    }

    @Test func singleFileClipboardItemUsesFileMetadata() {
        let item = ClipboardItem(
            content: .fileURLs(urls: [URL(fileURLWithPath: "/tmp/Report.pdf")], pasteboardPayload: nil),
            fingerprint: "file:/tmp/Report.pdf"
        )

        #expect(item.isFileCollection)
        #expect(item.singleFileSystemItemKind == .file)
        #expect(item.title == L10n.format("clipboard.file_single", "Report.pdf"))
        #expect(item.subtitle == L10n.tr("clipboard.subtitle.file"))
        #expect(item.openActionTitle == L10n.tr("menu.open_file"))
        #expect(item.containingFolderURL?.path == "/tmp")
    }

    @Test func singleFolderClipboardItemUsesFolderMetadata() {
        let item = ClipboardItem(
            content: .fileURLs(urls: [URL(fileURLWithPath: "/tmp/SkyPaste Folder", isDirectory: true)], pasteboardPayload: nil),
            fingerprint: "file:/tmp/SkyPaste Folder"
        )

        #expect(item.isFileCollection)
        #expect(item.singleFileSystemItemKind == .folder)
        #expect(item.title == "/tmp/SkyPaste Folder")
        #expect(item.subtitle == L10n.tr("clipboard.subtitle.folder"))
        #expect(item.openActionTitle == L10n.tr("menu.open_folder"))
    }

    @Test func multipleFolderClipboardItemUsesFolderCountMetadata() {
        let item = ClipboardItem(
            content: .fileURLs(urls: [
                URL(fileURLWithPath: "/tmp/Folder A", isDirectory: true),
                URL(fileURLWithPath: "/tmp/Folder B", isDirectory: true)
            ], pasteboardPayload: nil),
            fingerprint: "file:/tmp/Folder A|/tmp/Folder B"
        )

        #expect(item.title == L10n.format("clipboard.folder_count", 2))
        #expect(item.subtitle == L10n.format("clipboard.subtitle.folder_count", 2))
        #expect(item.openActionTitle == L10n.tr("menu.open_item"))
    }

    @Test func fileAndFolderFiltersMatchTheirOwnTypes() {
        let fileItem = ClipboardItem(
            content: .fileURLs(urls: [URL(fileURLWithPath: "/tmp/Report.pdf")], pasteboardPayload: nil),
            fingerprint: "file:/tmp/Report.pdf"
        )
        let folderItem = ClipboardItem(
            content: .fileURLs(urls: [URL(fileURLWithPath: "/tmp/SkyPaste Folder", isDirectory: true)], pasteboardPayload: nil),
            fingerprint: "file:/tmp/SkyPaste Folder"
        )
        let textItem = ClipboardItem(
            content: .text("hello"),
            fingerprint: "txt:hello"
        )

        #expect(ClipboardFilter.file.matches(fileItem))
        #expect(!ClipboardFilter.file.matches(folderItem))
        #expect(ClipboardFilter.folder.matches(folderItem))
        #expect(!ClipboardFilter.folder.matches(fileItem))
        #expect(!ClipboardFilter.file.matches(textItem))
        #expect(!ClipboardFilter.folder.matches(textItem))
    }

    @Test func imageFilesAreIncludedInBothImageAndFileFilters() {
        let imageFileItem = ClipboardItem(
            content: .fileURLs(urls: [URL(fileURLWithPath: "/tmp/Screenshot.png")], pasteboardPayload: nil),
            fingerprint: "file:/tmp/Screenshot.png"
        )

        #expect(ClipboardFilter.file.matches(imageFileItem))
        #expect(ClipboardFilter.image.matches(imageFileItem))
        #expect(ClipboardSearchQuery(rawValue: "type:image").matches(imageFileItem))
        #expect(ClipboardSearchQuery(rawValue: "type:file").matches(imageFileItem))
        #expect(imageFileItem.subtitle == L10n.format("clipboard.subtitle.image_file_format", "PNG"))
    }

    @Test func mixedImageAndRegularFilesStayInImageAndFileFilters() {
        let mixedFilesItem = ClipboardItem(
            content: .fileURLs(
                urls: [
                    URL(fileURLWithPath: "/tmp/Screenshot.png"),
                    URL(fileURLWithPath: "/tmp/Report.pdf")
                ],
                pasteboardPayload: nil
            ),
            fingerprint: "files:mixed-image-and-file"
        )

        #expect(ClipboardFilter.image.matches(mixedFilesItem))
        #expect(ClipboardFilter.file.matches(mixedFilesItem))
        #expect(!ClipboardFilter.folder.matches(mixedFilesItem))
        #expect(ClipboardSearchQuery(rawValue: "type:image").matches(mixedFilesItem))
        #expect(ClipboardSearchQuery(rawValue: "type:file").matches(mixedFilesItem))
    }

    @Test func mixedImageFilesAndFoldersStayInImageFileAndFolderFilters() {
        let mixedImageAndFolderItem = ClipboardItem(
            content: .fileURLs(
                urls: [
                    URL(fileURLWithPath: "/tmp/Screenshot.png"),
                    URL(fileURLWithPath: "/tmp/SkyPaste Folder", isDirectory: true)
                ],
                pasteboardPayload: nil
            ),
            fingerprint: "files:mixed-image-and-folder"
        )

        #expect(ClipboardFilter.image.matches(mixedImageAndFolderItem))
        #expect(ClipboardFilter.file.matches(mixedImageAndFolderItem))
        #expect(ClipboardFilter.folder.matches(mixedImageAndFolderItem))
        #expect(ClipboardSearchQuery(rawValue: "type:image").matches(mixedImageAndFolderItem))
        #expect(ClipboardSearchQuery(rawValue: "type:file").matches(mixedImageAndFolderItem))
    }

    @Test func sensitiveClipboardFilterDetectsCodesCardsAndTokens() {
        let otpItem = ClipboardItem(content: .text("123456"), fingerprint: "otp")
        let cardItem = ClipboardItem(content: .text("4242 4242 4242 4242"), fingerprint: "card")
        let tokenItem = ClipboardItem(content: .text("sk-1234567890abcdefghijklmnop"), fingerprint: "token")

        #expect(SensitiveClipboardContentFilter.shouldExclude(otpItem))
        #expect(SensitiveClipboardContentFilter.shouldExclude(cardItem))
        #expect(SensitiveClipboardContentFilter.shouldExclude(tokenItem))
    }

    @Test func sensitiveClipboardFilterDetectsKnownPasswordManagerApps() {
        let item = ClipboardItem(
            id: UUID(),
            createdAt: Date(),
            content: .text("plain-text-copy"),
            fingerprint: "pwd-app",
            source: .local,
            sourceApp: ClipboardSourceApp(bundleID: "com.1password.1password", name: "1Password"),
            isFavorite: false,
            isSnippet: false
        )

        #expect(SensitiveClipboardContentFilter.shouldExclude(item))
    }

    @Test func clipboardFilterOrderNormalizationKeepsOnlyReorderableItems() {
        let normalized = ClipboardFilter.normalizedReorderableOrder([
            .url,
            .all,
            .file,
            .url,
            .favorites
        ])

        #expect(normalized == [.url, .file, .text, .image, .folder, .code, .email])
    }

    @Test func clipboardFilterDisplayOrderKeepsAllFirstAndFavoritesLast() {
        let displayOrder = ClipboardFilter.displayOrder(from: [.folder, .url])

        #expect(displayOrder == [.all, .folder, .url, .text, .image, .file, .code, .email, .favorites])
    }

    @Test func filePasteboardPayloadRoundTripsThroughClipboardDecoder() {
        let url = URL(fileURLWithPath: "/tmp/Report.pdf")
        let payload = ClipboardFilePasteboardPayload(items: [
            ClipboardPasteboardItemPayload(entries: [
                ClipboardPasteboardEntryPayload(
                    type: NSPasteboard.PasteboardType.fileURL.rawValue,
                    storage: .string(url.absoluteString)
                ),
                ClipboardPasteboardEntryPayload(
                    type: "com.huaibor.skypaste.test-file-marker",
                    storage: .data(Data([0x1, 0x2, 0x3]))
                )
            ])
        ])

        let item = ClipboardItem(
            id: UUID(),
            createdAt: Date(),
            content: .fileURLs(urls: [url], pasteboardPayload: payload),
            fingerprint: "file:\(url.path)",
            source: .local
        )

        let pasteboard = NSPasteboard.withUniqueName()
        ClipboardDecoder.write(item, to: pasteboard)

        let restoredItems = pasteboard.pasteboardItems ?? []
        #expect(restoredItems.count == 1)
        #expect(restoredItems.first?.string(forType: .fileURL) == url.absoluteString)
        #expect(restoredItems.first?.data(forType: NSPasteboard.PasteboardType("com.huaibor.skypaste.test-file-marker")) == Data([0x1, 0x2, 0x3]))

        let decoded = ClipboardDecoder.decode(from: pasteboard)
        guard case .item(let decodedItem) = decoded else {
            Issue.record("Expected file item after roundtrip decode")
            return
        }

        #expect(decodedItem.fileURLs == [url])
        #expect(decodedItem.filePasteboardPayload?.hasEntries == true)
        let markerEntry = decodedItem.filePasteboardPayload?.items
            .flatMap(\.entries)
            .first(where: { $0.type == "com.huaibor.skypaste.test-file-marker" })

        guard let markerEntry else {
            Issue.record("Expected custom file marker to survive payload roundtrip")
            return
        }

        #expect(markerEntry.storage == .data(Data([0x1, 0x2, 0x3])))
    }

    @Test func fileWriteAddsLegacyFinderFileListType() {
        let url = URL(fileURLWithPath: "/tmp/Report.pdf")
        let item = ClipboardItem(
            content: .fileURLs(urls: [url], pasteboardPayload: nil),
            fingerprint: "file:\(url.path)"
        )

        let pasteboard = NSPasteboard.withUniqueName()
        ClipboardDecoder.write(item, to: pasteboard)

        let filenames = pasteboard.propertyList(forType: NSPasteboard.PasteboardType("NSFilenamesPboardType")) as? [String]
        #expect(filenames == [url.path])
        #expect(pasteboard.pasteboardItems?.first?.string(forType: .fileURL) == url.absoluteString)
        #expect(pasteboard.pasteboardItems?.first?.string(forType: .URL) == url.absoluteString)
        #expect(pasteboard.pasteboardItems?.first?.string(forType: NSPasteboard.PasteboardType("public.url-name")) == url.lastPathComponent)
        #expect(pasteboard.pasteboardItems?.first?.string(forType: .string) == url.lastPathComponent)
    }

    @Test func folderWriteAddsFinderCompatibleNameTypes() {
        let url = URL(fileURLWithPath: "/tmp/SkyPaste Folder", isDirectory: true)
        let item = ClipboardItem(
            content: .fileURLs(urls: [url], pasteboardPayload: nil),
            fingerprint: "file:\(url.path)"
        )

        let pasteboard = NSPasteboard.withUniqueName()
        ClipboardDecoder.write(item, to: pasteboard)

        let fileURLString = pasteboard.pasteboardItems?.first?.string(forType: .fileURL)
        let restoredURL = fileURLString.flatMap(URL.init(string:))?.standardizedFileURL
        let filenames = pasteboard.propertyList(forType: NSPasteboard.PasteboardType("NSFilenamesPboardType")) as? [String]
        #expect(filenames == [url.path])
        #expect(restoredURL?.path == url.standardizedFileURL.path)
        #expect(pasteboard.pasteboardItems?.first?.string(forType: NSPasteboard.PasteboardType("public.url-name")) == url.lastPathComponent)
        #expect(pasteboard.pasteboardItems?.first?.string(forType: .string) == url.lastPathComponent)
    }

    @Test func fileSystemPreviewSnapshotListsImmediateDirectoryEntries() throws {
        let fileManager = FileManager.default
        let rootDirectory = fileManager.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
        let nestedDirectory = rootDirectory.appendingPathComponent("Subdir", isDirectory: true)
        let topLevelFile = rootDirectory.appendingPathComponent("notes.txt")
        let nestedFile = nestedDirectory.appendingPathComponent("deep.txt")

        try fileManager.createDirectory(at: nestedDirectory, withIntermediateDirectories: true)
        try Data([0x1, 0x2, 0x3]).write(to: topLevelFile)
        try Data([0x4, 0x5, 0x6, 0x7]).write(to: nestedFile)
        defer {
            try? fileManager.removeItem(at: rootDirectory)
        }

        let item = ClipboardItem(
            content: .fileURLs(urls: [rootDirectory], pasteboardPayload: nil),
            fingerprint: "file:\(rootDirectory.path)"
        )

        let snapshot = FileSystemPreviewSnapshot.build(for: item)

        #expect(snapshot.kind == .folder)
        #expect(snapshot.itemCount == 2)
        #expect(snapshot.sizeBytes == 7)
        #expect(snapshot.directoryEntries.map(\.name) == ["Subdir", "notes.txt"])
        #expect(!snapshot.directoryEntries.map(\.name).contains("deep.txt"))
    }

    @Test func imageFilePreviewDecodesExistingImageFile() throws {
        let url = FileManager.default.temporaryDirectory.appendingPathComponent("\(UUID().uuidString).png")
        let bitmap = try #require(NSBitmapImageRep(
            bitmapDataPlanes: nil,
            pixelsWide: 12,
            pixelsHigh: 8,
            bitsPerSample: 8,
            samplesPerPixel: 4,
            hasAlpha: true,
            isPlanar: false,
            colorSpaceName: .deviceRGB,
            bytesPerRow: 0,
            bitsPerPixel: 0
        ))
        let data = try #require(bitmap.representation(using: .png, properties: [:]))
        try data.write(to: url)
        defer { try? FileManager.default.removeItem(at: url) }

        let item = ClipboardItem(content: .fileURLs(urls: [url], pasteboardPayload: nil), fingerprint: url.path)
        let preview = ImageFilePreviewDecoder.decode(at: url)

        #expect(item.isSingleImageFile)
        #expect(preview?.width == 12)
        #expect(preview?.height == 8)

        let stroke = ImageAnnotationStroke(
            points: [CGPoint(x: 0.2, y: 0.2), CGPoint(x: 0.8, y: 0.8)],
            color: .red,
            widthFraction: 0.08
        )
        let annotatedData = try #require(ImageAnnotationRenderer.pngData(for: url, strokes: [stroke]))
        #expect(NSImage(data: annotatedData) != nil)
        #expect(ImageFilePreviewDecoder.decode(at: url)?.width == 12)
    }

    @Test func imageFilePreviewIsUnavailableWhenFileIsMissing() {
        let url = FileManager.default.temporaryDirectory.appendingPathComponent("\(UUID().uuidString).png")
        #expect(ImageFilePreviewDecoder.decode(at: url) == nil)
    }

    @Test func imageFilePreviewIsUnavailableWhenImageDataIsInvalid() throws {
        let url = FileManager.default.temporaryDirectory.appendingPathComponent("\(UUID().uuidString).png")
        try Data("not an image".utf8).write(to: url)
        defer { try? FileManager.default.removeItem(at: url) }

        #expect(ImageFilePreviewDecoder.decode(at: url) == nil)
    }

    @Test func chineseLanguageSelectionRespectsScriptAndRegion() {
        for id in ["zh-TW", "zh_HK", "zh-MO", "yue", "zh-Hant-CN"] {
            #expect(L10n.normalizedSupportedLanguage(from: id) == "zh-Hant")
        }
        for id in ["zh-CN", "zh-SG", "zh-Hans-HK", "yue-Hans"] {
            #expect(L10n.normalizedSupportedLanguage(from: id) == "zh-Hans")
        }
    }

    @Test func supportedLanguagesAreRecognized() {
        #expect(LanguageCatalog.isSupported("en"))
        #expect(LanguageCatalog.isSupported("zh-Hans"))
        #expect(LanguageCatalog.isSupported("zh-Hant"))
        #expect(LanguageCatalog.isSupported("ja"))
        #expect(LanguageCatalog.isSupported("ko"))
        #expect(LanguageCatalog.isSupported("fr"))
        #expect(!LanguageCatalog.isSupported("de"))
    }

    @Test func launchAtLoginRequiresApplicationsFolder() {
        let installedAppURL = URL(fileURLWithPath: "/Applications/SkyPaste.app", isDirectory: true)
        let userInstalledAppURL = FileManager.default.homeDirectoryForCurrentUser
            .appendingPathComponent("Applications", isDirectory: true)
            .appendingPathComponent("SkyPaste.app", isDirectory: true)
        let derivedDataAppURL = URL(
            fileURLWithPath: "/Users/test/Library/Developer/Xcode/DerivedData/SkyPaste/Build/Products/Debug/SkyPaste.app",
            isDirectory: true
        )

        #expect(AppSettings.canConfigureLaunchAtLogin(for: installedAppURL))
        #expect(AppSettings.canConfigureLaunchAtLogin(for: userInstalledAppURL))
        #expect(!AppSettings.canConfigureLaunchAtLogin(for: derivedDataAppURL))
    }

    @Test func appearanceModesMapToExpectedAppKitAppearances() {
        #expect(AppAppearanceMode.system.nsAppearance == nil)
        #expect(AppAppearanceMode.light.nsAppearance?.name == .aqua)
        #expect(AppAppearanceMode.dark.nsAppearance?.name == .darkAqua)
    }

    @Test func cloudSyncUploadsOnlyLocalTextItems() {
        let localText = ClipboardItem(
            id: UUID(),
            createdAt: Date(),
            content: .text("hello"),
            fingerprint: "txt:hello",
            source: .local
        )
        let universalText = ClipboardItem(
            id: UUID(),
            createdAt: Date(),
            content: .text("hello"),
            fingerprint: "txt:hello",
            source: .universalClipboard
        )
        let localImage = ClipboardItem(
            id: UUID(),
            createdAt: Date(),
            content: .image(data: Data([0x1]), name: nil, originalByteCount: 1, previewOnly: false),
            fingerprint: "img:1",
            source: .local
        )

        #expect(CloudClipboardSyncPolicy.shouldUpload(localText))
        #expect(!CloudClipboardSyncPolicy.shouldUpload(universalText))
        #expect(!CloudClipboardSyncPolicy.shouldUpload(localImage))
    }

    @Test func cloudSyncAppliesOnlyNewerIncomingItems() {
        let now = Date()
        let existing = ClipboardItem(
            id: UUID(),
            createdAt: now,
            content: .text("hello"),
            fingerprint: "txt:hello",
            source: .local
        )
        let olderIncoming = ClipboardItem(
            id: UUID(),
            createdAt: now.addingTimeInterval(-5),
            content: .text("hello"),
            fingerprint: "txt:hello",
            source: .cloudKit
        )
        let newerIncoming = ClipboardItem(
            id: UUID(),
            createdAt: now.addingTimeInterval(5),
            content: .text("hello"),
            fingerprint: "txt:hello",
            source: .cloudKit
        )

        #expect(!CloudClipboardSyncPolicy.shouldApplyIncoming(olderIncoming, over: existing))
        #expect(CloudClipboardSyncPolicy.shouldApplyIncoming(newerIncoming, over: existing))
    }

    @Test func cloudSyncBackfillCandidatesIncludeOnlyLocalTextInAscendingDateOrder() {
        let now = Date()
        let newestLocalText = ClipboardItem(
            id: UUID(),
            createdAt: now,
            content: .text("Newest"),
            fingerprint: "txt:newest",
            source: .local
        )
        let oldestLocalText = ClipboardItem(
            id: UUID(),
            createdAt: now.addingTimeInterval(-20),
            content: .text("Oldest"),
            fingerprint: "txt:oldest",
            source: .local
        )
        let universalText = ClipboardItem(
            id: UUID(),
            createdAt: now.addingTimeInterval(-10),
            content: .text("Phone"),
            fingerprint: "txt:phone",
            source: .universalClipboard
        )
        let localImage = ClipboardItem(
            id: UUID(),
            createdAt: now.addingTimeInterval(-5),
            content: .image(data: Data([0x1]), name: nil, originalByteCount: 1, previewOnly: false),
            fingerprint: "img:1",
            source: .local
        )

        let candidates = CloudClipboardSyncPolicy.backfillUploadCandidates(
            from: [newestLocalText, universalText, oldestLocalText, localImage]
        )

        #expect(candidates.map(\.fingerprint) == ["txt:oldest", "txt:newest"])
    }

    @Test func cloudSyncMissingUploadCandidatesExcludeExistingRemoteRecords() {
        let now = Date()
        let first = ClipboardItem(
            id: UUID(),
            createdAt: now.addingTimeInterval(-20),
            content: .text("First"),
            fingerprint: "txt:first",
            source: .local
        )
        let second = ClipboardItem(
            id: UUID(),
            createdAt: now,
            content: .text("Second"),
            fingerprint: "txt:second",
            source: .local
        )

        let existing = Set([SkyCloudClipboardSchema.recordName(for: first.fingerprint)])
        let candidates = CloudClipboardSyncPolicy.missingUploadCandidates(
            from: [second, first],
            existingRecordNames: existing
        )

        #expect(candidates.map(\.fingerprint) == ["txt:second"])
    }

    @Test func cloudSyncRecordNameIsStablePerFingerprint() {
        let first = SkyCloudClipboardSchema.recordName(for: "txt:hello")
        let second = SkyCloudClipboardSchema.recordName(for: "txt:hello")
        let different = SkyCloudClipboardSchema.recordName(for: "txt:world")

        #expect(first == second)
        #expect(first != different)
        #expect(first.hasPrefix("clip-"))
    }

    @Test func cloudSyncFetchQueryUsesCreatedAtInsteadOfRecordName() {
        let cutoff = Date(timeIntervalSince1970: 1_700_000_000)
        let query = CloudClipboardSyncManager.makeFetchQuery(since: cutoff)

        let predicateFormat = query.predicate.predicateFormat
        #expect(predicateFormat.contains(SkyCloudClipboardSchema.Field.createdAt))
        #expect(!predicateFormat.localizedCaseInsensitiveContains("recordName"))
        #expect(query.sortDescriptors?.first?.key == SkyCloudClipboardSchema.Field.createdAt)
    }

    @Test func cloudSyncSessionCursorTracksNewestFetchedRecord() {
        let older = Date(timeIntervalSince1970: 1_700_000_000)
        let newer = older.addingTimeInterval(42)

        let sessionCursor = CloudClipboardSyncPolicy.updatedFetchSessionCursor(
            current: older,
            ingesting: newer
        )

        #expect(sessionCursor == newer)
    }

    @Test func cloudSyncFinalCursorAdvancesOnlyAfterSuccessfulFetchCompletion() {
        let previous = Date(timeIntervalSince1970: 1_700_000_000)
        let fetchedMax = previous.addingTimeInterval(120)

        #expect(
            CloudClipboardSyncPolicy.finalizedFetchCursor(previous: previous, fetchedMax: nil) == previous
        )
        #expect(
            CloudClipboardSyncPolicy.finalizedFetchCursor(previous: previous, fetchedMax: fetchedMax) == fetchedMax
        )
    }

    @Test func searchQueryMatchesFullTextAndStructuredTokens() {
        let item = ClipboardItem(
            id: UUID(),
            createdAt: Date(),
            content: .text("""
            This is a longer note about project launch readiness and rollout details.
            """),
            fingerprint: "txt:search",
            source: .cloudKit
        )

        #expect(ClipboardSearchQuery(rawValue: "rollout").matches(item))
        #expect(ClipboardSearchQuery(rawValue: "type:text source:icloud").matches(item))
        #expect(!ClipboardSearchQuery(rawValue: "type:image").matches(item))
        #expect(!ClipboardSearchQuery(rawValue: "source:phone").matches(item))
    }

    @Test func searchQueryMatchesLocalSourceAppName() {
        let item = ClipboardItem(
            id: UUID(),
            createdAt: Date(),
            content: .text("Finder sourced note"),
            fingerprint: "txt:finder",
            source: .local,
            sourceApp: ClipboardSourceApp(bundleID: "com.apple.finder", name: "Finder")
        )

        #expect(ClipboardSearchQuery(rawValue: "finder").matches(item))
        #expect(ClipboardSearchQuery(rawValue: "com.apple.finder").matches(item))
    }

    @Test func historyQueryCombinesSourceApplicationDateAndPhrases() {
        let item = ClipboardItem(id: UUID(), createdAt: Date(), content: .text("annual work plan"),
                                 fingerprint: "plan", sourceApp: ClipboardSourceApp(bundleID: "app.editor", name: "Studio Editor"),
                                 isFavorite: true)
        #expect(ClipboardSearchQuery(rawValue: "date:7d fav app:\"studio editor\" \"work plan\" exclude:draft").matches(item))
        #expect(!ClipboardSearchQuery(rawValue: "app:browser").matches(item))
        #expect(!ClipboardSearchQuery(rawValue: "\"annual plan\"").matches(item))
        #expect(!ClipboardSearchQuery(rawValue: "exclude:\"work plan\"").matches(item))
        #expect(!ClipboardSearchQuery(rawValue: "source:desktop").matches(item))
        #expect(ClipboardSearchQuery(rawValue: "source:desktop").matches(item.withSource(.desktopDevice)))
    }

    @Test func historyUndoPreservesOriginalsAndSkipsNewCopies() throws {
        let url = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString + ".sqlite")
        defer { try? FileManager.default.removeItem(at: url) }
        let database = try ClipboardDatabase(fileURL: url)
        let first = ClipboardItem(content: .text("repeat"), fingerprint: "repeat")
        let next = ClipboardItem(content: .text("repeat"), fingerprint: "repeat")
        let image = ClipboardItem(id: UUID(), createdAt: Date(), content: .image(data: Data([1, 2, 3]), name: "test",
                                    originalByteCount: 3, previewOnly: false), fingerprint: "original", isFavorite: true)
        try database.save(first, maxItems: 10)
        try database.save(image, maxItems: 10)
        try database.deleteWithUndo([first.id, image.id])
        let empty = try database.loadRecent(limit: 10)
        #expect(empty.isEmpty)
        try database.save(next, maxItems: 10)
        try database.restoreDeleted(limit: 10)
        let rows = try database.loadRecent(limit: 10)
        #expect(Set(rows.map(\.id)) == Set([image.id, next.id]))
        let restored = try #require(rows.first(where: { $0.id == image.id }))
        #expect(restored.isFavorite)
        #expect(restored.previewImageData == Data([1, 2, 3]))
    }

    @Test func libraryCleanupOnlyRemovesOldGeneratedFiles() throws {
        let manager = FileManager.default
        let folder = manager.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
        try manager.createDirectory(at: folder, withIntermediateDirectories: false)
        defer { try? manager.removeItem(at: folder) }
        let old = folder.appendingPathComponent("old-\(UUID().uuidString).png")
        let recent = folder.appendingPathComponent("new-\(UUID().uuidString).jpg")
        let other = folder.appendingPathComponent("original.png")
        for file in [old, recent, other] {
            try Data([1, 2, 3]).write(to: file)
            if file != recent {
                try manager.setAttributes([.modificationDate: Date().addingTimeInterval(-7200)], ofItemAtPath: file.path)
            }
        }
        let usage = LibraryStorage.inspect(history: nil, cache: folder, clear: true)
        #expect(usage.cache == 3)
        #expect(!manager.fileExists(atPath: old.path))
        #expect(manager.fileExists(atPath: recent.path))
        #expect(manager.fileExists(atPath: other.path))
    }

    @Test func clipboardDatabasePersistsLocalSourceAppMetadata() throws {
        let databaseURL = FileManager.default.temporaryDirectory
            .appendingPathComponent(UUID().uuidString)
            .appendingPathExtension("sqlite")
        defer {
            try? FileManager.default.removeItem(at: databaseURL)
        }

        let database = try ClipboardDatabase(fileURL: databaseURL)
        let item = ClipboardItem(
            id: UUID(),
            createdAt: Date(),
            content: .text("Finder sourced note"),
            fingerprint: "txt:finder-db",
            source: .local,
            sourceApp: ClipboardSourceApp(bundleID: "com.apple.finder", name: "Finder")
        )

        try database.save(item, maxItems: 10)
        let restored = try database.loadRecent(limit: 10)

        #expect(restored.count == 1)
        #expect(restored.first?.sourceApp == ClipboardSourceApp(bundleID: "com.apple.finder", name: "Finder"))
    }

    @Test func clipboardDatabasePreservesFavoritesWhenTrimmingHistory() throws {
        let databaseURL = FileManager.default.temporaryDirectory
            .appendingPathComponent(UUID().uuidString)
            .appendingPathExtension("sqlite")
        defer {
            try? FileManager.default.removeItem(at: databaseURL)
        }

        let database = try ClipboardDatabase(fileURL: databaseURL)
        let now = Date()
        let favoriteItem = ClipboardItem(
            id: UUID(),
            createdAt: now.addingTimeInterval(-300),
            content: .text("Pinned note"),
            fingerprint: "txt:pinned-trim",
            source: .local,
            isFavorite: true
        )
        let recentOne = ClipboardItem(
            id: UUID(),
            createdAt: now.addingTimeInterval(-120),
            content: .text("Recent 1"),
            fingerprint: "txt:recent-1",
            source: .local
        )
        let recentTwo = ClipboardItem(
            id: UUID(),
            createdAt: now.addingTimeInterval(-60),
            content: .text("Recent 2"),
            fingerprint: "txt:recent-2",
            source: .local
        )

        try database.save(favoriteItem, maxItems: 2)
        try database.save(recentOne, maxItems: 2)
        try database.save(recentTwo, maxItems: 2)

        let visibleItems = try database.loadVisibleItems(historyLimit: 2)
        let restoredFingerprints = visibleItems.map(\.fingerprint)

        #expect(restoredFingerprints.contains(favoriteItem.fingerprint))
        #expect(restoredFingerprints.contains(recentOne.fingerprint))
        #expect(restoredFingerprints.contains(recentTwo.fingerprint))
    }

    @Test func clipboardDatabaseStillLimitsNonFavoriteHistory() throws {
        let databaseURL = FileManager.default.temporaryDirectory
            .appendingPathComponent(UUID().uuidString)
            .appendingPathExtension("sqlite")
        defer {
            try? FileManager.default.removeItem(at: databaseURL)
        }

        let database = try ClipboardDatabase(fileURL: databaseURL)
        let now = Date()
        let oldest = ClipboardItem(
            id: UUID(),
            createdAt: now.addingTimeInterval(-180),
            content: .text("Oldest"),
            fingerprint: "txt:oldest",
            source: .local
        )
        let middle = ClipboardItem(
            id: UUID(),
            createdAt: now.addingTimeInterval(-120),
            content: .text("Middle"),
            fingerprint: "txt:middle",
            source: .local
        )
        let newest = ClipboardItem(
            id: UUID(),
            createdAt: now.addingTimeInterval(-60),
            content: .text("Newest"),
            fingerprint: "txt:newest",
            source: .local
        )

        try database.save(oldest, maxItems: 2)
        try database.save(middle, maxItems: 2)
        try database.save(newest, maxItems: 2)

        let recentItems = try database.loadRecent(limit: 10)
        let recentFingerprints = recentItems.map(\.fingerprint)

        #expect(recentItems.count == 2)
        #expect(!recentFingerprints.contains(oldest.fingerprint))
        #expect(recentFingerprints.contains(middle.fingerprint))
        #expect(recentFingerprints.contains(newest.fingerprint))
    }

    @Test func clipboardDatabasePrunesUnfavoritedItemsOutsideHistoryLimit() throws {
        let databaseURL = FileManager.default.temporaryDirectory
            .appendingPathComponent(UUID().uuidString)
            .appendingPathExtension("sqlite")
        defer {
            try? FileManager.default.removeItem(at: databaseURL)
        }

        let database = try ClipboardDatabase(fileURL: databaseURL)
        let now = Date()
        let oldFavorite = ClipboardItem(
            id: UUID(),
            createdAt: now.addingTimeInterval(-300),
            content: .text("Old pinned note"),
            fingerprint: "txt:old-pinned",
            source: .local,
            isFavorite: true
        )
        let recentOne = ClipboardItem(
            id: UUID(),
            createdAt: now.addingTimeInterval(-120),
            content: .text("Recent 1"),
            fingerprint: "txt:recent-visible-1",
            source: .local
        )
        let recentTwo = ClipboardItem(
            id: UUID(),
            createdAt: now.addingTimeInterval(-60),
            content: .text("Recent 2"),
            fingerprint: "txt:recent-visible-2",
            source: .local
        )

        try database.save(oldFavorite, maxItems: 2)
        try database.save(recentOne, maxItems: 2)
        try database.save(recentTwo, maxItems: 2)
        try database.setFavorite(false, forID: oldFavorite.id)
        try database.trimToLimit(2)

        let restoredFingerprints = try database.loadRecent(limit: 10).map(\.fingerprint)

        #expect(!restoredFingerprints.contains(oldFavorite.fingerprint))
        #expect(restoredFingerprints.contains(recentOne.fingerprint))
        #expect(restoredFingerprints.contains(recentTwo.fingerprint))
    }

    @Test func searchQueryMatchesStructuredFileTokens() {
        let item = ClipboardItem(
            id: UUID(),
            createdAt: Date(),
            content: .fileURLs(urls: [URL(fileURLWithPath: "/tmp/Contracts", isDirectory: true)], pasteboardPayload: nil),
            fingerprint: "file:/tmp/Contracts",
            source: .local
        )

        #expect(!ClipboardSearchQuery(rawValue: "type:file").matches(item))
        #expect(ClipboardSearchQuery(rawValue: "type:folder").matches(item))
        #expect(!ClipboardSearchQuery(rawValue: "type:image").matches(item))
    }

    @Test func searchQueryMatchesFavoritesAndRelativeDates() {
        let favoriteItem = ClipboardItem(
            id: UUID(),
            createdAt: Date(),
            content: .text("Pinned note"),
            fingerprint: "txt:pinned",
            source: .local,
            isFavorite: true
        )
        let oldItem = ClipboardItem(
            id: UUID(),
            createdAt: Calendar.current.date(byAdding: .day, value: -1, to: Date()) ?? Date(),
            content: .text("Yesterday note"),
            fingerprint: "txt:yesterday",
            source: .local
        )

        #expect(ClipboardSearchQuery(rawValue: "fav today").matches(favoriteItem))
        #expect(!ClipboardSearchQuery(rawValue: "fav").matches(oldItem))
        #expect(ClipboardSearchQuery(rawValue: "yesterday").matches(oldItem))
    }

}

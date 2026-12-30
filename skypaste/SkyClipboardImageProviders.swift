import AppKit
import Foundation
import ImageIO

final class ClipboardPreviewImageProvider {
    static let shared = ClipboardPreviewImageProvider()

    private let cache: NSCache<NSString, NSImage> = {
        let values = NSCache<NSString, NSImage>()
        values.countLimit = 256
        values.totalCostLimit = 32 * 1024 * 1024
        return values
    }()

    func clear() { cache.removeAllObjects() }

    private let queue = DispatchQueue(label: "com.huaibor.skypaste.preview-image-provider", qos: .userInitiated)

    func loadThumbnail(at url: URL, maxPixelSize: Int, completion: @escaping (NSImage?) -> Void) {
        let cacheKey = "\(url.path)#\(maxPixelSize)" as NSString
        if let cached = cache.object(forKey: cacheKey) {
            completion(cached)
            return
        }

        queue.async {
            let image = self.makeThumbnail(for: url, maxPixelSize: maxPixelSize)
            if let image {
                let rep = image.representations.first
                let pixels = max(1, rep?.pixelsWide ?? 1) * max(1, rep?.pixelsHigh ?? 1)
                self.cache.setObject(image, forKey: cacheKey, cost: pixels * 4)
            }
            DispatchQueue.main.async {
                completion(image)
            }
        }
    }

    func loadThumbnail(from data: Data, cacheKey rawCacheKey: String, maxPixelSize: Int, completion: @escaping (NSImage?) -> Void) {
        let cacheKey = rawCacheKey as NSString
        if let cached = cache.object(forKey: cacheKey) {
            completion(cached)
            return
        }

        queue.async {
            let source = CGImageSourceCreateWithData(data as CFData, nil)
            let image = source.flatMap { self.makeThumbnail(from: $0, maxPixelSize: maxPixelSize) }
                ?? NSImage(data: data)
            if let image {
                let rep = image.representations.first
                let pixels = max(1, rep?.pixelsWide ?? 1) * max(1, rep?.pixelsHigh ?? 1)
                self.cache.setObject(image, forKey: cacheKey, cost: pixels * 4)
            }
            DispatchQueue.main.async {
                completion(image)
            }
        }
    }

    private func makeThumbnail(for url: URL, maxPixelSize: Int) -> NSImage? {
        let options = [kCGImageSourceShouldCache: false] as CFDictionary
        guard let source = CGImageSourceCreateWithURL(url as CFURL, options) else {
            return NSImage(contentsOf: url)
        }

        return makeThumbnail(from: source, maxPixelSize: maxPixelSize) ?? NSImage(contentsOf: url)
    }

    private func makeThumbnail(from source: CGImageSource, maxPixelSize: Int) -> NSImage? {
        let thumbnailOptions = [
            kCGImageSourceCreateThumbnailFromImageAlways: true,
            kCGImageSourceCreateThumbnailWithTransform: true,
            kCGImageSourceShouldCacheImmediately: false,
            kCGImageSourceThumbnailMaxPixelSize: maxPixelSize
        ] as CFDictionary

        guard let cgImage = CGImageSourceCreateThumbnailAtIndex(source, 0, thumbnailOptions) else {
            return nil
        }

        return NSImage(cgImage: cgImage, size: NSSize(width: cgImage.width, height: cgImage.height))
    }
}

final class ClipboardSourceAppIconProvider {
    static let shared = ClipboardSourceAppIconProvider()

    private let cache: NSCache<NSString, NSImage> = {
        let values = NSCache<NSString, NSImage>()
        values.countLimit = 256
        values.totalCostLimit = 32 * 1024 * 1024
        return values
    }()

    func clear() { cache.removeAllObjects() }

    private let queue = DispatchQueue(label: "com.huaibor.skypaste.source-app-icon-provider", qos: .utility)

    func loadIcon(for sourceApp: ClipboardSourceApp, completion: @escaping (NSImage?) -> Void) {
        let cacheKey = sourceApp.bundleID as NSString
        if let cached = cache.object(forKey: cacheKey) {
            completion(cached)
            return
        }

        queue.async {
            let image: NSImage?
            if let appURL = NSWorkspace.shared.urlForApplication(withBundleIdentifier: sourceApp.bundleID) {
                let icon = NSWorkspace.shared.icon(forFile: appURL.path)
                icon.size = NSSize(width: 16, height: 16)
                image = icon
            } else {
                image = nil
            }

            if let image {
                let rep = image.representations.first
                let pixels = max(1, rep?.pixelsWide ?? 1) * max(1, rep?.pixelsHigh ?? 1)
                self.cache.setObject(image, forKey: cacheKey, cost: pixels * 4)
            }

            DispatchQueue.main.async {
                completion(image)
            }
        }
    }
}

using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Data.Sqlite;
using SkyPaste.Core.Core;
using SkyPaste.Core.Data;
using SkyPaste.Core.Models;

namespace SkyPaste.Core.Services;

/// <summary>
/// Port of macOS ClipboardStore: owns the visible item list, the per-filter
/// buckets, the search/filter pipeline (async with generation guard), history
/// trimming, favorites, and batch operations. Statistics are recorded on add.
/// </summary>
public sealed class ClipboardStore
{
    private enum HistoryWriteResult { Stored, Trimmed, Failed }

    private readonly ClipboardDatabase _database;
    private readonly StatisticsDatabase _statistics;
    private readonly AppSettingsService _settings;
    private readonly ConcurrentDictionary<int, CancellationTokenSource> _filterGenerations = new();
    private int _filterGeneration;

    /// <summary>Set by the WPF layer to swap full images for memory-friendly thumbnails.</summary>
    public Func<ClipboardItem, ClipboardItem>? MemoryOptimizer { get; set; }

    /// <summary>Raised after any list mutation; the UI re-renders.</summary>
    public event Action? ItemsChanged;

    /// <summary>Raised every time a statistic is recorded (statistics view reloads).</summary>
    public event Action? StatisticsChanged;

    public ClipboardStore(ClipboardDatabase database, StatisticsDatabase statistics, AppSettingsService settings,
        Func<ClipboardItem, ClipboardItem>? memoryOptimizer = null)
    {
        _database = database;
        _statistics = statistics;
        _settings = settings;
        MemoryOptimizer = memoryOptimizer;
        _settings.HistoryLimitChanged += ApplyHistoryLimit;

        LoadInitial();
    }

    public LibraryStorage InspectStorage(string cachePath, bool clear) =>
        LibraryStorage.Inspect(_database.DatabasePath, _statistics.DatabasePath, cachePath, clear);

    public string? StartupNotice { get; private set; }

    private void LoadInitial()
    {
        if (_database.RecoveryBackupDirectory is not null)
        {
            StartupNotice = Localization.L10n.T("notice.database_recovered");
        }

        try
        {
            Items = _database.LoadVisibleItems(_settings.HistoryLimit, MemoryOptimizer);
        }
        catch (Exception)
        {
            Items = new List<ClipboardItem>();
        }
        _statistics.SeedRetainedHistoryIfNeeded(Items);
        UpdateFilteredItemsSync();
    }

    // ---- state -----------------------------------------------------------

    public List<ClipboardItem> Items { get; private set; } = new();

    public IReadOnlyDictionary<ClipboardFilter, IReadOnlyList<ClipboardItem>> FilteredItemsByFilter { get; private set; }
        = DefaultBuckets();

    public IReadOnlyDictionary<ClipboardFilter, IReadOnlyList<ClipboardSourceAppOption>> SourceAppOptionsByFilter { get; private set; }
        = new Dictionary<ClipboardFilter, IReadOnlyList<ClipboardSourceAppOption>>();

    public string AppliedSearchText { get; private set; } = string.Empty;

    private static IReadOnlyDictionary<ClipboardFilter, IReadOnlyList<ClipboardItem>> DefaultBuckets() =>
        ClipboardFilterExtensions.DefaultDisplayOrder.ToDictionary(
            f => f, _ => (IReadOnlyList<ClipboardItem>)Array.Empty<ClipboardItem>());

    // ---- adding ------------------------------------------------------------

    /// <summary>Fresh text copied on this computer that is eligible for desktop sync.</summary>
    public event Action<string>? LocalTextCopied;
    public event Action<byte[]>? LocalImageCopied;
    public event Action<IReadOnlyList<string>>? LocalFilesCopied;

    /// <summary>Records a clipboard item and optionally publishes a fresh local copy.</summary>
    public void Add(ClipboardItem rawItem, bool publishLocalCopy = false) =>
        Add(rawItem, publishLocalCopy, refreshTop: publishLocalCopy);

    public void RecordHistoryCopy(ClipboardItem item)
    {
        if (_settings.CapturePaused) return;
        Add(RecreateWithTimestamp(item, DateTime.UtcNow, item.Id), publishLocalCopy: false, refreshTop: true, recordStatistic: false);
    }

    private void Add(ClipboardItem rawItem, bool publishLocalCopy, bool refreshTop, bool recordStatistic = true)
    {
        if (!_settings.CapturePhoneClipboard && rawItem.SourceApp?.IsPhoneClipboard == true)
        {
            return;
        }

        if (SensitiveContentFilter.ShouldExclude(rawItem.TextValue, rawItem.SourceApp, _settings.PrivacyFilteringEnabled))
        {
            return;
        }

        var shouldPublish = publishLocalCopy && rawItem.Source == ClipboardSource.Local && !rawItem.IsDeviceContent;

        // A recopy can change the id, but local metadata belongs to the content.
        var existing = Items.FirstOrDefault(i => i.Fingerprint == rawItem.Fingerprint);
        if (existing != null) rawItem.Note = existing.Note;
        var existingFavorite = existing?.IsFavorite ?? ReadStoredFavorite(rawItem.Fingerprint);
        if (existingFavorite is not null)
        {
            rawItem.IsFavorite = existingFavorite.Value;
        }

        // Fresh copies refresh the timestamp. Startup capture only refreshes changed metadata.
        if (Items.Count > 0 && Items[0].Fingerprint == rawItem.Fingerprint)
        {
            if (!refreshTop && !ShouldRefreshTopItem(Items[0], rawItem))
            {
                PublishLocalCopy();
                return;
            }
            // Refresh the existing top entry without recording statistics again.
            var refreshed = RecreateWithTimestamp(rawItem, DateTime.UtcNow, rawItem.Id);
            var result = PersistWithoutStatistic(refreshed);
            if (result == HistoryWriteResult.Trimmed)
            {
                Items.RemoveAt(0);
                UpdateFilteredItemsSync();
            }
            else
            {
                ReplaceTop(OptimizePersistedItem(refreshed, result));
            }
            PublishLocalCopy();
            return;
        }

        // Mac order: persist the ORIGINAL first, then keep the memory-optimized
        // copy in the list (full resolution lives in SQLite).
        var writeResult = recordStatistic ? Persist(rawItem) : PersistWithoutStatistic(rawItem);
        Items.RemoveAll(i => i.Fingerprint == rawItem.Fingerprint);
        if (writeResult != HistoryWriteResult.Trimmed)
        {
            Items.Insert(0, OptimizePersistedItem(rawItem, writeResult));
        }
        EnforceHistoryLimit();
        UpdateFilteredItemsSync();
        PublishLocalCopy();

        void PublishLocalCopy()
        {
            if (!shouldPublish)
            {
                return;
            }
            if (rawItem.TextValue is { } text)
            {
                LocalTextCopied?.Invoke(text);
            }
            else if (!rawItem.Content.PreviewOnly && rawItem.Content.ImageData is { } image)
            {
                LocalImageCopied?.Invoke(image);
            }
            else if (rawItem.FilePaths is { Count: > 0 } paths)
            {
                LocalFilesCopied?.Invoke(paths);
            }
        }
    }

    public void AddDesktopText(Guid id, string text, string deviceName, string? platform = null)
    {
        AddDesktopCopy(id, ClipboardContent.FromText(text), Fingerprint.ForText(text), deviceName, platform);
    }

    public void AddDesktopImage(Guid id, byte[] png, string deviceName, string? platform = null)
    {
        AddDesktopCopy(id, ClipboardContent.FromImage(png, null, png.LongLength, previewOnly: false),
            Fingerprint.ForImage(png), deviceName, platform);
    }

    public void AddDesktopFileOffer(Guid id, DesktopFileOffer offer, string deviceName, string? platform) =>
        AddDesktopCopy(id, ClipboardContent.FromFileOffer(offer), $"desktop-file:{id}", deviceName, platform);

    public ClipboardItem? CompleteDesktopFileOffer(Guid id, IReadOnlyList<string> paths)
    {
        var index = Items.FindIndex(item => item.Id == id);
        if (index < 0 || Items[index].Content.FileOffer is null) return null;
        var pending = Items[index];
        var completed = new ClipboardItem(id, pending.CreatedAt, ClipboardContent.FromFileRefs(paths),
            pending.Fingerprint, pending.Source, new ClipboardSourceApp("desktop", pending.DeviceName ?? ""),
            pending.IsFavorite, pending.DesktopPlatform, pending.Note);
        if (PersistWithoutStatistic(completed) != HistoryWriteResult.Stored) return null;
        Items[index] = completed;
        UpdateFilteredItemsSync();
        return completed;
    }

    private void AddDesktopCopy(Guid id, ClipboardContent content, string fingerprint, string deviceName, string? platform)
    {
        if (Items.Any(item => item.Id == id))
        {
            return;
        }
        Add(new ClipboardItem(id, DateTime.UtcNow, content, fingerprint,
            ClipboardSource.DesktopDevice, new ClipboardSourceApp("desktop", deviceName), desktopPlatform: platform),
            publishLocalCopy: false, refreshTop: true);
    }

    private static bool ShouldRefreshTopItem(ClipboardItem oldItem, ClipboardItem newItem) =>
        oldItem.Source != newItem.Source
        || oldItem.SourceApp != newItem.SourceApp
        || oldItem.DeviceName != newItem.DeviceName
        || oldItem.DesktopPlatform != newItem.DesktopPlatform
        || oldItem.Title != newItem.Title
        || oldItem.Subtitle != newItem.Subtitle
        || oldItem.IsFavorite != newItem.IsFavorite;

    private static ClipboardItem RecreateWithTimestamp(ClipboardItem item, DateTime utcNow, Guid id)
    {
        var replacement = new ClipboardItem(
            id, utcNow, item.Content, item.Fingerprint, item.Source,
            item.SourceApp ?? (item.DeviceName is null ? null : new ClipboardSourceApp("device", item.DeviceName)),
            item.IsFavorite, item.DesktopPlatform, item.Note);
        return replacement;
    }

    private bool? ReadStoredFavorite(string fingerprint)
    {
        try
        {
            return _database.FavoriteStateForFingerprint(fingerprint);
        }
        catch (SqliteException error)
        {
            Debug.WriteLine($"Clipboard favorite lookup failed: {error.SqliteErrorCode}");
            return null;
        }
    }

    private HistoryWriteResult Persist(ClipboardItem item)
    {
        var saved = PersistWithoutStatistic(item);
        try
        {
            _statistics.Record(item);
        }
        catch (SqliteException error)
        {
            Debug.WriteLine($"Clipboard statistics write failed: {error.SqliteErrorCode}");
            return saved;
        }
        StatisticsChanged?.Invoke();
        return saved;
    }

    private HistoryWriteResult PersistWithoutStatistic(ClipboardItem item)
    {
        try
        {
            return _database.Save(item, _settings.HistoryLimit) ? HistoryWriteResult.Stored : HistoryWriteResult.Trimmed;
        }
        catch (SqliteException error)
        {
            Debug.WriteLine($"Clipboard history write failed: {error.SqliteErrorCode}");
            return HistoryWriteResult.Failed;
        }
    }

    private ClipboardItem OptimizePersistedItem(ClipboardItem item, HistoryWriteResult result) =>
        result == HistoryWriteResult.Stored ? MemoryOptimizer?.Invoke(item) ?? item : item;

    // ---- list management ---------------------------------------------------

    private void ReplaceTop(ClipboardItem item)
    {
        Items[0] = item;
        UpdateFilteredItemsSync();
    }

    /// <summary>Favorites always survive; newest N non-favorites are kept (0 -> favorites only).</summary>
    private void ApplyHistoryLimit()
    {
        Items = ApplyingHistoryLimit(Items, _settings.HistoryLimit).ToList();
        try
        {
            _database.TrimToLimit(_settings.HistoryLimit);
        }
        catch (Exception)
        {
        }
        UpdateFilteredItemsSync();
    }

    public static IEnumerable<ClipboardItem> ApplyingHistoryLimit(IEnumerable<ClipboardItem> items, int limit)
    {
        var nonFavoriteCount = 0;
        foreach (var item in items)
        {
            if (item.IsFavorite)
            {
                yield return item;
            }
            else if (nonFavoriteCount < limit)
            {
                nonFavoriteCount += 1;
                yield return item;
            }
        }
    }

    private void EnforceHistoryLimit()
    {
        Items = ApplyingHistoryLimit(Items, _settings.HistoryLimit).ToList();
    }

    // ---- search/filter pipeline --------------------------------------------

    public void SetSearchQuery(string query)
    {
        AppliedSearchText = query.Trim();
        if (AppliedSearchText.Length == 0)
        {
            UpdateFilteredItemsSync();
            return;
        }
        var generation = Interlocked.Increment(ref _filterGeneration);
        var cts = new CancellationTokenSource();
        _filterGenerations[generation] = cts;
        var items = Items.ToList();
        var searchQuery = new SearchQuery(AppliedSearchText);

        Task.Run(() =>
        {
            try
            {
                var filtered = MakeFilteredItemsByFilter(items, searchQuery, cts.Token);
                var options = MakeSourceAppOptionsByFilter(filtered);
                if (generation != Volatile.Read(ref _filterGeneration))
                {
                    return; // stale result
                }
                FilteredItemsByFilter = filtered;
                SourceAppOptionsByFilter = options;
                ItemsChanged?.Invoke();
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                _filterGenerations.TryRemove(generation, out _);
                cts.Dispose();
            }
        }, cts.Token);
    }

    private static Dictionary<ClipboardFilter, IReadOnlyList<ClipboardItem>> MakeFilteredItemsByFilter(
        IReadOnlyList<ClipboardItem> items, SearchQuery query, CancellationToken token)
    {
        var buckets = new Dictionary<ClipboardFilter, List<ClipboardItem>>();
        foreach (var filter in ClipboardFilterExtensions.DefaultDisplayOrder)
        {
            buckets[filter] = new List<ClipboardItem>();
        }
        var search = !query.IsEmpty;
        foreach (var item in items)
        {
            token.ThrowIfCancellationRequested();
            if (search && !query.Matches(item)) continue;
            // A local file may live on a slow network volume. Stat each path once per pass.
            var kinds = item.IsFileCollection && item.Content.FileOffer is null ? item.FileSystemKinds : null;
            foreach (var filter in ClipboardFilterExtensions.DefaultDisplayOrder)
            {
                var matches = filter switch
                {
                    ClipboardFilter.File when kinds != null => kinds.Contains(FileSystemItemKind.File),
                    ClipboardFilter.Folder when kinds != null => kinds.Contains(FileSystemItemKind.Folder),
                    _ => filter.Matches(item),
                };
                if (matches)
                {
                    buckets[filter].Add(item);
                }
            }
        }
        return buckets.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<ClipboardItem>)kv.Value);
    }

    private static IReadOnlyDictionary<ClipboardFilter, IReadOnlyList<ClipboardSourceAppOption>> MakeSourceAppOptionsByFilter(
        IReadOnlyDictionary<ClipboardFilter, IReadOnlyList<ClipboardItem>> buckets)
    {
        var result = new Dictionary<ClipboardFilter, IReadOnlyList<ClipboardSourceAppOption>>();
        foreach (var (filter, items) in buckets)
        {
            var options = items
                .Where(i => !i.IsDeviceContent && i.SourceApp is not null)
                .Select(i => i.SourceApp!)
                .GroupBy(app => app.ProcessId, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.FirstOrDefault(app => app.ExecutablePath is not null) ?? group.First())
                .OrderBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(app => new ClipboardSourceAppOption(app.ProcessId, app.Name, app.ExecutablePath))
                .ToList();
            result[filter] = options;
        }
        return result;
    }

    private void UpdateFilteredItemsSync()
    {
        Interlocked.Increment(ref _filterGeneration);
        var query = new SearchQuery(AppliedSearchText);
        var filtered = MakeFilteredItemsByFilter(Items, query, CancellationToken.None);
        FilteredItemsByFilter = filtered;
        SourceAppOptionsByFilter = MakeSourceAppOptionsByFilter(filtered);
        ItemsChanged?.Invoke();
    }

    // ---- full-resolution restore --------------------------------------------

    /// <summary>Preview-only image items reload the full image from the database for copy-back.</summary>
    public ClipboardItem RestoreFullResolutionItem(ClipboardItem item)
    {
        if (item.Content.Kind == ClipboardContentKind.Image && item.Content.PreviewOnly)
        {
            try
            {
                var full = _database.LoadItem(item.Id);
                if (full is not null)
                {
                    return full;
                }
            }
            catch (Exception)
            {
            }
        }
        return item;
    }

    public enum NoteResult { Saved, Missing, Changed, Failed }

    public ClipboardItem? FindByContent(string fingerprint) =>
        Items.FirstOrDefault(i => i.Fingerprint == fingerprint);

    public NoteResult UpdateNote(string fingerprint, string original, string draft)
    {
        var item = FindByContent(fingerprint);
        if (item is null) return NoteResult.Missing;
        var note = draft.Replace("\0", "").Trim();
        if (item.Note == note) return NoteResult.Saved;
        if (item.Note != original) return NoteResult.Changed;
        try
        {
            if (!_database.SetNote(item.Id, original, note)) return NoteResult.Failed;
        }
        catch (SqliteException error)
        {
            Debug.WriteLine($"Clipboard note update failed: {error.SqliteErrorCode}");
            return NoteResult.Failed;
        }
        item.Note = note;
        UpdateFilteredItemsSync();
        return NoteResult.Saved;
    }

    // ---- favorites -----------------------------------------------------------

    public bool IsFavorite(ClipboardItem item) =>
        Items.FirstOrDefault(candidate => candidate.Id == item.Id)?.IsFavorite ?? item.IsFavorite;

    public void SetFavorite(ClipboardItem item, bool favorite)
    {
        var visibleItem = Items.FirstOrDefault(candidate => candidate.Id == item.Id);
        if (visibleItem is null)
        {
            return;
        }
        try
        {
            if (!_database.SetFavorite(item.Id, favorite))
            {
                return;
            }
        }
        catch (Exception)
        {
            return;
        }
        visibleItem.IsFavorite = item.IsFavorite = favorite;
        if (!favorite)
        {
            try
            {
                _database.TrimToLimit(_settings.HistoryLimit);
            }
            catch (Exception)
            {
            }
        }
        Items = ApplyingHistoryLimit(Items, _settings.HistoryLimit).ToList();
        UpdateFilteredItemsSync();
    }

    public bool SetFavorites(IReadOnlyCollection<Guid> ids, bool favorite)
    {
        try
        {
            // Mac: trimming happens only when UN-favoriting.
            if (!ClipboardDatabase.SetFavorites(_database.DatabasePath, ids, favorite,
                    favorite ? null : _settings.HistoryLimit))
            {
                return false;
            }
        }
        catch (SqliteException error)
        {
            Debug.WriteLine($"Clipboard favorites write failed: {error.SqliteErrorCode}");
            return false;
        }
        foreach (var item in Items)
        {
            if (ids.Contains(item.Id))
            {
                item.IsFavorite = favorite;
            }
        }
        Items = ApplyingHistoryLimit(Items, _settings.HistoryLimit).ToList();
        UpdateFilteredItemsSync();
        return true;
    }

    // ---- deletion -------------------------------------------------------------

    public bool DeleteItem(ClipboardItem item) => DeleteItems([item.Id]);

    private ClipboardDatabase.DeletedBatch? _deletedBatch;
    private List<ClipboardItem> _removed = [];
    private long _undoDeadline;
    public int UndoCount => Environment.TickCount64 < _undoDeadline ? _removed.Count : 0;
    public event Action? UndoChanged;

    public bool DeleteItems(IReadOnlyCollection<Guid> ids)
    {
        var keys = ids.ToHashSet();
        var removed = Items.Where(item => keys.Contains(item.Id)).ToList();
        if (removed.Count == 0) return true;
        try
        {
            var batch = _database.DeleteWithUndo(keys);
            _deletedBatch?.Dispose();
            _deletedBatch = batch;
            _removed = removed;
            _undoDeadline = Environment.TickCount64 + 5000;
            _ = ExpireUndoAsync(batch);
        }
        catch (SqliteException error)
        {
            Debug.WriteLine($"Clipboard history delete failed: {error.SqliteErrorCode}");
            return false;
        }
        Items.RemoveAll(i => keys.Contains(i.Id));
        UpdateFilteredItemsSync();
        UndoChanged?.Invoke();
        return true;
    }

    private async Task ExpireUndoAsync(ClipboardDatabase.DeletedBatch batch)
    {
        await Task.Delay(TimeSpan.FromSeconds(5));
        if (ReferenceEquals(_deletedBatch, batch)) DiscardUndo();
    }

    public void DiscardUndo()
    {
        _deletedBatch?.Dispose();
        _deletedBatch = null;
        _removed = [];
        _undoDeadline = 0;
        UndoChanged?.Invoke();
    }

    public bool UndoDelete()
    {
        if (_deletedBatch is null || UndoCount == 0) return false;
        try { _deletedBatch.Restore(_settings.HistoryLimit); }
        catch (SqliteException) { return false; }
        var ids = Items.Select(i => i.Id).ToHashSet();
        var fingerprints = Items.Select(i => i.Fingerprint).ToHashSet();
        Items.AddRange(_removed.Where(i => ids.Add(i.Id) && fingerprints.Add(i.Fingerprint)));
        Items = ApplyingHistoryLimit(Items.OrderByDescending(i => i.CreatedAt), _settings.HistoryLimit).ToList();
        DiscardUndo();
        UpdateFilteredItemsSync();
        return true;
    }

    public int? DeleteAllItemsOnDay(DateTime localDay)
    {
        var fromUtc = DateTime.SpecifyKind(localDay.Date, DateTimeKind.Local).ToUniversalTime();
        var toUtc = DateTime.SpecifyKind(localDay.Date.AddDays(1), DateTimeKind.Local).ToUniversalTime();
        // Mac deletes exactly the VISIBLE day's items by id; rows beyond the
        // history limit must survive.
        var ids = Items
            .Where(i => i.CreatedAt >= fromUtc && i.CreatedAt < toUtc)
            .Select(i => i.Id)
            .ToList();
        return DeleteItems(ids) ? ids.Count : null;
    }

}

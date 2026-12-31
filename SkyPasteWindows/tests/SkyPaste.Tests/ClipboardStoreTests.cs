using Microsoft.Data.Sqlite;
using SkyPaste.Core.Core;
using SkyPaste.Core.Data;
using SkyPaste.Core.Models;
using SkyPaste.Core.Services;
using Xunit;

namespace SkyPaste.Tests;

public class ClipboardStoreTests : IDisposable
{
    private readonly DatabaseFixture _fixture = new();

    private (ClipboardStore Store, AppSettingsService Settings) MakeStore(int historyLimit = 5)
    {
        var settings = new AppSettingsService(_fixture.Directory);
        settings.HistoryLimit = historyLimit;
        var store = new ClipboardStore(
            new ClipboardDatabase(_fixture.HistoryPath),
            new StatisticsDatabase(_fixture.StatisticsPath),
            settings);
        return (store, settings);
    }

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public void NoteFollowsRecopiesAndIsSearchableWithoutChangingClipboardContent()
    {
        var (store, _) = MakeStore();
        var item = TestItems.Text("the original");
        store.Add(item);
        int published = 0, statistics = 0;
        store.LocalTextCopied += _ => published++;
        store.StatisticsChanged += () => statistics++;
        const string saved = "project Atlas\n第二行";
        var fp = item.Fingerprint;
        Assert.Equal(ClipboardStore.NoteResult.Saved, store.UpdateNote(fp, "", "  project At\0las\n第二行  "));
        Assert.Equal("the original", item.TextValue);
        Assert.Equal(0, published);
        Assert.Equal(0, statistics);
        Assert.Equal("project Atlas 第二行", item.NoteSummary);
        Assert.True(new SearchQuery("atlas").Matches(item));
        store.Add(TestItems.Text("another"));
        store.Add(TestItems.Text("the original"));
        Assert.NotEqual(item.Id, store.Items[0].Id);
        Assert.Equal(saved, store.Items[0].Note);
        var (reopened, _) = MakeStore();
        Assert.Equal(saved, reopened.Items[0].Note);
        Assert.Equal(ClipboardStore.NoteResult.Changed, reopened.UpdateNote(fp, "", "stale"));
        Assert.Equal(ClipboardStore.NoteResult.Saved, reopened.UpdateNote(fp, saved, "new note"));
        Assert.False(new SearchQuery("atlas").Matches(reopened.Items[0]));
        Assert.Equal(ClipboardStore.NoteResult.Saved, reopened.UpdateNote(fp, "new note", ""));
        Assert.Empty(MakeStore().Store.Items[0].Note);
    }

    [Fact]
    public void NoteSurvivesImageUndoAndFileReceipt()
    {
        var (store, _) = MakeStore();
        var image = TestItems.Image([4, 5, 6]);
        store.Add(image);
        Assert.Equal(ClipboardStore.NoteResult.Saved, store.UpdateNote(image.Fingerprint, "", "sketch"));
        Assert.True(store.DeleteItem(image));
        Assert.Equal(ClipboardStore.NoteResult.Missing, store.UpdateNote(image.Fingerprint, "sketch", "gone"));
        Assert.True(store.UndoDelete());
        var id = Guid.NewGuid();
        store.AddDesktopFileOffer(id, new("key", [new("memo.txt", false, 3)]), "Studio", "mac");
        Assert.Equal(ClipboardStore.NoteResult.Saved, store.UpdateNote(store.Items[0].Fingerprint, "", "review"));
        Assert.Equal("review", store.CompleteDesktopFileOffer(id, [@"C:\memo.txt"])!.Note);
        var (reopened, _) = MakeStore();
        Assert.Equal("review", reopened.Items.Single(i => i.Id == id).Note);
        Assert.Equal("sketch", reopened.Items.Single(i => i.IsImage).Note);
    }

    [Fact]
    public void NotesAreLocalForFilesAndFoldersAndDoNotChangeTheTransferPaths()
    {
        var (store, _) = MakeStore();
        string[] paths = [Path.Combine(_fixture.Directory, "picture.png"), _fixture.Directory];
        var item = new ClipboardItem(Guid.NewGuid(), DateTime.UtcNow, ClipboardContent.FromFileRefs(paths),
            Fingerprint.ForFiles(paths), ClipboardSource.Local, null);
        store.Add(item);
        var published = 0;
        store.LocalFilesCopied += _ => published++;
        Assert.Equal(ClipboardStore.NoteResult.Saved, store.UpdateNote(item.Fingerprint, "", "整理资料"));
        store.RecordHistoryCopy(item);
        Assert.Equal(0, published);
        var reopened = MakeStore().Store.Items.Single();
        Assert.Equal(paths, reopened.FilePaths);
        Assert.Equal("整理资料", reopened.Note);
        Assert.True(new SearchQuery("资料").Matches(reopened));
    }

    [Fact]
    public void OldHistoryGetsAnEmptyNoteWithoutLosingRows()
    {
        var db = new ClipboardDatabase(_fixture.HistoryPath);
        var item = TestItems.Text("legacy");
        db.Save(item, 5);
        using (var conn = new SqliteConnection($"Data Source={_fixture.HistoryPath};Pooling=false"))
        {
            conn.Open();
            using var command = conn.CreateCommand();
            command.CommandText = "ALTER TABLE clipboard_items DROP COLUMN note";
            command.ExecuteNonQuery();
        }
        var (store, _) = MakeStore();
        Assert.Empty(Assert.Single(store.Items).Note);
        Assert.Equal(ClipboardStore.NoteResult.Saved, store.UpdateNote(item.Fingerprint, "", "migrated"));
        Assert.Equal("migrated", MakeStore().Store.Items.Single().Note);
    }

    [Fact]
    public void UndoBatchRestoresOriginalBytesAndDoesNotOverwriteANewerCopy()
    {
        var (store, _) = MakeStore();
        var image = TestItems.Image([1, 2, 3, 4]);
        var original = TestItems.Text("copy again");
        store.Add(image);
        store.SetFavorite(image, true);
        store.Add(original);
        Assert.True(store.DeleteItems([original.Id, image.Id]));
        Assert.Equal(2, store.UndoCount);
        var disk = new ClipboardDatabase(_fixture.HistoryPath);
        Assert.Null(disk.LoadItem(image.Id));
        var newer = TestItems.Text("copy again");
        store.Add(newer);
        Assert.True(store.UndoDelete());
        Assert.False(store.UndoDelete());
        Assert.Equal(new[] { newer.Id, image.Id }, store.Items.Select(i => i.Id));
        Assert.True(disk.LoadItem(image.Id)!.IsFavorite);
        Assert.Equal(image.Content.ImageData, disk.LoadItem(image.Id)!.Content.ImageData);
        Assert.Null(disk.LoadItem(original.Id));
        Assert.NotNull(disk.LoadItem(newer.Id));
    }

    [Fact]
    public async Task ExpiredUndoDoesNotRestoreHistory()
    {
        var (store, _) = MakeStore();
        var item = TestItems.Text("expire");
        store.Add(item);
        Assert.True(store.DeleteItem(item));
        await Task.Delay(5200);
        Assert.Equal(0, store.UndoCount);
        Assert.False(store.UndoDelete());
        Assert.Empty(store.Items);
        Assert.Null(new ClipboardDatabase(_fixture.HistoryPath).LoadItem(item.Id));
    }

    [Fact]
    public void OnlyLastBatchIsUndoable()
    {
        var (store, _) = MakeStore();
        var first = TestItems.Text("first");
        var second = TestItems.Text("second");
        store.Add(first);
        store.Add(second);
        store.DeleteItem(first);
        store.DeleteItem(second);
        Assert.True(store.UndoDelete());
        Assert.Equal(second.Id, Assert.Single(store.Items).Id);
        Assert.False(store.UndoDelete());
    }

    [Fact]
    public void PausedHistoryDoesNotRecordManualExportsButAcceptsDesktopSync()
    {
        var (store, settings) = MakeStore();
        settings.CapturePaused = true;
        store.RecordHistoryCopy(TestItems.Image([1, 2, 3]));
        Assert.Empty(store.Items);
        store.AddDesktopText(Guid.NewGuid(), "remote", "Studio", "mac");
        Assert.Equal("remote", Assert.Single(store.Items).TextValue);
    }

    [Fact]
    public void PauseSettingPersistsAndDefaultsToMonitoring()
    {
        var settings = new AppSettingsService(_fixture.Directory);
        Assert.False(settings.CapturePaused);
        settings.CapturePaused = true;
        Assert.True(new AppSettingsService(_fixture.Directory).CapturePaused);
    }

    [Fact]
    public void CacheCleanupProtectsOtherFilesRecentExportsAndFolders()
    {
        var root = Path.Combine(_fixture.Directory, "test-cache");
        Directory.CreateDirectory(root);
        string Write(string name, int hours)
        {
            var path = Path.Combine(root, name);
            File.WriteAllBytes(path, [1, 2, 3]);
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(-hours));
            return path;
        }
        var old = Write($"clip-{Guid.NewGuid():N}.png", 2);
        var recent = Write($"clip-{Guid.NewGuid():N}.png", 0);
        var unknown = Write("keep.png", 3);
        var folder = Directory.CreateDirectory(Path.Combine(root, $"clip-{Guid.NewGuid():N}.png"));
        var before = LibraryStorage.Inspect(_fixture.HistoryPath, _fixture.StatisticsPath, root);
        Assert.Equal(6, before.Cache);
        Assert.Equal(3, before.Reclaimable);
        var after = LibraryStorage.Inspect(_fixture.HistoryPath, _fixture.StatisticsPath, root, true);
        Assert.Equal(3, after.Cache);
        Assert.Equal(0, after.Reclaimable);
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(recent) && File.Exists(unknown) && folder.Exists);
    }

    [Fact]
    public void SearchCombinesAppNamePhraseExclusionsAndDateRange()
    {
        var item = TestItems.Text("Annual work plan", DateTime.UtcNow.AddDays(-6), true,
            app: new ClipboardSourceApp("editor.exe", "Studio Editor", null));
        Assert.True(new SearchQuery("fav date:7d app:\"Studio Editor\" \"work plan\" exclude:draft").Matches(item));
        Assert.False(new SearchQuery("today app:editor").Matches(item));
        Assert.False(new SearchQuery("app:browser").Matches(item));
        Assert.False(new SearchQuery("\"annual plan\"").Matches(item));
        Assert.False(new SearchQuery("app:editor exclude:\"work plan\"").Matches(item));
        Assert.True(new SearchQuery("app:editor\tfav").Matches(item));
    }

    [Fact]
    public void RepeatRemoteCopyPreservesFavoriteAndRefreshesDeviceWithoutEcho()
    {
        var (store, _) = MakeStore();
        store.AddDesktopText(Guid.NewGuid(), "A", "One", "windows");
        store.SetFavorite(store.Items[0], true);
        store.AddDesktopText(Guid.NewGuid(), "B", "One", "windows");
        store.LocalTextCopied += _ => throw new InvalidOperationException("Echo");
        var id = Guid.NewGuid();
        store.AddDesktopText(id, "A", "Two", "mac");
        store.AddDesktopText(id, "A", "Ignored", "mac");
        Assert.Equal(2, store.Items.Count);
        Assert.Equal("Two", store.Items[0].DeviceName);
        Assert.True(store.Items[0].IsFavorite);
        Assert.Equal("Mac", store.Items[0].DesktopPlatformLabel);
    }

    [Fact]
    public void CleanupRetainsInternalDownloadsAndUnfinishedJobs()
    {
        var (store, _) = MakeStore();
        using var sync = new DesktopClipboardSync(_fixture.Directory, new SynchronizationContext());
        var center = new TransferCenter(sync, store, _fixture.Directory);
        TransferJob Register()
        {
            store.AddDesktopFileOffer(Guid.NewGuid(), new("key", [new("test.txt", false, 3)]), "Peer", "mac");
            return center.Register(store.Items[0]);
        }
        var pending = Register();
        var expired = Register();
        expired.Record = expired.Record with { Date = DateTime.UtcNow.AddDays(-2) };
        var kept = Register();
        kept.Phase = TransferPhase.Complete;
        kept.Record = kept.Record with { Paths = [Path.Combine(_fixture.Directory, "received-files", "id", "test.txt")] };
        var exported = Register();
        var path = Path.Combine(_fixture.Directory, "test.txt");
        File.WriteAllText(path, "abc");
        exported.Phase = TransferPhase.Complete;
        exported.Record = exported.Record with { Paths = [path] };
        center.ClearRecords(center.Jobs.ToArray());
        center.Flush();
        Assert.Contains(pending, center.Jobs);
        Assert.Contains(kept, center.Jobs);
        Assert.DoesNotContain(expired, center.Jobs);
        Assert.DoesNotContain(exported, center.Jobs);
        Assert.Equal("abc", File.ReadAllText(path));
    }

    [Fact]
    public void PausedTransferCanBeCancelledAfterRestartWithoutReappearing()
    {
        var (store, _) = MakeStore();
        using var sync = new DesktopClipboardSync(_fixture.Directory, new SynchronizationContext());
        store.AddDesktopFileOffer(Guid.NewGuid(), new("key", [new("demo.txt", false, 10)]), "Studio", "mac");
        TransferCenter Load() => new(sync, store, _fixture.Directory);
        var center = Load();
        var job = Assert.Single(center.Jobs);
        Assert.False(center.CanReceive(job));
        Assert.Equal("transfer.disabled", center.StatusKey(job));
        center.Stop(job, true);
        center.Flush();
        var restored = Load();
        job = Assert.Single(restored.Jobs);
        Assert.Equal(TransferPhase.Paused, job.Phase);
        restored.Stop(job, false);
        restored.Flush();
        Assert.Equal(TransferPhase.Pending, Assert.Single(Load().Jobs).Phase);
    }

    [Fact]
    public void SavedPhoneClipboardItemsUseDeviceFilterInsteadOfAnAppOption()
    {
        var (store, _) = MakeStore();
        var phoneSource = new ClipboardSourceApp("crossdeviceservice.exe", "CrossDeviceService",
            @"C:\Program Files\WindowsApps\MicrosoftWindows.CrossDevice_1.26101.77.0_x64__cw5n1h2txyewy\CrossDeviceService.exe");
        var phoneItem = TestItems.Text("copied on phone", app: phoneSource);
        var localItem = TestItems.Text("copied on PC", app: new ClipboardSourceApp("notepad.exe", "Notepad"));
        var lanItem = TestItems.Text("received over LAN", source: ClipboardSource.LanDevice);
        store.Add(phoneItem);
        store.Add(localItem);
        new ClipboardDatabase(_fixture.HistoryPath).Save(lanItem, maxItems: 5);

        var (reloaded, _) = MakeStore();
        var items = reloaded.FilteredItemsByFilter[ClipboardFilter.All];
        var deviceItems = items.Where(ClipboardSourceSelection.Device.Matches).Select(item => item.Id).ToHashSet();
        Assert.True(deviceItems.SetEquals(new[] { phoneItem.Id, lanItem.Id }));
        Assert.Equal("notepad.exe", Assert.Single(reloaded.SourceAppOptionsByFilter[ClipboardFilter.All]).ProcessId);
        var savedPhoneItem = Assert.Single(items, item => item.Id == phoneItem.Id);
        Assert.True(new SearchQuery("source:phone").Matches(savedPhoneItem));
        Assert.False(new SearchQuery("source:local").Matches(savedPhoneItem));
        Assert.False(ClipboardSourceSelection.ForApp(phoneSource.ProcessId).Matches(savedPhoneItem));
    }

    [Fact]
    public void PhoneCaptureToggleOnlyControlsNewPhoneItems()
    {
        var (store, settings) = MakeStore();
        var phoneSource = new ClipboardSourceApp("crossdeviceservice.exe", "CrossDeviceService",
            @"C:\Program Files\WindowsApps\MicrosoftWindows.CrossDevice_1.26101.77.0_x64__cw5n1h2txyewy\CrossDeviceService.exe");
        var savedPhoneItem = TestItems.Text("received before turning off", app: phoneSource);
        store.Add(savedPhoneItem);

        settings.CapturePhoneClipboard = false;
        var phoneText = TestItems.Text("new phone text", app: phoneSource);
        var image = ClipboardContent.FromImage([1, 2, 3], "phone.png", 3, previewOnly: false);
        var phoneImage = new ClipboardItem(Guid.NewGuid(), DateTime.UtcNow, image, Fingerprint.For(image),
            ClipboardSource.Local, phoneSource);
        var localItem = TestItems.Text("copied in a Windows app");
        store.Add(phoneText);
        store.Add(phoneImage);
        store.Add(localItem);

        var (reopened, _) = MakeStore();
        Assert.Equal(new[] { localItem.Id, savedPhoneItem.Id }, reopened.Items.Select(item => item.Id));

        settings.CapturePhoneClipboard = true;
        store.Add(phoneText);
        store.Add(phoneImage);
        Assert.Contains(store.Items, item => item.Id == phoneText.Id);
        Assert.Contains(store.Items, item => item.Id == phoneImage.Id);
    }

    [Fact]
    public void DesktopSyncOnlyPublishesFreshLocalTextAndKeepsIncomingAttribution()
    {
        var (store, settings) = MakeStore();
        var outgoing = new List<string>();
        store.LocalTextCopied += outgoing.Add;
        settings.PrivacyFilteringEnabled = true;

        store.Add(TestItems.Text("existing Windows clipboard"));
        store.Add(TestItems.Text("a new copy"), publishLocalCopy: true);
        store.Add(TestItems.Text("4111 1111 1111 1111"), publishLocalCopy: true);
        var phone = new ClipboardSourceApp("crossdeviceservice.exe", "CrossDeviceService",
            @"C:\Program Files\WindowsApps\MicrosoftWindows.CrossDevice_1.26101.77.0_x64__cw5n1h2txyewy\CrossDeviceService.exe");
        store.Add(TestItems.Text("from mobile device", app: phone), publishLocalCopy: true);
        var id = Guid.NewGuid();
        store.AddDesktopText(id, "from another computer", "My Mac", platform: "mac");
        store.AddDesktopText(id, "from another computer", "My Mac", platform: "mac");

        Assert.Equal("a new copy", Assert.Single(outgoing));
        var (reopened, _) = MakeStore();
        var incoming = Assert.Single(reopened.Items, item => item.Source == ClipboardSource.DesktopDevice);
        Assert.Equal(id, incoming.Id);
        Assert.Equal("My Mac", incoming.DeviceName);
        Assert.Equal("Mac", incoming.DesktopPlatformLabel);
        Assert.True(ClipboardSourceSelection.Desktop.Matches(incoming));
        Assert.False(ClipboardSourceSelection.Device.Matches(incoming));
    }

    [Theory]
    [InlineData("mac", "Mac")]
    [InlineData("windows", "Windows")]
    [InlineData("other", null)]
    [InlineData(null, null)]
    public void DesktopPlatformSurvivesReloadWithoutGuessingUnknownPlatforms(string? platform, string? label)
    {
        var (store, _) = MakeStore();
        store.AddDesktopText(Guid.NewGuid(), "Copy from desktop", "Another computer", platform);

        var (reopened, _) = MakeStore();
        Assert.Equal(label, Assert.Single(reopened.Items).DesktopPlatformLabel);
    }

    [Fact]
    public void DesktopImagesKeepOriginalBytesAndOnlyPublishFreshLocalCopies()
    {
        var (store, _) = MakeStore();
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAFElEQVR4nGP4z8DwHwhB4D8INAAAP1MIeVB6J+0AAAAASUVORK5CYII=");
        var localImage = ClipboardContent.FromImage(png, null, png.Length, previewOnly: false);
        var outgoing = new List<byte[]>();
        store.LocalImageCopied += outgoing.Add;

        var desktopId = Guid.NewGuid();
        store.AddDesktopImage(desktopId, png, "My Mac", "mac");
        Assert.Empty(outgoing);

        var (reopened, _) = MakeStore();
        var incoming = Assert.Single(reopened.Items);
        Assert.Equal(desktopId, incoming.Id);
        Assert.Equal("Mac", incoming.DesktopPlatformLabel);
        Assert.Equal(png, reopened.RestoreFullResolutionItem(incoming).Content.ImageData);

        var item = new ClipboardItem(Guid.NewGuid(), DateTime.UtcNow, localImage, Fingerprint.For(localImage),
            ClipboardSource.Local, null);
        store.Add(item);
        Assert.Empty(outgoing);
        store.Add(item, publishLocalCopy: true);
        Assert.Equal(png, Assert.Single(outgoing));
    }

    [Fact]
    public void FileOfferSurvivesReloadAndBecomesLocalPathsAfterReceive()
    {
        var id = Guid.NewGuid();
        var (store, _) = MakeStore();
        store.AddDesktopFileOffer(id, new DesktopFileOffer("peer", [new DesktopFileEntry("example.txt", false, 5)]),
            "My Mac", "mac");
        var (reopened, _) = MakeStore();
        var pending = Assert.Single(reopened.Items);
        Assert.Equal("example.txt", pending.Title);
        Assert.Null(pending.FilePaths);

        var path = Path.Combine(_fixture.Directory, "example.txt");
        File.WriteAllText(path, "hello");
        Assert.NotNull(reopened.CompleteDesktopFileOffer(id, [path]));
        var (completedStore, _) = MakeStore();
        var completed = Assert.Single(completedStore.Items);
        Assert.Equal(id, completed.Id);
        Assert.Equal(path, Assert.Single(completed.FilePaths!));
        Assert.Null(completed.Content.FileOffer);
    }

    [Fact]
    public void FailedDeleteLeavesHistoryVisibleAndOnDisk()
    {
        var (store, _) = MakeStore();
        var item = TestItems.Text("keep me");
        store.Add(item);
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = _fixture.HistoryPath,
            Pooling = false,
        }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TRIGGER reject_deletion BEFORE DELETE ON clipboard_items
            BEGIN
                SELECT RAISE(ABORT, 'simulated delete failure');
            END
            """;
        command.ExecuteNonQuery();

        Assert.False(store.DeleteItem(item));
        Assert.False(store.DeleteItems([item.Id]));
        Assert.Null(store.DeleteAllItemsOnDay(item.CreatedAt.ToLocalTime().Date));
        Assert.Equal(item.Id, Assert.Single(store.Items).Id);
        Assert.NotNull(new ClipboardDatabase(_fixture.HistoryPath).LoadItem(item.Id));
    }

    [Fact]
    public void AddInsertsAtHeadAndDedupes()
    {
        var (store, _) = MakeStore();
        store.Add(TestItems.Text("first"));
        store.Add(TestItems.Text("second"));
        Assert.Equal(2, store.Items.Count);
        Assert.Equal("second", store.Items[0].TextValue);

        // Re-add identical content while it is already on top -> unchanged.
        store.Add(TestItems.Text("second"));
        Assert.Equal(2, store.Items.Count);
        Assert.Equal("second", store.Items[0].TextValue);
    }

    [Fact]
    public void ReCopiedContentBumpsToTop()
    {
        var (store, _) = MakeStore();
        store.Add(TestItems.Text("older", DateTime.UtcNow.AddMinutes(-2)));
        store.Add(TestItems.Text("newer", DateTime.UtcNow.AddMinutes(-1)));
        store.Add(TestItems.Text("older", DateTime.UtcNow));
        Assert.Equal(2, store.Items.Count);
        Assert.Equal("older", store.Items[0].TextValue);
    }

    [Fact]
    public void CopyingFromHistoryMovesTheExistingItemToTopAndPersistsItsTime()
    {
        var (store, _) = MakeStore();
        var older = TestItems.Text("older", DateTime.UtcNow.AddDays(-1));
        store.Add(older);
        store.Add(TestItems.Text("latest"));
        store.RecordHistoryCopy(older);

        var (reopened, _) = MakeStore();
        Assert.Equal(older.Id, reopened.Items[0].Id);
        Assert.True(reopened.Items[0].CreatedAt > older.CreatedAt);
        Assert.Equal(2, reopened.Items.Count);
    }

    [Fact]
    public void RecopyingTheTopItemRefreshesItsTime()
    {
        var (store, _) = MakeStore();
        var older = TestItems.Text("repeat", DateTime.UtcNow.AddDays(-1));
        store.Add(older);
        store.Add(TestItems.Text("repeat"), publishLocalCopy: true);
        Assert.True(Assert.Single(store.Items).CreatedAt > older.CreatedAt);
    }

    [Fact]
    public void ReCopyFromAnotherAppRefreshesTheSourceOnce()
    {
        var (store, _) = MakeStore();
        var listChanges = 0;
        var statisticsChanges = 0;
        store.ItemsChanged += () => listChanges++;
        store.StatisticsChanged += () => statisticsChanges++;

        store.Add(TestItems.Text("same text", app: new ClipboardSourceApp("first.exe", "First")));
        var latestApp = new ClipboardSourceApp("second.exe", "Second");
        store.Add(TestItems.Text("same text", app: latestApp));

        Assert.Equal(latestApp, Assert.Single(store.Items).SourceApp);
        var database = new ClipboardDatabase(_fixture.HistoryPath);
        Assert.Equal(latestApp, Assert.Single(database.LoadVisibleItems(20)).SourceApp);
        Assert.Equal(2, listChanges);
        Assert.Equal(1, statisticsChanges);
    }

    [Fact]
    public void ReopenedImageHistoryKeepsPreviewsAndRestoresOriginalsOnDemand()
    {
        var (store, settings) = MakeStore();
        var original = new byte[] { 1, 2, 3, 4 };
        var preview = new byte[] { 5, 6 };
        store.Add(TestItems.Image(original));

        var reopened = new ClipboardStore(
            new ClipboardDatabase(_fixture.HistoryPath),
            new StatisticsDatabase(_fixture.StatisticsPath),
            settings,
            item => new ClipboardItem(item.Id, item.CreatedAt, item.Content.WithPreviewOnly(preview),
                item.Fingerprint, item.Source, item.SourceApp, item.IsFavorite));

        var listed = Assert.Single(reopened.Items);
        Assert.True(listed.Content.PreviewOnly);
        Assert.Equal(preview, listed.Content.ImageData);
        Assert.Equal(original, reopened.RestoreFullResolutionItem(listed).Content.ImageData);
    }

    [Fact]
    public void FavoriteStateInheritedOnRecopy()
    {
        var (store, _) = MakeStore();
        store.Add(TestItems.Text("pinned"));
        store.SetFavorite(store.Items[0], true);
        Assert.True(store.Items[0].IsFavorite);

        // Simulate an app restart over the same database: the row keeps is_favorite.
        var reopenedStore = new ClipboardStore(
            new ClipboardDatabase(_fixture.HistoryPath),
            new StatisticsDatabase(_fixture.StatisticsPath),
            new AppSettingsService(_fixture.Directory));
        Assert.Contains(reopenedStore.Items, i => i.IsFavorite);

        // Re-copying the same text inherits the favorite state.
        reopenedStore.Add(TestItems.Text("pinned"));
        Assert.True(reopenedStore.Items[0].IsFavorite);
    }

    [Fact]
    public void FavoriteFromSeparatePreviewUpdatesVisibleItemAndFavoriteFilter()
    {
        var (store, _) = MakeStore();
        store.Add(TestItems.Text("favorite from preview"));
        var item = Assert.Single(store.Items);
        var preview = new ClipboardItem(item.Id, item.CreatedAt, item.Content, item.Fingerprint,
            item.Source, item.SourceApp, item.IsFavorite);

        store.SetFavorite(preview, true);
        Assert.True(item.IsFavorite);
        Assert.True(preview.IsFavorite);
        Assert.Same(item, Assert.Single(store.FilteredItemsByFilter[ClipboardFilter.Favorites]));

        store.SetFavorite(preview, false);
        Assert.False(item.IsFavorite);
        Assert.Empty(store.FilteredItemsByFilter[ClipboardFilter.Favorites]);
    }

    [Fact]
    public void HistoryLimitKeepsFavorites()
    {
        var (store, settings) = MakeStore(historyLimit: 40);
        var favorite = TestItems.Text("pinned", DateTime.UtcNow.AddDays(-1));
        store.Add(favorite);
        store.SetFavorite(favorite, true);
        for (var i = 0; i < 42; i++)
        {
            store.Add(TestItems.Text($"item {i}", DateTime.UtcNow.AddSeconds(-i)));
        }

        Assert.Equal(41, store.Items.Count);
        settings.HistoryLimit = 20;
        var tooOld = TestItems.Text("already outside the history limit", DateTime.UtcNow.AddDays(-2));
        store.Add(tooOld);
        Assert.DoesNotContain(store.Items, item => item.Id == tooOld.Id);

        var (reopened, _) = MakeStore(historyLimit: 20);
        Assert.Equal(21, reopened.Items.Count);
        Assert.Equal(favorite.Id, Assert.Single(reopened.FilteredItemsByFilter[ClipboardFilter.Favorites]).Id);
    }

    [Fact]
    public void PrivacyFilterBlocksAdd()
    {
        var (store, settings) = MakeStore();
        settings.PrivacyFilteringEnabled = true;
        store.Add(TestItems.Text("4111 1111 1111 1111"));
        Assert.Empty(store.Items);
        store.Add(TestItems.Text("normal note"));
        Assert.Single(store.Items);
    }

    [Fact]
    public void BatchDeleteAndDayDelete()
    {
        var (store, _) = MakeStore();
        var a = TestItems.Text("a", DateTime.UtcNow);
        var b = TestItems.Text("b", DateTime.UtcNow.AddDays(-3));
        store.Add(a);
        store.Add(b);

        store.DeleteItems(new[] { a.Id });
        Assert.Single(store.Items);

        store.DeleteAllItemsOnDay(DateTime.Now.AddDays(-3));
        Assert.Empty(store.Items);
    }

    [Fact]
    public void FilteredBucketsBuilt()
    {
        var (store, _) = MakeStore();
        store.Add(TestItems.Text("plain words"));
        store.Add(TestItems.Text("https://example.com"));
        var buckets = store.FilteredItemsByFilter;
        Assert.Equal(2, buckets[ClipboardFilter.All].Count);
        // URL items are not plain text, so the text bucket holds only the plain note.
        Assert.Single(buckets[ClipboardFilter.Text]);
        Assert.Single(buckets[ClipboardFilter.Url]);
    }

}

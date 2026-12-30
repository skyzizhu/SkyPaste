using System.Text.Json;
using SkyPaste.Core.Models;

namespace SkyPaste.Core.Services;

public enum TransferPhase { Pending, Queued, Running, Paused, Failed, Complete }

// Persist only the generated folder identifier, never a path to delete or append to.
public sealed record TransferResume(Guid? FolderId, string? Revision, long Received, long Total, string? Destination);

public sealed record TransferRecord(Guid Id, DateTime Date, string Device, string? Platform,
    DesktopFileOffer Offer, string[] Paths, long? Size = null, TransferResume? Resume = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string? PlatformLabel => ClipboardItem.PlatformLabel(Platform);
    public ClipboardItem AsItem() => new(Id, Date,
        Paths.Length == 0 ? ClipboardContent.FromFileOffer(Offer) : ClipboardContent.FromFileRefs(Paths),
        $"desktop-file:{Id}", ClipboardSource.DesktopDevice, new ClipboardSourceApp("desktop", Device),
        desktopPlatform: Platform);
}

public sealed class TransferJob(TransferRecord record)
{
    public TransferRecord Record { get; internal set; } = record;
    public TransferPhase Phase { get; internal set; } = record.Paths.Length == 0 ? TransferPhase.Pending : TransferPhase.Complete;
    public string Status { get; internal set; } = record.Paths.Length == 0 ? "file_sync.pending" : "transfer.done";
    public TransferProgress? Progress { get; internal set; }
    public bool Expired => Phase != TransferPhase.Complete && DateTime.UtcNow - Record.Date > TimeSpan.FromDays(1);
    public double Speed { get; internal set; }
    public bool Stopping => Worker?.IsCancellationRequested == true;
    internal TransferCheckpoint Checkpoint = new();
    internal CancellationTokenSource? Worker;
    internal bool AwaitingDiscovery;
    internal bool Pause;
    internal string? Location;

    internal void Restore(string directory)
    {
        if (Record.Resume is not { } saved || Phase == TransferPhase.Complete || Expired) return;
        if (saved.Received > 0)
        {
            if (saved.FolderId is not Guid id || string.IsNullOrEmpty(saved.Revision)
                || saved.Total < saved.Received || saved.Total > DesktopFileTransfer.MaxBytes) return;
            var folder = new DirectoryInfo(Path.Combine(directory, "received-files", $".partial-{id:N}"));
            if (!folder.Exists || folder.Attributes.HasFlag(FileAttributes.ReparsePoint)) return;
            Checkpoint.Staging = folder.FullName;
            Checkpoint.Received = saved.Received;
            Checkpoint.Revision = saved.Revision;
            Progress = new(saved.Received, saved.Total, 0, 0, "");
        }
        Location = saved.Destination;
        Phase = TransferPhase.Paused;
        Status = "transfer.paused";
    }

    internal void SaveResume()
    {
        TransferResume? resume = null;
        if (Phase == TransferPhase.Paused || (Phase == TransferPhase.Failed && Checkpoint.Received > 0))
        {
            var name = Path.GetFileName(Checkpoint.Staging);
            if (name is not null && name.StartsWith(".partial-", StringComparison.Ordinal) &&
                Guid.TryParseExact(name[9..], "N", out var id) && Checkpoint.Revision != null)
                resume = new(id, Checkpoint.Revision, Checkpoint.Received, Checkpoint.Total, Location);
            else if (Phase == TransferPhase.Paused)
                resume = new(null, null, 0, 0, Location);
        }
        Record = Record with { Resume = resume };
    }
}

public sealed record TransferPreferences(string? Folder = null, bool Automatic = false, bool Notify = false, int Parallel = 2, bool Ask = false);

// All state transitions run on the UI context. Only the network worker owns a live checkpoint.
public sealed class TransferCenter
{
    private sealed record Archive(TransferPreferences Preferences, TransferRecord[] Records);
    private readonly DesktopClipboardSync _sync;
    private readonly ClipboardStore _store;
    private readonly string _archive;
    private readonly List<TransferJob> _jobs = [];
    private readonly List<TransferJob> _waiting = [];
    private bool _closing;
    private readonly HashSet<Task> _workers = [];
    public bool HasActiveTransfers => _jobs.Any(j => j.Worker != null || j.Phase == TransferPhase.Queued);

    public async Task PauseForExitAsync()
    {
        _closing = true;
        foreach (var job in _jobs.Where(j => j.Phase is TransferPhase.Running or TransferPhase.Queued).ToArray())
            Stop(job, true);
        await Task.WhenAll(_workers.ToArray());
        Save();
        await _writer;
    }

    private Task _writer = Task.CompletedTask;

    public IReadOnlyList<TransferJob> Jobs => _jobs;
    public TransferPreferences Preferences { get; private set; } = new();
    public event Action? Changed;
    public event Action<TransferJob>? Advanced;
    public event Action<TransferJob>? Completed;

    public TransferCenter(DesktopClipboardSync sync, ClipboardStore store, string directory)
    {
        _sync = sync;
        _store = store;
        _archive = Path.Combine(directory, "transfers.json");
        try
        {
            if (File.Exists(_archive) && JsonSerializer.Deserialize<Archive>(File.ReadAllBytes(_archive)) is
                { Preferences: { } prefs, Records: { } records })
            {
                Preferences = prefs;
                foreach (var record in records)
                {
                    if (record?.Offer?.Entries is not { Length: > 0 } || record.Paths == null) continue;
                    var job = new TransferJob(record);
                    job.Restore(directory);
                    _jobs.Add(job);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            System.Diagnostics.Trace.TraceWarning("Transfer archive: " + ex.GetType().Name);
        }
        if (!File.Exists(_archive))
        {
            foreach (var item in store.Items.Where(i => i.Content.FileOffer != null).Reverse()) Register(item);
        }
        _sync.DevicesChanged += OnDevicesChanged;
    }

    public bool Online(TransferJob job) => _sync.CanReceiveFilesFrom(job.Record.Offer.PeerKey);

    public bool Enabled => _sync.Enabled && _sync.FilesEnabled;
    public bool CanReceive(TransferJob job) => !job.Expired && job.Status != "file_sync.missing"
        && job.Phase is (TransferPhase.Pending or TransferPhase.Failed or TransferPhase.Paused) && Online(job);

    public string StatusKey(TransferJob job)
    {
        if (job.Phase is TransferPhase.Complete or TransferPhase.Running) return job.Status;
        if (job.Expired) return "transfer.expired";
        if (job.Phase == TransferPhase.Pending && !Enabled) return "transfer.disabled";
        if (job.Phase == TransferPhase.Pending && !Online(job)) return "file_sync.offline";
        return job.Status;
    }

    private void OnDevicesChanged()
    {
        if (!Enabled)
            foreach (var job in _jobs) job.AwaitingDiscovery = false;
        foreach (var job in _jobs.Where(j => j.AwaitingDiscovery && Online(j)).ToArray())
            Enqueue(job);
        foreach (var job in _jobs.Where(j => j.Phase == TransferPhase.Failed && j.Status == "file_sync.offline" && Online(j)).ToArray())
            Enqueue(job, job.Location, retry: true);
        Changed?.Invoke();
    }

    public void Configure(TransferPreferences preferences)
    {
        Preferences = preferences;
        if (!preferences.Automatic || preferences.Ask)
            foreach (var job in _jobs) job.AwaitingDiscovery = false;
        Save();
        Pump();
        Changed?.Invoke();
    }

    public TransferJob Register(ClipboardItem item, bool incoming = false)
    {
        if (_jobs.FirstOrDefault(j => j.Record.Id == item.Id) is { } existing) return existing;
        var job = new TransferJob(new(item.Id, item.CreatedAt, item.DeviceName ?? "", item.DesktopPlatform,
            item.Content.FileOffer!, []));
        _jobs.Insert(0, job);
        Save();
        if (incoming && Preferences.Automatic && !Preferences.Ask)
        {
            // An offer may arrive before the first discovery announcement.
            if (Online(job)) Enqueue(job);
            else job.AwaitingDiscovery = true;
        }
        Changed?.Invoke();
        return job;
    }

    public void Enqueue(TransferJob job, string? destination = null, bool retry = false)
    {
        if (_closing || !_jobs.Contains(job) || job.Worker != null || job.Expired || job.Phase is TransferPhase.Queued or TransferPhase.Complete) return;
        if (!retry && job.Phase != TransferPhase.Paused)
            job.Location = destination ?? Preferences.Folder;
        job.AwaitingDiscovery = false;
        job.Phase = TransferPhase.Queued;
        job.Status = "transfer.queued";
        job.Pause = false;
        _waiting.Add(job);
        Pump();
        Changed?.Invoke();
    }

    private void Pump()
    {
        while (!_closing && _waiting.Count > 0 && _jobs.Count(j => j.Worker != null) < Math.Clamp(Preferences.Parallel, 1, 2))
        {
            var next = _waiting[0];
            _waiting.RemoveAt(0);
            _workers.RemoveWhere(task => task.IsCompleted);
            _workers.Add(RunAsync(next));
        }
    }

    public void Stop(TransferJob job, bool pause)
    {
        if (job.Stopping || job.Phase == TransferPhase.Complete) return;
        _waiting.Remove(job);
        job.AwaitingDiscovery = false;
        job.Pause = pause;
        if (job.Worker != null) job.Worker.Cancel();
        else
        {
            Stopped(job);
            job.SaveResume();
            Save();
        }
        Changed?.Invoke();
    }

    private static void Discard(TransferJob job)
    {
        var old = job.Checkpoint;
        job.Checkpoint = new();
        job.Progress = null;
        _ = Task.Run(old.Reset);
    }

    private static void Stopped(TransferJob job)
    {
        if (!job.Pause) Discard(job);
        job.Phase = job.Pause ? TransferPhase.Paused : TransferPhase.Pending;
        job.Status = job.Pause ? "transfer.paused" : "file_sync.pending";
    }

    // Bulk cleanup must not drop the only remaining link to an internal download.
    public TransferJob[] ClearableJobs()
    {
        var internalRoot = Path.Combine(Path.GetDirectoryName(_archive)!, "received-files") + Path.DirectorySeparatorChar;
        return _jobs.Where(j => j.Worker == null && j.Phase != TransferPhase.Queued &&
            (j.Expired || j.Phase == TransferPhase.Complete &&
             j.Record.Paths.All(p => !p.StartsWith(internalRoot, StringComparison.OrdinalIgnoreCase)))).ToArray();
    }

    public void ClearRecords(IReadOnlyCollection<TransferJob> selection)
    {
        var safe = ClearableJobs().Intersect(selection).ToHashSet();
        if (safe.Count == 0) return;
        foreach (var job in safe) Discard(job);
        _jobs.RemoveAll(safe.Contains);
        Save();
        Changed?.Invoke();
    }

    public void Remove(TransferJob job)
    {
        if (job.Worker != null) return;
        _waiting.Remove(job);
        Discard(job);
        _jobs.Remove(job);
        Save();
        Changed?.Invoke();
    }

    private async Task RunAsync(TransferJob job)
    {
        using var worker = new CancellationTokenSource();
        job.Worker = worker;
        job.Phase = TransferPhase.Running;
        job.Status = "file_sync.preparing";
        job.Speed = 0;
        var folder = job.Location;
        long? last = null;
        var observer = new Progress<TransferProgress>(p =>
        {
            if (job.Worker != worker || job.Phase != TransferPhase.Running) return;
            var now = Environment.TickCount64;
            if (last is long t && now - t > 100 && job.Progress is { } previous)
            {
                var speed = (p.Received - previous.Received) * 1000.0 / (now - t);
                job.Speed = job.Speed == 0 ? speed : job.Speed * .65 + speed * .35;
            }
            last = now;
            job.Status = "file_sync.receiving";
            job.Progress = p;
            Advanced?.Invoke(job);
        });
        try
        {
            var paths = await Task.Run(() =>
                _sync.ReceiveFilesAsync(job.Record.Id, job.Record.Offer, null, worker.Token, job.Checkpoint, observer));
            var result = await Task.Run(() => Export(paths, folder));
            job.Record = job.Record with { Paths = result, Size = job.Progress?.Total, Resume = null };
            job.Phase = TransferPhase.Complete;
            job.Status = folder != null && paths == result ? "transfer.fallback" : "transfer.done";
            Save();
            _store.CompleteDesktopFileOffer(job.Record.Id, result);
            if (Preferences.Notify) Completed?.Invoke(job);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or OperationCanceledException
            or System.Net.Sockets.SocketException or System.Security.Cryptography.CryptographicException
            or JsonException or ArgumentException or NotSupportedException)
        {
            if (worker.IsCancellationRequested) Stopped(job);
            else
            {
                job.Phase = TransferPhase.Failed;
                job.Status = error.Message switch
                {
                    "offline" => "file_sync.offline",
                    "missing" => "file_sync.missing",
                    "disabled" => "transfer.disabled",
                    "name" => "transfer.name",
                    "limit" => "transfer.limit",
                    "busy" => "transfer.busy",
                    "changed" => "transfer.changed",
                    "no_space" => "transfer.noSpace",
                    _ when (error.HResult & 0xffff) is 39 or 112 => "transfer.noSpace",
                    _ => Online(job) ? "file_sync.failed" : "file_sync.offline",
                };
                if (error.Message is "changed" or "missing" or "name" or "limit" or "invalid") Discard(job);
            }
        }
        finally
        {
            job.Worker = null;
            if (job.Phase != TransferPhase.Complete)
            {
                job.SaveResume();
                Save();
            }
            Pump();
            Changed?.Invoke();
        }
    }

    internal static string[] Export(string[] paths, string? folder)
    {
        if (folder is null || !Directory.Exists(folder)) return paths;
        var source = paths.Length == 1 ? paths[0] : Path.GetDirectoryName(paths[0])!;
        var directory = Directory.Exists(source);
        var name = paths.Length == 1 ? Path.GetFileName(source) : "SkyPaste";
        var extension = directory ? "" : Path.GetExtension(name);
        try
        {
            for (var index = 1; index <= 1000; index++)
            {
                var dest = Path.Combine(folder, index == 1 ? name : $"{name[..^extension.Length]} ({index}){extension}");
                if (Path.Exists(dest)) continue;
                if (directory) Directory.Move(source, dest);
                else File.Move(source, dest);
                return paths.Length == 1 ? [dest] : paths.Select(p => Path.Combine(dest, Path.GetFileName(p))).ToArray();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        return paths;
    }

    public void Flush() => _writer.Wait(TimeSpan.FromSeconds(2));

    private void Save()
    {
        var snapshot = new Archive(Preferences, _jobs.Select(j => j.Record).ToArray());
        _writer = _writer.ContinueWith(_ =>
        {
            try
            {
                File.WriteAllBytes(_archive + ".tmp", JsonSerializer.SerializeToUtf8Bytes(snapshot));
                File.Move(_archive + ".tmp", _archive, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.TraceWarning("Transfer archive: " + ex.GetType().Name);
            }
        }, TaskScheduler.Default);
    }
}

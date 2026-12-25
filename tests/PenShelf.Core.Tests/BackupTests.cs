using System.Diagnostics;
using System.Security.Cryptography;
using PenShelf.Core.Backups;
using PenShelf.Core.Catalog;
using PenShelf.Core.Library;
using PenShelf.Core.Matching;
using PenShelf.Core.Pen;
using PenShelf.Core.Transfers;

namespace PenShelf.Core.Tests;

/// <summary>Backups, deleting from the pen, updates that replace older files, and restoring.</summary>
public sealed class BackupTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "penshelf-backup-" + Guid.NewGuid().ToString("N"));
    private readonly AppPaths _paths;
    private readonly string _pen;
    private readonly PenDrive _drive;
    private readonly ManualTime _time = new(new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero));

    public BackupTests()
    {
        _paths = new AppPaths(Path.Combine(_dir, "app"));
        _pen = Path.Combine(_dir, "pen");
        Directory.CreateDirectory(_pen);
        _drive = new PenDrive(_pen, "ALBI", 1000, 1000);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private sealed class ManualTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static byte[] Data(int seed, int length = 100_000)
    {
        var d = new byte[length];
        new Random(seed).NextBytes(d);
        return d;
    }

    private static string Sha(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    private string OnPen(string name, byte[] data)
    {
        var path = Path.Combine(_pen, name);
        File.WriteAllBytes(path, data);
        return path;
    }

    private BackupStore Store(Func<string, long?>? freeSpace = null) =>
        new(_paths, _time, freeSpace ?? (_ => long.MaxValue));

    private static readonly BackupInfo Deleted = new("Kniha", "ALBI", BackupReason.Deleted);

    // --- BackupStore ---------------------------------------------------------------------------

    [Fact]
    public async Task DeletingSeveral_RemovesExactlyThose_AndTellsOnce()
    {
        var store = Store();
        var entries = new List<BackupEntry>();
        foreach (var name in new[] { "a.bnl", "b.bnl", "c.bnl" })
        {
            OnPen(name, Data(entries.Count, 1_000));
            entries.Add(await store.CreateAsync(_pen, name, Deleted, null, CancellationToken.None));
        }
        var changes = 0;
        store.Changed += (_, _) => changes++;

        store.Delete([entries[0].Id, entries[2].Id, "gone already"]);

        Assert.Equal(1, changes);
        Assert.Equal(entries[1], Assert.Single(Store().List())); // also after a restart
        Assert.Equal([false, true, false], entries.Select(e => File.Exists(store.PathOf(e))));
        store.Delete([]);
        Assert.Equal(1, changes);
    }

    [Theory]
    [InlineData("Rec/Rec306.wav")]
    [InlineData("song.mp3")]
    public async Task BackupOfASound_IsStillThereAfterARestart_AndCanBeRestored(string path)
    {
        Directory.CreateDirectory(Path.Combine(_pen, "Rec"));
        var original = OnPen(path, Data(1, 1_000));
        var entry = await Store().CreateAsync(_pen, path, Deleted, null, CancellationToken.None);
        File.Delete(original);

        var store = Store();
        Assert.Equal(entry, Assert.Single(store.List()));
        // Nor does the next backup push it out of the list.
        OnPen("kniha.bnl", Data(2, 1_000));
        await store.CreateAsync(_pen, "kniha.bnl", Deleted, null, CancellationToken.None);
        Assert.Contains(entry, Store().List());

        await using var queue = new TransferQueue(new NoDownloads(), new PenWriter(), store);
        var done = new TaskCompletionSource<TransferJob>();
        queue.JobChanged += (_, job) => { if (job.IsFinished) done.TrySetResult(job); };
        queue.EnqueueRestore(_drive, entry);
        Assert.Equal(TransferState.Done, (await done.Task.WaitAsync(TimeSpan.FromSeconds(10))).State);
        Assert.Equal(Data(1, 1_000), File.ReadAllBytes(original));
    }

    private sealed class NoDownloads : IBookDownloader
    {
        public Task<string> GetAsync(BookFile file, IProgress<long>? progress, CancellationToken ct) =>
            throw new InvalidOperationException("Nothing to download here.");
    }

    [Fact]
    public async Task TwoRunningApps_DoNotLoseEachOthersBackups()
    {
        var (first, second) = (Store(), Store());
        Assert.Empty(first.List());
        Assert.Empty(second.List());
        OnPen("a.bnl", Data(1, 1_000));
        OnPen("b.bnl", Data(2, 1_000));
        OnPen("c.bnl", Data(3, 1_000));

        var a = await first.CreateAsync(_pen, "a.bnl", Deleted, null, CancellationToken.None);
        var b = await second.CreateAsync(_pen, "b.bnl", Deleted, null, CancellationToken.None);
        second.Delete(b.Id);
        var c = await first.CreateAsync(_pen, "c.bnl", Deleted, null, CancellationToken.None);

        foreach (var store in new[] { first, second, Store() })
            Assert.Equal(new[] { a.Id, c.Id }.Order(), store.List().Select(e => e.Id).Order());
    }

    [Fact]
    public async Task Create_CopiesAndVerifies_KeepsOriginal()
    {
        var data = Data(1);
        OnPen("kniha.bnl", data);
        var store = Store();

        var entry = await store.CreateAsync(_pen, "kniha.bnl", Deleted, null, CancellationToken.None);

        Assert.Equal(data, File.ReadAllBytes(store.PathOf(entry)));
        Assert.Equal(Sha(data), entry.Sha256);
        Assert.Equal(data.Length, entry.Size);
        Assert.Equal(("kniha.bnl", "Kniha", "ALBI", BackupReason.Deleted, _time.Now),
            (entry.FileName, entry.Title, entry.PenLabel, entry.Reason, entry.CreatedAt));
        Assert.True(File.Exists(Path.Combine(_pen, "kniha.bnl")));
        Assert.Empty(Directory.GetFiles(_paths.BackupsDirectory, "*.part"));
    }

    [Fact]
    public async Task Index_SurvivesReopen_NewestFirst()
    {
        OnPen("a.bnl", Data(1));
        OnPen("b.bnl", Data(2));
        var store = Store();
        await store.CreateAsync(_pen, "a.bnl", Deleted, null, CancellationToken.None);
        _time.Now += TimeSpan.FromMinutes(1);
        await store.CreateAsync(_pen, "b.bnl", Deleted, null, CancellationToken.None);

        Assert.Equal(["b.bnl", "a.bnl"], Store().List().Select(e => e.FileName));
    }

    [Fact]
    public async Task Prune_RemovesBackupsOlderThan30Days()
    {
        OnPen("old.bnl", Data(1));
        OnPen("new.bnl", Data(2));
        var store = Store();
        var old = await store.CreateAsync(_pen, "old.bnl", Deleted, null, CancellationToken.None);
        _time.Now += TimeSpan.FromDays(20);
        await store.CreateAsync(_pen, "new.bnl", Deleted, null, CancellationToken.None);

        _time.Now += TimeSpan.FromDays(10) + TimeSpan.FromMinutes(1);
        store.Prune();

        Assert.Equal(["new.bnl"], store.List().Select(e => e.FileName));
        Assert.False(File.Exists(store.PathOf(old)));
    }

    [Fact]
    public async Task Delete_RemovesEntryAndFile()
    {
        OnPen("a.bnl", Data(1));
        var store = Store();
        var entry = await store.CreateAsync(_pen, "a.bnl", Deleted, null, CancellationToken.None);

        store.Delete(entry.Id);

        Assert.Empty(store.List());
        Assert.False(File.Exists(store.PathOf(entry)));
    }

    [Fact]
    public async Task DamagedIndex_ListsNothing_AndKeepsRecentFiles()
    {
        OnPen("a.bnl", Data(1));
        var entry = await Store().CreateAsync(_pen, "a.bnl", Deleted, null, CancellationToken.None);
        File.WriteAllText(Path.Combine(_paths.BackupsDirectory, "index.json"), "{ not json");

        var store = Store();
        store.Prune();

        Assert.Empty(store.List());
        Assert.True(File.Exists(store.PathOf(entry))); // a damaged index never deletes a recent copy

        // The next backup does not write over what is left of it.
        await store.CreateAsync(_pen, "a.bnl", Deleted, null, CancellationToken.None);
        Assert.Single(store.List());
        Assert.Equal("{ not json", File.ReadAllText(Assert.Single(Directory.GetFiles(_paths.BackupsDirectory, "index-damaged-*.json"))));
    }

    [Fact]
    public async Task DamagedIndex_IsWrittenAgain_FromWhatTheRunningAppKnows()
    {
        OnPen("a.bnl", Data(1));
        var store = Store();
        var entry = await store.CreateAsync(_pen, "a.bnl", Deleted, null, CancellationToken.None);
        File.WriteAllText(Path.Combine(_paths.BackupsDirectory, "index.json"), "");

        Assert.Equal([entry], store.List());
        Assert.Equal([entry], Store().List());
    }

    [Fact]
    public async Task ABackup_IsNeeded_WhileARestoreWaitsForItsTurn()
    {
        OnPen("a.bnl", Data(1));
        OnPen("b.bnl", Data(2));
        var (queue, store, _) = Queue();
        await using var _q = queue;
        var (a, b) = (await store.CreateAsync(_pen, "a.bnl", Deleted, null, CancellationToken.None),
            await store.CreateAsync(_pen, "b.bnl", Deleted, null, CancellationToken.None));
        var gate = new ManualResetEventSlim();
        queue.JobChanged += (_, j) => { if (j.State == TransferState.Copying) gate.Wait(); };

        var restore = queue.EnqueueRestore(_drive, a)!;
        Assert.Equal((true, false), (queue.NeedsBackup(a.Id), queue.NeedsBackup(b.Id)));
        gate.Set();
        await Finished(restore);
        for (var i = 0; i < 100 && queue.NeedsBackup(a.Id); i++) await Task.Delay(10);
        Assert.False(queue.NeedsBackup(a.Id));
    }

    [Fact]
    public async Task Create_NotEnoughLocalSpace_Throws()
    {
        OnPen("a.bnl", Data(1));
        var ex = await Assert.ThrowsAsync<InsufficientSpaceException>(() =>
            Store(_ => 1000).CreateAsync(_pen, "a.bnl", Deleted, null, CancellationToken.None));
        Assert.False(ex.OnPen);
    }

    [Theory]
    [InlineData("..\\evil.bnl")]
    [InlineData("notes.txt")]
    public async Task Create_RejectsUnexpectedNames(string name) =>
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            Store().CreateAsync(_pen, name, Deleted, null, CancellationToken.None));

    // --- PenWriter.DeleteAsync -----------------------------------------------------------------

    [Fact]
    public async Task PenDelete_RemovesFile_AndRejectsUnsafeNames()
    {
        var path = OnPen("a.bnl", Data(1));
        var writer = new PenWriter();

        await writer.DeleteAsync(_pen, "a.bnl", CancellationToken.None);
        await writer.DeleteAsync(_pen, "a.bnl", CancellationToken.None); // already gone: no error

        Assert.False(File.Exists(path));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            writer.DeleteAsync(_pen, "../a.bnl", CancellationToken.None));
        await Assert.ThrowsAsync<PenUnavailableException>(() =>
            writer.DeleteAsync(Path.Combine(_dir, "unplugged"), "a.bnl", CancellationToken.None));
    }

    // --- Queue: delete, update, restore ----------------------------------------------------------

    /// <summary>Serves catalog files from memory, like the book store after a download.</summary>
    private sealed class LocalDownloader(string dir, Dictionary<string, byte[]> files) : IBookDownloader
    {
        public bool Fail { get; set; }
        public int Downloads { get; private set; }
        /// <summary>The server does not answer until this completes.</summary>
        public TaskCompletionSource? Waits { get; set; }

        public async Task<string> GetAsync(BookFile file, IProgress<long>? progress, CancellationToken ct)
        {
            Downloads++;
            if (Waits is { } waits) await waits.Task.WaitAsync(ct);
            if (Fail) throw new DownloadFailedException("offline");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, Guid.NewGuid().ToString("N"));
            await File.WriteAllBytesAsync(path, files[file.FileName], ct);
            return path;
        }
    }

    private static Book BookWith(string name, byte[] data) => new()
    {
        Id = "kniha", Title = "Kniha", PageUrl = "https://example.test/kniha",
        Files = [new BookFile { FileName = name, Url = "https://example.test/" + name, Size = data.Length, Sha256 = Sha(data) }],
    };

    private (TransferQueue Queue, BackupStore Store, LocalDownloader Downloader) Queue(
        Dictionary<string, byte[]>? files = null, Func<string, long?>? penSpace = null)
    {
        var store = Store();
        var downloader = new LocalDownloader(Path.Combine(_dir, "dl"), files ?? []);
        return (new TransferQueue(downloader, new PenWriter(penSpace ?? (_ => long.MaxValue)), store), store, downloader);
    }

    private static async Task<TransferJob> Finished(TransferJob job)
    {
        for (var i = 0; i < 500 && !job.IsFinished; i++) await Task.Delay(10);
        Assert.True(job.IsFinished);
        return job;
    }

    [Fact]
    public async Task QueueDelete_BacksUpThenRemoves_AndRestoreBringsItBack()
    {
        var data = Data(1);
        var path = OnPen("kniha.bnl", data);
        var (queue, store, _) = Queue();
        await using var _q = queue;

        var job = await Finished(queue.EnqueueDelete(_drive, new PenFileRef("kniha.bnl", "Kniha"), data.Length)!);

        Assert.Equal(TransferState.Done, job.State);
        Assert.False(File.Exists(path));
        var backup = Assert.Single(store.List());
        Assert.Equal(backup, Assert.Single(job.Backups));
        Assert.True(job.CanUndo);

        var restore = await Finished(queue.EnqueueRestore(_drive, backup)!);
        Assert.Equal(TransferState.Done, restore.State);
        Assert.Equal(data, File.ReadAllBytes(path));
        Assert.False(restore.CanUndo);
    }

    [Fact]
    public async Task WhatIsGoneAlready_IsNoReasonToFail()
    {
        var newData = Data(2);
        var (queue, store, _) = Queue(new() { ["kniha.bnl"] = newData });
        await using var _q = queue;

        // Both versions of an update, like after the pen was unplugged between the removal and the new file.
        var update = await Finished(queue.Enqueue(BookWith("kniha.bnl", newData), _drive,
            [new PenFileRef("kniha.bnl", "Kniha"), new PenFileRef("kniha-v1.bnl", "Kniha")])!);
        var delete = await Finished(queue.EnqueueDelete(_drive, new PenFileRef("jina.bnl", "Jiná"), 1)!);

        Assert.Equal((TransferState.Done, TransferState.Done), (update.State, delete.State));
        Assert.False(update.CanUndo || delete.CanUndo);
        Assert.Equal(newData, File.ReadAllBytes(Path.Combine(_pen, "kniha.bnl")));
        Assert.Empty(store.List());
    }

    [Fact]
    public async Task QueueDelete_BackupFails_FileStays()
    {
        var path = OnPen("kniha.bnl", Data(1));
        var store = Store(_ => 10);
        await using var queue = new TransferQueue(new LocalDownloader(_dir, []), new PenWriter(), store);

        var job = await Finished(queue.EnqueueDelete(_drive, new PenFileRef("kniha.bnl", "Kniha"), 1)!);

        Assert.Equal(TransferError.NoSpaceLocal, job.Error);
        Assert.True(File.Exists(path));
        Assert.Empty(store.List());
    }

    [Fact]
    public async Task Update_WritesNewThenReplacesOld()
    {
        var oldData = Data(1);
        var newData = Data(2);
        OnPen("kniha-v1.bnl", oldData);
        var (queue, store, _) = Queue(new() { ["kniha-v2.bnl"] = newData });
        await using var _q = queue;

        var job = await Finished(queue.Enqueue(BookWith("kniha-v2.bnl", newData), _drive,
            [new PenFileRef("kniha-v1.bnl", "Kniha")])!);

        Assert.Equal(TransferState.Done, job.State);
        Assert.Equal(["kniha-v2.bnl"], Directory.GetFiles(_pen).Select(Path.GetFileName));
        var backup = Assert.Single(store.List());
        Assert.Equal((BackupReason.Replaced, Sha(oldData)), (backup.Reason, backup.Sha256));
        Assert.True(job.CanUndo);
    }

    [Fact]
    public async Task Update_WriteFails_OldVersionStays()
    {
        var oldData = Data(1);
        OnPen("kniha-v1.bnl", oldData);
        var (queue, store, downloader) = Queue(new() { ["kniha-v2.bnl"] = Data(2) });
        await using var _q = queue;
        downloader.Fail = true;

        var job = await Finished(queue.Enqueue(BookWith("kniha-v2.bnl", Data(2)), _drive,
            [new PenFileRef("kniha-v1.bnl", "Kniha")])!);

        Assert.Equal(TransferError.Download, job.Error);
        Assert.Equal(oldData, File.ReadAllBytes(Path.Combine(_pen, "kniha-v1.bnl")));
        Assert.Empty(store.List());
    }

    [Fact]
    public async Task Update_SameName_ReplacesInPlace()
    {
        var newData = Data(2);
        OnPen("kniha.bnl", Data(1));
        var (queue, store, _) = Queue(new() { ["kniha.bnl"] = newData });
        await using var _q = queue;

        var job = await Finished(queue.Enqueue(BookWith("kniha.bnl", newData), _drive,
            [new PenFileRef("kniha.bnl", "Kniha")])!);

        Assert.Equal(TransferState.Done, job.State);
        Assert.Equal(newData, File.ReadAllBytes(Path.Combine(_pen, "kniha.bnl")));
        Assert.Single(store.List());
    }

    [Fact]
    public async Task Update_SameName_DownloadFails_NothingHappensOnThePen()
    {
        var oldData = Data(1);
        var path = OnPen("kniha.bnl", oldData);
        var written = File.GetLastWriteTimeUtc(path);
        var (queue, store, downloader) = Queue(new() { ["kniha.bnl"] = Data(2) });
        await using var _q = queue;
        downloader.Fail = true;

        var job = await Finished(queue.Enqueue(BookWith("kniha.bnl", Data(2)), _drive,
            [new PenFileRef("kniha.bnl", "Kniha")])!);

        Assert.Equal(TransferError.Download, job.Error);
        Assert.Equal((written, oldData.Length), (File.GetLastWriteTimeUtc(path), new FileInfo(path).Length));
        Assert.Empty(store.List()); // the old version was not even touched
    }

    /// <summary>The new version does not get onto the pen; everything else works.</summary>
    /// <param name="inTheEnd">Fails only when the old version has made way for it.</param>
    private sealed class FailingWriter(byte[] fails, bool inTheEnd = false, Func<string, long?>? penSpace = null) : IPenFileWriter
    {
        private readonly PenWriter _inner = new(penSpace ?? (_ => long.MaxValue));

        public async Task<WriteOutcome> WriteAsync(string penRoot, string sourcePath, string fileName, IProgress<long>? progress,
            Action? onVerifying, CancellationToken ct, Func<Task>? makeWay = null, long? reserve = PenWriter.SpaceReserve)
        {
            if (!File.ReadAllBytes(sourcePath).SequenceEqual(fails))
                return await _inner.WriteAsync(penRoot, sourcePath, fileName, progress, onVerifying, ct, makeWay, reserve);
            if (_inner.FreeSpace(penRoot) < fails.Length + reserve)
                throw new InsufficientSpaceException("full", fails.Length, 0, onPen: true);
            if (inTheEnd) await makeWay!();
            throw new IOException("The device is not ready.");
        }

        public Task NameSoundAsync(string penRoot, string path, string name, CancellationToken ct) => _inner.NameSoundAsync(penRoot, path, name, ct);
        public Task DeleteAsync(string penRoot, string fileName, CancellationToken ct) => _inner.DeleteAsync(penRoot, fileName, ct);
        public long? FreeSpace(string penRoot) => _inner.FreeSpace(penRoot);
    }

    private async Task<(TransferJob Job, BackupStore Store)> UpdateAsync(byte[] newData, IPenFileWriter writer,
        Action<TransferJob>? onChange = null)
    {
        var store = Store();
        await using var queue = new TransferQueue(
            new LocalDownloader(Path.Combine(_dir, "dl"), new() { ["kniha.bnl"] = newData }), writer, store);
        queue.JobChanged += (_, j) => onChange?.Invoke(j);
        return (await Finished(queue.Enqueue(BookWith("kniha.bnl", newData), _drive, [new PenFileRef("kniha.bnl", "Kniha")])!), store);
    }

    [Fact]
    public async Task Update_SameName_WriteFails_TheOldVersionIsNotTouched()
    {
        var (oldData, newData) = (Data(1), Data(2));
        var path = OnPen("kniha.bnl", oldData);
        var written = File.GetLastWriteTimeUtc(path);

        var (job, store) = await UpdateAsync(newData, new FailingWriter(newData));

        Assert.Equal(TransferState.Failed, job.State);
        Assert.Equal(oldData, File.ReadAllBytes(path));
        Assert.Equal(written, File.GetLastWriteTimeUtc(path));
        Assert.Empty(store.List());
    }

    [Fact]
    public async Task Update_FailsInTheLastMoment_TheOldVersionComesBack()
    {
        var (oldData, newData) = (Data(1), Data(2));
        var path = OnPen("kniha.bnl", oldData);
        var states = new List<TransferState>();

        var (job, store) = await UpdateAsync(newData, new FailingWriter(newData, inTheEnd: true), j => states.Add(j.State));

        Assert.Equal((TransferState.Failed, false, false), (job.State, job.CanUndo, job.HasLostOld));
        Assert.Contains(TransferState.PuttingBack, states);
        Assert.Equal(oldData, File.ReadAllBytes(path));
        Assert.Single(store.List()); // stays available
    }

    /// <summary>The pen is unplugged when the old version should come back.</summary>
    private sealed class UnpluggedWriter(Func<string, long?> space) : IPenFileWriter
    {
        private readonly PenWriter _inner = new(space);
        public bool IsBack { get; set; }

        public Task<WriteOutcome> WriteAsync(string penRoot, string sourcePath, string fileName, IProgress<long>? progress,
            Action? onVerifying, CancellationToken ct, Func<Task>? makeWay = null, long? reserve = PenWriter.SpaceReserve) =>
            reserve is null && !IsBack ? throw new PenUnavailableException("unplugged")
                : _inner.WriteAsync(penRoot, sourcePath, fileName, progress, onVerifying, ct, makeWay, reserve);

        public Task NameSoundAsync(string penRoot, string path, string name, CancellationToken ct) => _inner.NameSoundAsync(penRoot, path, name, ct);
        public Task DeleteAsync(string penRoot, string fileName, CancellationToken ct) => _inner.DeleteAsync(penRoot, fileName, ct);
        public long? FreeSpace(string penRoot) => _inner.FreeSpace(penRoot);
    }

    [Fact]
    public async Task Update_Canceled_ButTheOldVersionCannotComeBack_IsAFailure_ThatSaysSo()
    {
        var oldData = Data(1, 5 << 20);
        var path = OnPen("kniha.bnl", oldData);
        long? Space(string _) => (2 << 20) + (File.Exists(path) ? 0 : oldData.Length); // no room for both

        var (job, store) = await UpdateAsync(Data(2, 4 << 20), new UnpluggedWriter(Space), j =>
        {
            if (j.State == TransferState.Copying && j.Backups.Count > 0) j.Cancel();
        });

        Assert.Equal((TransferState.Failed, TransferError.PenGone, true), (job.State, job.Error, job.HasLostOld));
        Assert.Empty(Directory.GetFiles(_pen));
        Assert.Equal(oldData, File.ReadAllBytes(store.PathOf(Assert.Single(store.List()))));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnotherAttempt_TakesCareOfTheOldVersion_TheFirstOneHasLost(bool isCanceled)
    {
        var (oldData, newData) = (Data(1, 5 << 20), Data(2, 4 << 20));
        var path = OnPen("kniha.bnl", oldData);
        long? Space(string _) => (2 << 20) + (File.Exists(path) ? 0 : oldData.Length); // no room for both
        var (writer, store) = (new UnpluggedWriter(Space), Store());
        await using var queue = new TransferQueue(new LocalDownloader(Path.Combine(_dir, "dl"), new() { ["kniha.bnl"] = newData }), writer, store);
        var cancels = true;
        queue.JobChanged += (_, j) =>
        {
            if (cancels && j.State == TransferState.Copying && !File.Exists(path)) j.Cancel();
        };
        var first = await Finished(queue.Enqueue(BookWith("kniha.bnl", newData), _drive, [new PenFileRef("kniha.bnl", "Kniha", oldData.Length)])!);
        Assert.True(first.HasLostOld);

        writer.IsBack = true;
        cancels = isCanceled;
        var second = await Finished(queue.EnqueueAgain(first, _drive)!);

        Assert.False(second.HasLostOld);
        Assert.Equal((isCanceled ? TransferState.Canceled : TransferState.Done, !isCanceled), (second.State, second.CanUndo));
        Assert.Equal(isCanceled ? oldData : newData, File.ReadAllBytes(path));
        Assert.Equal(oldData, File.ReadAllBytes(store.PathOf(Assert.Single(second.Backups))));
        Assert.True(second.Number > first.Number);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnotherFileThanTheOneTheUserSaw_IsLeftAlone(bool isUpdate)
    {
        var data = Data(1);
        var path = OnPen("kniha.bnl", data); // on another pen in the same place, or changed meanwhile
        var (queue, store, _) = Queue(new() { ["kniha.bnl"] = Data(2) });
        await using var _q = queue;
        var seen = new PenFileRef("kniha.bnl", "Kniha", data.Length + 1);

        var job = await Finished((isUpdate ? queue.Enqueue(BookWith("kniha.bnl", Data(2)), _drive, [seen]) : queue.EnqueueDelete(_drive, seen, 1))!);

        Assert.Equal(TransferError.FileChanged, job.Error);
        Assert.Equal([path], Directory.GetFiles(_pen));
        Assert.Equal(data, File.ReadAllBytes(path));
        Assert.Empty(store.List());
    }

    private static Book TwoFiles(byte[] a, byte[] b) => new()
    {
        Id = "kniha", Title = "Kniha", PageUrl = "https://example.test/kniha",
        Files = new[] { ("a.bnl", a), ("b.bnl", b) }.Select(f => new BookFile
            { FileName = f.Item1, Url = "https://example.test/" + f.Item1, Size = f.Item2.Length, Sha256 = Sha(f.Item2) }).ToList(),
    };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UpdateOfABookWithTwoFiles_ChangesBothOrNone(bool secondFails)
    {
        var (oldA, oldB, newA, newB) = (Data(1), Data(2), Data(3), Data(4));
        OnPen("a.bnl", oldA);
        OnPen("b.bnl", oldB);
        OnPen("stara cast.bnl", Data(5));
        var store = Store();
        await using var queue = new TransferQueue(new LocalDownloader(Path.Combine(_dir, "dl"), new() { ["a.bnl"] = newA, ["b.bnl"] = newB }),
            new FailingWriter(secondFails ? newB : [], inTheEnd: true), store);

        var job = await Finished(queue.Enqueue(TwoFiles(newA, newB), _drive,
            [new PenFileRef("a.bnl", "Kniha"), new PenFileRef("b.bnl", "Kniha"), new PenFileRef("stara cast.bnl", "Kniha")])!);

        Assert.Equal(secondFails ? TransferState.Failed : TransferState.Done, job.State);
        Assert.Equal(secondFails ? ["a.bnl", "b.bnl", "stara cast.bnl"] : ["a.bnl", "b.bnl"], Directory.GetFiles(_pen).Select(Path.GetFileName).Order());
        Assert.Equal(secondFails ? oldA : newA, File.ReadAllBytes(Path.Combine(_pen, "a.bnl")));
        Assert.Equal(secondFails ? oldB : newB, File.ReadAllBytes(Path.Combine(_pen, "b.bnl")));
        Assert.Equal(3, store.List().Count);
        Assert.False(job.HasLostOld);
    }

    /// <summary>The first file fits next to the old ones, the second one does not.</summary>
    [Fact]
    public async Task UpdateOfABookWithTwoFiles_MakesRoomForTheSecondOne_WithoutTouchingTheFirst()
    {
        var (oldA, oldB, newA, newB) = (Data(1, 300_000), Data(2, 300_000), Data(3, 200_000), Data(4, 400_000));
        OnPen("a.bnl", oldA);
        OnPen("b.bnl", oldB);
        var (queue, store, _) = Queue(new() { ["a.bnl"] = newA, ["b.bnl"] = newB },
            _ => PenWriter.SpaceReserve + 850_000 - Directory.GetFiles(_pen).Sum(f => new FileInfo(f).Length));
        await using var _q = queue;

        var job = await Finished(queue.Enqueue(TwoFiles(newA, newB), _drive,
            [new PenFileRef("a.bnl", "Kniha", oldA.Length), new PenFileRef("b.bnl", "Kniha", oldB.Length)])!);

        Assert.Equal((TransferState.Done, TransferError.None), (job.State, job.Error));
        Assert.Equal(newA, File.ReadAllBytes(Path.Combine(_pen, "a.bnl")));
        Assert.Equal(newB, File.ReadAllBytes(Path.Combine(_pen, "b.bnl")));
        Assert.Equal([Sha(oldA), Sha(oldB)], job.Backups.Select(b => b.Sha256));
    }

    /// <summary>
    /// The names of the old files, and which of the two new ones is on the pen already: that one stays there also after "Undo".
    /// </summary>
    [Theory]
    [InlineData("a.bnl,b.bnl", null)]
    [InlineData("b.bnl,jina.bnl", null)] // the old one goes to the place of a new one that is not the first
    [InlineData("jina.bnl,a.bnl,treti.bnl", null)]
    [InlineData("jina.bnl,treti.bnl", null)]
    [InlineData("b.bnl", "a.bnl")]
    [InlineData("jina.bnl", "b.bnl")]
    public async Task Undo_BringsBackEverythingThatWasThere(string names, string? isNewAlready)
    {
        var data = new Dictionary<string, byte[]> { ["a.bnl"] = Data(11, 70_000), ["b.bnl"] = Data(12, 80_000) };
        var old = names.Split(',').Select((name, i) => (Name: name, Data: Data(i, 100_000 / (1 + 10 * i)))).ToList();
        foreach (var (name, content) in old) OnPen(name, content);
        if (isNewAlready is not null) OnPen(isNewAlready, data[isNewAlready]);
        string OnThePen() => string.Join(", ", Directory.GetFiles(_pen).Select(f => $"{Path.GetFileName(f)} {Sha(File.ReadAllBytes(f))}").Order(StringComparer.Ordinal));
        var before = OnThePen();
        long Used() => Directory.GetFiles(_pen).Sum(f => new FileInfo(f).Length);
        var (used, isFull) = (Used(), false);
        var (queue, store, _) = Queue(data, _ => isFull ? used - Used() : long.MaxValue);
        await using var _q = queue;
        var update = await Finished(queue.Enqueue(TwoFiles(data["a.bnl"], data["b.bnl"]), _drive, old.Select(o => new PenFileRef(o.Name, "Kniha", o.Data.Length)).ToList())!);
        Assert.Equal((TransferState.Done, old.Count), (update.State, update.Backups.Count));

        isFull = true; // there is room for what was there and for nothing else
        Assert.True(queue.EnqueueUndo(update));
        Assert.False(queue.EnqueueUndo(update)); // a double click
        foreach (var job in queue.Pending) Assert.Equal(TransferState.Done, (await Finished(job)).State);

        Assert.Equal(before, OnThePen());
        Assert.Equal(old.Count + data.Count - (isNewAlready is null ? 0 : 1), store.List().Count); // also of everything that went away now
    }

    /// <summary>The cable comes loose in the moment of "Undo". The second file can go back only because of the job of the first one.</summary>
    [Fact]
    public async Task UndoTriedAgain_BringsBackEverythingAsWell()
    {
        var (oldA, oldB, newA, newB) = (Data(1, 90_000), Data(2, 60_000), Data(11, 70_000), Data(12, 80_000));
        OnPen("a.bnl", oldA);
        OnPen("b.bnl", oldB);
        var (queue, _, _) = Queue(new() { ["a.bnl"] = newA, ["b.bnl"] = newB });
        await using var _q = queue;
        var update = await Finished(queue.Enqueue(TwoFiles(newA, newB), _drive,
            [new PenFileRef("a.bnl", "Kniha", oldA.Length), new PenFileRef("b.bnl", "Kniha", oldB.Length)])!);
        queue.TakeEnded();
        queue.EndWithoutPen([]);
        Assert.True(queue.EnqueueUndo(update));
        var failed = queue.TakeEnded();
        Assert.Equal([TransferError.PenGone, TransferError.PenGone], failed.Select(j => j.Error));

        queue.EndWithoutPen([_drive]);
        var again = failed.Select(j => queue.EnqueueAgain(j, _drive)).ToList();

        foreach (var job in again) Assert.Equal(TransferState.Done, (await Finished(job!)).State);
        Assert.Equal(oldA, File.ReadAllBytes(Path.Combine(_pen, "a.bnl")));
        Assert.Equal(oldB, File.ReadAllBytes(Path.Combine(_pen, "b.bnl")));
    }

    [Fact]
    public async Task ABookThatIsThereAlready_StillGetsRidOfItsOlderVersion()
    {
        var (oldData, newData) = (Data(1), Data(2));
        OnPen("Kniha stara.bnl", oldData);
        OnPen("kniha.bnl", newData);
        var (queue, _, _) = Queue(new() { ["kniha.bnl"] = newData });
        await using var _q = queue;

        var job = await Finished(queue.Enqueue(BookWith("kniha.bnl", newData), _drive, [new PenFileRef("Kniha stara.bnl", "Kniha", oldData.Length)])!);

        Assert.Equal((TransferState.Done, true, true, true), (job.State, job.AlreadyPresent, job.HasChangedPen, job.CanUndo));
        Assert.Equal(["kniha.bnl"], Directory.GetFiles(_pen).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Restore_ReplacesWhatIsThereNow_AndKeepsACopyOfIt_AlsoOnAFullPen()
    {
        var (old, current) = (Data(1, 300_000), Data(2, 250_000));
        var path = OnPen("kniha.bnl", old);
        // Room for the backup itself and nothing more.
        var (queue, store, _) = Queue(penSpace: _ => old.Length + 1);
        await using var _q = queue;
        var backup = await store.CreateAsync(_pen, "kniha.bnl", Deleted, null, CancellationToken.None);
        OnPen("kniha.bnl", current);

        var job = await Finished(queue.EnqueueRestore(_drive, backup, [new PenFileRef("kniha.bnl", "Novější", current.Length)])!);

        Assert.Equal((TransferState.Done, TransferError.None), (job.State, job.Error));
        Assert.Equal(old, File.ReadAllBytes(path));
        Assert.Equal(["Novější", "Kniha"], store.List().OrderBy(e => e.Id == backup.Id).Select(e => e.Title));
        Assert.Equal(current, File.ReadAllBytes(store.PathOf(store.List().Single(e => e.Title == "Novější"))));
    }

    [Fact]
    public async Task Prune_KeepsABackupThatATransferNeeds()
    {
        OnPen("kniha.bnl", Data(1));
        var (queue, store, _) = Queue();
        await using var _q = queue;
        OnPen("jina.bnl", Data(2));
        var other = await store.CreateAsync(_pen, "jina.bnl", Deleted, null, CancellationToken.None);
        var backup = await store.CreateAsync(_pen, "kniha.bnl", Deleted, null, CancellationToken.None);
        File.Delete(Path.Combine(_pen, "kniha.bnl"));
        _time.Now += TimeSpan.FromDays(31);
        await using var busy = new TransferQueue(new StandingDownloader(), new PenWriter(_ => long.MaxValue), store);
        busy.Enqueue(BookWith("a.bnl", Data(3)), _drive);
        var restore = busy.EnqueueRestore(_drive, backup)!;

        store.Prune();
        Assert.Equal([backup.Id], store.List().Select(b => b.Id));
        Assert.False(store.Contains(other.Id));

        restore.Cancel();
        store.Prune();
        Assert.Empty(store.List());
    }

    public enum Second { Offline, StillUnplugged, UnpluggedWhileWaiting, CanceledWhileDownloading, NoRoom }

    /// <summary>
    /// An update has lost the old version of the book, and the next attempt ends before it gets to the pen. It must not be
    /// forgotten: the user would not learn that a book is missing, and the attempt after that would not put it back.
    /// </summary>
    [Theory]
    [InlineData(Second.Offline)]
    [InlineData(Second.StillUnplugged)]
    [InlineData(Second.UnpluggedWhileWaiting)]
    [InlineData(Second.CanceledWhileDownloading)]
    [InlineData(Second.NoRoom)]
    public async Task WhatIsLost_IsNotForgotten_WhenTheNextAttemptDoesNotGetToThePen(Second how)
    {
        var (oldData, newData) = (Data(1, 5 << 20), Data(2, 4 << 20));
        var path = OnPen("kniha.bnl", oldData);
        long others = 0;
        long? Space(string _) => (2 << 20) + (File.Exists(path) ? 0 : oldData.Length) - Interlocked.Read(ref others); // no room for both
        var (writer, store) = (new UnpluggedWriter(Space), Store());
        var downloader = new LocalDownloader(Path.Combine(_dir, "dl"), new() { ["kniha.bnl"] = newData });
        await using var queue = new TransferQueue(downloader, writer, store);
        var cancels = true;
        queue.JobChanged += (_, j) =>
        {
            if (cancels && j.State == TransferState.Copying && !File.Exists(path)) j.Cancel();
        };
        var first = await Finished(queue.Enqueue(BookWith("kniha.bnl", newData), _drive, [new PenFileRef("kniha.bnl", "Kniha", oldData.Length)])!);
        Assert.True(first.HasLostOld);
        writer.IsBack = true;

        downloader.Fail = how == Second.Offline;
        downloader.Waits = how is Second.UnpluggedWhileWaiting or Second.CanceledWhileDownloading ? new TaskCompletionSource() : null;
        if (how == Second.StillUnplugged) Directory.Move(_pen, _pen + "-away");
        if (how == Second.NoRoom) Interlocked.Exchange(ref others, 4 << 20);
        var second = queue.EnqueueAgain(first, _drive)!;
        Assert.True(second.HasLostOld);
        if (downloader.Waits is not null)
        {
            for (var i = 0; i < 500 && second.State != TransferState.Downloading; i++) await Task.Delay(10);
            Assert.True(queue.NeedsBackup(first.Backups.Single().Id)); // nobody may delete it now
        }
        if (how == Second.UnpluggedWhileWaiting)
        {
            queue.EndWithoutPen([]);
            queue.EndWithoutPen([_drive]);
        }
        if (how == Second.CanceledWhileDownloading) second.Cancel();
        await Finished(second);
        Assert.True(second.HasLostOld);
        (downloader.Fail, downloader.Waits) = (false, null);
        if (how == Second.StillUnplugged) Directory.Move(_pen + "-away", _pen);
        Interlocked.Exchange(ref others, 0);

        // The third one gets to the pen; it is canceled, and that brings the old version back.
        var third = await Finished(queue.EnqueueAgain(second, _drive)!);
        Assert.Equal((TransferState.Canceled, false), (third.State, third.HasLostOld));
        Assert.Equal(oldData, File.ReadAllBytes(path));

        cancels = false;
        var fourth = await Finished(queue.Enqueue(BookWith("kniha.bnl", newData), _drive, [new PenFileRef("kniha.bnl", "Kniha", oldData.Length)])!);
        Assert.Equal((TransferState.Done, true), (fourth.State, fourth.CanUndo));
    }

    /// <summary>What somebody has restored or deleted meanwhile is not lost any more.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WhatWasLost_IsNotPutBack_WhenItIsOnThePenAgain_OrTheBackupIsGone(bool isRestored)
    {
        var (oldData, newData) = (Data(1, 5 << 20), Data(2, 4 << 20));
        var path = OnPen("Kniha stara.bnl", oldData);
        long? Space(string _) => (2 << 20) + (File.Exists(path) ? 0 : oldData.Length);
        var (writer, store) = (new UnpluggedWriter(Space), Store());
        await using var queue = new TransferQueue(new LocalDownloader(Path.Combine(_dir, "dl"), new() { ["kniha.bnl"] = newData }), writer, store);
        var cancels = true;
        queue.JobChanged += (_, j) =>
        {
            if (cancels && j.State == TransferState.Copying && !File.Exists(path)) j.Cancel();
        };
        var first = await Finished(queue.Enqueue(BookWith("kniha.bnl", newData), _drive, [new PenFileRef("Kniha stara.bnl", "Kniha", oldData.Length)])!);
        Assert.True(first.HasLostOld);
        (writer.IsBack, cancels) = (true, false);

        if (isRestored) OnPen("Kniha stara.bnl", oldData);
        else store.Delete(first.Backups.Select(b => b.Id).ToList());
        var second = await Finished(queue.EnqueueAgain(first, _drive)!);

        Assert.Equal((TransferState.Done, false), (second.State, second.HasLostOld));
        Assert.Equal(isRestored ? 1 : 0, second.Backups.Count); // only what this attempt has removed itself
        Assert.Equal(["kniha.bnl"], Directory.GetFiles(_pen).Select(Path.GetFileName));
    }

    private void Unplug(string where)
    {
        Directory.Move(_pen, _pen + "-away");
        throw new PenUnavailableException("unplugged at " + where);
    }

    private void PlugIn() => Directory.Move(_pen + "-away", _pen);

    /// <summary>The first file of the new version is on the pen and the old one is not; the second file is not there.</summary>
    [Fact]
    public async Task AnUpdateInterruptedBetweenTwoFiles_IsTakenBackWhole_WhenTheNextAttemptFailsAsWell()
    {
        var (old, newA, newB) = (Data(1), Data(2, 90_000), Data(3, 80_000));
        OnPen("a.bnl", old);
        TransferJob? running = null;
        var attempt = 1;
        var writer = new FaultyWriter(new PenWriter(_ => 1L << 40), where =>
        {
            if (attempt == 1 && where == "the start of b.bnl") Unplug(where);
            if (attempt == 2 && where == "writing of b.bnl") running!.Cancel();
        });
        var store = Store();
        await using var queue = new TransferQueue(new LocalDownloader(Path.Combine(_dir, "dl"), new() { ["a.bnl"] = newA, ["b.bnl"] = newB }), writer, store);

        var first = await Finished(queue.Enqueue(TwoFiles(newA, newB), _drive, [new PenFileRef("a.bnl", "Kniha", old.Length)])!);
        Assert.Equal((TransferError.PenGone, true), (first.Error, first.HasLostOld));
        PlugIn();
        Assert.Equal(newA, File.ReadAllBytes(Path.Combine(_pen, "a.bnl")));

        attempt = 2;
        running = queue.EnqueueAgain(first, _drive)!;
        await Finished(running);
        Assert.Equal((TransferState.Canceled, false), (running.State, running.HasLostOld));
        Assert.Equal(["a.bnl"], Directory.GetFiles(_pen).Select(Path.GetFileName));
        Assert.Equal(old, File.ReadAllBytes(Path.Combine(_pen, "a.bnl")));

        // And when it succeeds, it can be undone.
        attempt = 1;
        first = await Finished(queue.EnqueueAgain(running, _drive)!);
        PlugIn();
        attempt = 3;
        var last = await Finished(queue.EnqueueAgain(first, _drive)!);
        Assert.Equal((TransferState.Done, true), (last.State, last.CanUndo));
        Assert.Equal(old, File.ReadAllBytes(store.PathOf(Assert.Single(last.Backups))));
        Assert.Equal(["a.bnl", "b.bnl"], Directory.GetFiles(_pen).Select(Path.GetFileName).Order());
    }

    /// <summary>Each attempt has made its own copy of the same file. "Undo" needs just one of them.</summary>
    [Fact]
    public async Task WhatWasLostTwice_IsPutBackOnce()
    {
        var (old, data) = (Data(1), Data(2, 90_000));
        OnPen("kniha.bnl", old);
        var attempt = 1;
        var writer = new FaultyWriter(new PenWriter(_ => 1L << 40), where =>
        {
            if (where == (attempt switch { 1 => "deleting of kniha.bnl", 2 => "naming of kniha.bnl", _ => "" })) Unplug(where);
        });
        var store = Store();
        await using var queue = new TransferQueue(new LocalDownloader(Path.Combine(_dir, "dl"), new() { ["kniha.bnl"] = data }), writer, store);

        var first = await Finished(queue.Enqueue(BookWith("kniha.bnl", data), _drive, [new PenFileRef("kniha.bnl", "Kniha", old.Length)])!);
        Assert.True(first.HasLostOld); // nobody can tell without the pen
        PlugIn();
        Assert.Single(Directory.GetFiles(_pen, "*.bnl"));

        attempt = 2;
        var second = await Finished(queue.EnqueueAgain(first, _drive)!);
        Assert.True(second.HasLostOld);
        PlugIn();
        Assert.Empty(Directory.GetFiles(_pen, "*.bnl"));

        attempt = 3;
        var job = await Finished(queue.EnqueueAgain(second, _drive)!);

        Assert.Equal((TransferState.Done, false), (job.State, job.HasLostOld));
        Assert.Equal(old, File.ReadAllBytes(store.PathOf(Assert.Single(job.Backups))));
        Assert.Equal(2, store.List().Count);
    }

    /// <summary>Only the size tells the versions apart, and here it does not.</summary>
    [Fact]
    public async Task WhatSomebodyHasRestored_IsNotTakenForAPartOfTheNewVersion_WithTheSameSize()
    {
        var (old, data) = (Data(1), Data(2));
        OnPen("kniha.bnl", old);
        var isUnlucky = true;
        var writer = new FaultyWriter(new PenWriter(_ => 1L << 40), where =>
        {
            if (isUnlucky && where == "naming of kniha.bnl") Unplug(where);
        });
        await using var queue = new TransferQueue(new LocalDownloader(Path.Combine(_dir, "dl"), new() { ["kniha.bnl"] = data }), writer, Store());
        var first = await Finished(queue.Enqueue(BookWith("kniha.bnl", data), _drive, [new PenFileRef("kniha.bnl", "Kniha", old.Length)])!);
        Assert.True(first.HasLostOld);
        PlugIn();
        OnPen("kniha.bnl", old);
        isUnlucky = false;

        var second = await Finished(queue.EnqueueAgain(first, _drive)!);

        Assert.Equal(TransferState.Done, second.State);
        Assert.Single(second.Backups); // only the copy made now, "Undo" needs just one
        Assert.Equal(data, File.ReadAllBytes(Path.Combine(_pen, "kniha.bnl")));
    }

    /// <summary>The device stopped answering, and before the job has learned it, another pen is in the same place.</summary>
    [Fact]
    public async Task TheOldVersion_DoesNotGoToAnotherPen()
    {
        var (oldData, newData) = (Data(1, 5 << 20), Data(2, 4 << 20));
        var path = OnPen("kniha.bnl", oldData);
        var writer = new HangingWriter(_ => (2 << 20) + (File.Exists(path) ? 0 : oldData.Length));
        await using var queue = new TransferQueue(new LocalDownloader(Path.Combine(_dir, "dl"), new() { ["kniha.bnl"] = newData }), writer, Store());
        var job = queue.Enqueue(BookWith("kniha.bnl", newData), _drive, [new PenFileRef("kniha.bnl", "Kniha", oldData.Length)])!;
        await writer.Hangs.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Directory.Move(_pen, _pen + "-A");
        Directory.CreateDirectory(_pen);
        queue.EndWithoutPen([_drive with { Connection = 2 }]);
        await Finished(job);

        Assert.Equal((TransferState.Failed, TransferError.PenGone, true), (job.State, job.Error, job.HasLostOld));
        Assert.Empty(Directory.GetFiles(_pen));
    }

    /// <summary>
    /// The copy is complete and is being checked on this computer. Meanwhile the pen is replaced, and the queue knows it already.
    /// </summary>
    [Theory]
    [InlineData(TransferKind.Delete)]
    [InlineData(TransferKind.Name)]
    public async Task WhatWasInterruptedAfterTheCopy_DoesNotGoOnWithAnotherPen(TransferKind kind)
    {
        const string sound = "Rec/Rec306.wav";
        var mine = Wav(1);
        Directory.CreateDirectory(Path.Combine(_pen, "Rec"));
        OnPen(sound, mine);
        var (queue, store, _) = Queue();
        await using var _q = queue;
        store.Changed += (_, _) =>
        {
            if (Directory.Exists(_pen + "-A")) return;
            Directory.Move(_pen, _pen + "-A");
            Directory.CreateDirectory(Path.Combine(_pen, "Rec"));
            OnPen(sound, Wav(2));
            queue.EndWithoutPen([_drive with { Connection = 2 }]);
        };
        var file = new PenFileRef(sound, "REC306", mine.Length);

        var job = await Finished((kind == TransferKind.Delete ? queue.EnqueueDelete(_drive, file, 1) : queue.EnqueueName(_drive, file, "Babička", "REC306", 1))!);

        Assert.Equal((TransferState.Failed, TransferError.PenGone), (job.State, job.Error));
        Assert.Equal(Wav(2), File.ReadAllBytes(Path.Combine(_pen, sound)));
        Assert.Equal(mine, File.ReadAllBytes(Path.Combine(_pen + "-A", sound)));
        Assert.Empty(store.List()); // nothing was taken away
    }

    /// <summary>A short recording.</summary>
    private static byte[] Wav(int seed)
    {
        using var file = new MemoryStream();
        Sounds.WavFile.WriteHeader(file, 1, 8000, 2_000);
        file.Write(Data(seed, 2_000));
        return file.ToArray();
    }

    /// <summary>
    /// The write that was canceled has just deleted its unfinished file, but on Windows the name is taken as long as an antivirus
    /// reads it. The old version must get to the pen all the same.
    /// </summary>
    [Fact]
    public async Task AnUnfinishedFileThatSomebodyReads_IsNotInTheWayOfTheNextWrite()
    {
        OnPen("kniha.bnl.part", Data(1));
        var source = Path.Combine(_dir, "source");
        File.WriteAllBytes(source, Data(2));
        var reader = new FileStream(Path.Combine(_pen, "kniha.bnl.part"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var done = Task.Delay(500).ContinueWith(_ => reader.Dispose());

        Assert.Equal(WriteOutcome.Written, await new PenWriter(_ => long.MaxValue).WriteAsync(_pen, source, "kniha.bnl", null, null, CancellationToken.None));

        Assert.Equal(Data(2), File.ReadAllBytes(Path.Combine(_pen, "kniha.bnl")));
        await done;
    }

    /// <summary>Writing of the new version never ends when the old one is gone.</summary>
    private sealed class HangingWriter(Func<string, long?> space) : IPenFileWriter
    {
        private readonly PenWriter _inner = new(space);
        public TaskCompletionSource Hangs { get; } = new();

        public async Task<WriteOutcome> WriteAsync(string penRoot, string sourcePath, string fileName, IProgress<long>? progress,
            Action? onVerifying, CancellationToken ct, Func<Task>? makeWay = null, long? reserve = PenWriter.SpaceReserve)
        {
            if (reserve is not null && !File.Exists(Path.Combine(penRoot, fileName)))
            {
                Hangs.TrySetResult();
                await Task.Delay(Timeout.Infinite, ct);
            }
            return await _inner.WriteAsync(penRoot, sourcePath, fileName, progress, onVerifying, ct, makeWay, reserve);
        }

        public Task NameSoundAsync(string penRoot, string path, string name, CancellationToken ct) => _inner.NameSoundAsync(penRoot, path, name, ct);
        public Task DeleteAsync(string penRoot, string fileName, CancellationToken ct) => _inner.DeleteAsync(penRoot, fileName, ct);
        public long? FreeSpace(string penRoot) => _inner.FreeSpace(penRoot);
    }

    [Fact]
    public async Task TryingAgain_AfterTheFileHasChanged_TakesTheOneThatIsThereNow()
    {
        var (seen, now) = (Data(1), Data(2, 70_000));
        OnPen("kniha.bnl", now);
        var (queue, store, _) = Queue();
        await using var _q = queue;
        var first = await Finished(queue.EnqueueDelete(_drive, new PenFileRef("kniha.bnl", "Kniha", seen.Length), seen.Length)!);
        Assert.Equal((TransferError.FileChanged, true), (first.Error, first.HasChangedPen)); // the pen has to be read again

        // Nobody has told the user that yet.
        first = await Finished(queue.EnqueueAgain(first, _drive)!);
        Assert.Equal(TransferError.FileChanged, first.Error);
        Assert.Empty(store.List());

        var second = await Finished(queue.EnqueueAgain(first, _drive, takesChanged: true)!);

        Assert.Equal(TransferState.Done, second.State);
        Assert.Equal(now, File.ReadAllBytes(store.PathOf(Assert.Single(store.List()))));
    }

    [Fact]
    public async Task Restore_CanTakeAnotherName_AndTakesThePlaceOfAnyFile()
    {
        var (song, another) = (Data(1, 5_000), Data(2, 6_000));
        OnPen("Pohadka_o.mp3", song);
        var (queue, store, _) = Queue();
        await using var _q = queue;
        var backup = await store.CreateAsync(_pen, "Pohadka_o.mp3", Deleted, null, CancellationToken.None);
        OnPen("Pohadka_o.mp3", another);

        var renamed = queue.EnqueueRestore(_drive, backup, newFileName: "Pohadka_o2.mp3")!;
        Assert.Null(queue.EnqueueRestore(_drive, backup)); // the same one waits
        Assert.Equal(TransferState.Done, (await Finished(renamed)).State);
        Assert.Equal(song, File.ReadAllBytes(Path.Combine(_pen, "Pohadka_o2.mp3")));
        Assert.Equal(another, File.ReadAllBytes(Path.Combine(_pen, "Pohadka_o.mp3")));

        // "Undo" of an update whose new version is called something else.
        OnPen("nova_1001.bnl", Data(3));
        OnPen("stara.bnl", Data(4));
        var old = await store.CreateAsync(_pen, "stara.bnl", Deleted, null, CancellationToken.None);
        File.Delete(Path.Combine(_pen, "stara.bnl"));
        var undo = await Finished(queue.EnqueueRestore(_drive, old, [new PenFileRef("nova_1001.bnl", "Kniha", Data(3).Length)])!);
        Assert.Equal((TransferState.Done, false), (undo.State, undo.CanUndo));
        Assert.Equal(Data(4), File.ReadAllBytes(Path.Combine(_pen, "stara.bnl")));
        Assert.False(File.Exists(Path.Combine(_pen, "nova_1001.bnl")));
        Assert.Equal(Data(3), File.ReadAllBytes(store.PathOf(Assert.Single(undo.Backups))));
    }

    [Fact]
    public async Task AnotherPenInTheSamePlace_DoesNotGetTheWaitingBooks()
    {
        await using var queue = new TransferQueue(new StandingDownloader(), new PenWriter(_ => long.MaxValue));
        var jobs = new[] { "a.bnl", "b.bnl" }.Select(n => queue.Enqueue(BookWith(n, Data(1)) with { PageUrl = n }, _drive)!).ToList();

        queue.EndWithoutPen([_drive]);
        Assert.Equal(2, queue.Pending.Count);
        queue.EndWithoutPen([_drive with { Connection = 7 }]);

        foreach (var job in jobs) Assert.Equal(TransferError.PenGone, (await Finished(job)).Error);
    }

    /// <summary>The server does not answer.</summary>
    private sealed class StandingDownloader : IBookDownloader
    {
        public async Task<string> GetAsync(BookFile file, IProgress<long>? progress, CancellationToken ct)
        {
            await Task.Delay(Timeout.Infinite, ct);
            return "";
        }
    }

    [Fact]
    public async Task Update_NoRoomForBoth_WriteFails_TheOldVersionComesBack_AlsoToAFullPen()
    {
        var (oldData, newData) = (Data(1, 3 << 20), Data(2, 1 << 20));
        var path = OnPen("kniha.bnl", oldData);

        // The room of the old version has not been counted yet; it is there all the same.
        var (job, _) = await UpdateAsync(newData, new FailingWriter(newData, penSpace: _ => 100));

        Assert.Equal((TransferState.Failed, false), (job.State, job.HasLostOld));
        Assert.Equal(oldData, File.ReadAllBytes(path));
    }

    /// <summary>macOS tells the old number for a moment after a file is deleted.</summary>
    private static Func<string, long?> SpaceCountedLater(string deleted, long before)
    {
        var size = new FileInfo(deleted).Length;
        Stopwatch? gone = null;
        return _ =>
        {
            if (!File.Exists(deleted)) gone ??= Stopwatch.StartNew();
            return before + (gone?.ElapsedMilliseconds > 200 ? size : 0);
        };
    }

    [Fact]
    public async Task Update_NoRoomForBoth_WaitsUntilTheRoomOfTheOldVersionIsCounted()
    {
        var newData = Data(2, 4 << 20);
        var path = OnPen("kniha.bnl", Data(1, 4 << 20));

        var (job, _) = await UpdateAsync(newData, new PenWriter(SpaceCountedLater(path, before: 2 << 20)));

        Assert.Equal((TransferState.Done, TransferError.None), (job.State, job.Error));
        Assert.Equal(newData, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task Upload_RightAfterADeletionThatMadeRoomForIt()
    {
        var old = OnPen("stara.bnl", Data(1, 4 << 20));
        var (queue, _, _) = Queue(new() { ["kniha.bnl"] = Data(2, 4 << 20) }, SpaceCountedLater(old, before: 2 << 20));
        await using var _q = queue;

        queue.EnqueueDelete(_drive, new PenFileRef("stara.bnl", "Stará"), 4 << 20);
        var job = await Finished(queue.Enqueue(BookWith("kniha.bnl", Data(2, 4 << 20)), _drive)!);

        Assert.Equal((TransferState.Done, TransferError.None), (job.State, job.Error));
    }

    [Theory]
    [InlineData(TransferState.Copying)]
    [InlineData(TransferState.Verifying)]
    [InlineData(TransferState.BackingUp)]
    public async Task Update_Canceled_LeavesThePenAsItWas(TransferState when)
    {
        var oldData = Data(1, 3 << 20);
        var path = OnPen("kniha.bnl", oldData);

        var (job, store) = await UpdateAsync(Data(2, 2 << 20), new PenWriter(_ => long.MaxValue), j =>
        {
            // The new version is complete, but the old one is still there, too.
            if (j.State == TransferState.BackingUp) Assert.Equal(2, Directory.GetFiles(_pen).Length);
            if (j.State == when) j.Cancel();
        });

        Assert.Equal(TransferState.Canceled, job.State);
        Assert.Equal([path], Directory.GetFiles(_pen));
        Assert.Equal(oldData, File.ReadAllBytes(path));
        Assert.Empty(store.List());
    }

    [Fact]
    public async Task Update_ToTheNameOfAnotherFile_IsAConflict_AndNothingIsRemoved()
    {
        var (queue, store, _) = Queue(new() { ["kniha-v2.bnl"] = Data(2) });
        await using var _q = queue;
        OnPen("kniha-v1.bnl", Data(1));
        OnPen("kniha-v2.bnl", Data(3)); // nobody knows what this is

        var job = await Finished(queue.Enqueue(BookWith("kniha-v2.bnl", Data(2)), _drive, [new PenFileRef("kniha-v1.bnl", "Kniha")])!);

        Assert.Equal(TransferError.NameConflict, job.Error);
        Assert.Equal(["kniha-v1.bnl", "kniha-v2.bnl"], Directory.GetFiles(_pen).Select(Path.GetFileName).Order());
        Assert.Empty(store.List());
    }

    /// <summary>Somebody has copied books in Finder, or the pen was unplugged right after a transfer.</summary>
    [Fact]
    public async Task WhatMacOsPutsNextToTheFiles_GoesAway_ButNothingElse()
    {
        byte[] sidecar = [0, 5, 0x16, 7, 0, 2, 0, 0];
        OnPen("kniha.bnl", Data(1));
        Directory.CreateDirectory(Path.Combine(_pen, "Rec"));
        foreach (var name in new[] { "._kniha.bnl", "._pryc.bnl", "._pisnicka.mp3", "Rec/._Rec306.wav", "._foto.jpg" }) OnPen(name, sidecar);
        OnPen("._moje.bnl", Data(2)); // only called so
        OnPen("._kratka.bnl", [0]);
        var (queue, _, _) = Queue(new() { ["jina.bnl"] = Data(3) });
        await using var _q = queue;

        Assert.Equal(TransferState.Done, (await Finished(queue.Enqueue(BookWith("jina.bnl", Data(3)), _drive)!)).State);

        Assert.Equal(["._foto.jpg", "._kratka.bnl", "._moje.bnl", "jina.bnl", "kniha.bnl"], Directory.GetFiles(_pen).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Empty(Directory.GetFiles(Path.Combine(_pen, "Rec")));
    }

    [Fact]
    public async Task WhatAnInterruptedWriteLeft_IsCleanedUp_BeforeThereIsNoRoomForIt()
    {
        var data = Data(1);
        var leftover = OnPen("jina.bnl.part", Data(2, 50_000));
        OnPen("poznamky.part", [1]); // not from here
        Directory.CreateDirectory(Path.Combine(_pen, "Rec"));
        var sound = OnPen("Rec/Rec306.wav.part", [1]);
        var (queue, _, _) = Queue(new() { ["kniha.bnl"] = data },
            _ => PenWriter.SpaceReserve + data.Length - (File.Exists(leftover) ? 50_000 : 0));
        await using var _q = queue;

        var job = await Finished(queue.Enqueue(BookWith("kniha.bnl", data), _drive)!);

        Assert.Equal(TransferState.Done, job.State);
        Assert.Equal(["kniha.bnl", "poznamky.part"], Directory.GetFiles(_pen).Select(Path.GetFileName).Order());
        Assert.False(File.Exists(sound));
    }

    [Theory]
    [InlineData(99_999, false)] // not even without the old version
    [InlineData(100_000, true)] // without the old version it does
    public async Task ABookThatDoesNotFit_IsNotEvenDownloaded(long free, bool fits)
    {
        var (oldData, newData) = (Data(1, 100_000), Data(2, 200_000));
        var oldPath = OnPen("kniha-v1.bnl", oldData);
        var (queue, _, downloader) = Queue(new() { ["kniha-v2.bnl"] = newData },
            _ => PenWriter.SpaceReserve + free + (File.Exists(oldPath) ? 0 : oldData.Length));
        await using var _q = queue;

        var job = await Finished(queue.Enqueue(BookWith("kniha-v2.bnl", newData), _drive,
            [new PenFileRef("kniha-v1.bnl", "Kniha")])!);

        Assert.Equal(fits ? TransferError.None : TransferError.NoSpaceOnPen, job.Error);
        Assert.Equal(fits, downloader.Downloads > 0);
        Assert.Equal(fits ? newData : oldData, File.ReadAllBytes(Assert.Single(Directory.GetFiles(_pen))));
    }

    [Fact]
    public async Task ABookThatIsOnAFullPenAlready_IsNoError()
    {
        var data = Data(1);
        OnPen("kniha.bnl", data);
        var (queue, _, _) = Queue(new() { ["kniha.bnl"] = data }, _ => 0);
        await using var _q = queue;

        var job = await Finished(queue.Enqueue(BookWith("kniha.bnl", data), _drive)!);

        Assert.Equal((TransferState.Done, true), (job.State, job.AlreadyPresent));
    }

    [Fact]
    public async Task Update_NoRoomForBoth_RemovesOldFirst()
    {
        var newData = Data(2);
        var oldPath = OnPen("kniha-v1.bnl", Data(1));
        // The pen only has room for the new version once the old one is gone.
        var (queue, _, _) = Queue(new() { ["kniha-v2.bnl"] = newData },
            _ => PenWriter.SpaceReserve + (File.Exists(oldPath) ? 0 : newData.Length));
        await using var _q = queue;

        var job = await Finished(queue.Enqueue(BookWith("kniha-v2.bnl", newData), _drive,
            [new PenFileRef("kniha-v1.bnl", "Kniha")])!);

        Assert.Equal(TransferState.Done, job.State);
        Assert.Equal(["kniha-v2.bnl"], Directory.GetFiles(_pen).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Restore_AlreadyPresent_Conflict_AndDamagedBackup()
    {
        var data = Data(1);
        OnPen("kniha.bnl", data);
        var (queue, store, _) = Queue();
        await using var _q = queue;
        var backup = await store.CreateAsync(_pen, "kniha.bnl", Deleted, null, CancellationToken.None);

        var same = await Finished(queue.EnqueueRestore(_drive, backup)!);
        Assert.True(same.AlreadyPresent);

        OnPen("kniha.bnl", Data(2));
        var conflict = await Finished(queue.EnqueueRestore(_drive, backup)!);
        Assert.Equal(TransferError.NameConflict, conflict.Error);

        File.Delete(Path.Combine(_pen, "kniha.bnl"));
        File.WriteAllBytes(store.PathOf(backup), Data(3, data.Length));
        var damaged = await Finished(queue.EnqueueRestore(_drive, backup)!);
        Assert.Equal(TransferError.BackupDamaged, damaged.Error);
        File.Delete(store.PathOf(backup));
        Assert.Equal(TransferError.BackupDamaged, (await Finished(queue.EnqueueRestore(_drive, backup)!)).Error);
        Assert.False(File.Exists(Path.Combine(_pen, "kniha.bnl")));
    }

    [Fact]
    public async Task QueueWithoutBackups_RefusesDelete()
    {
        await using var queue = new TransferQueue(new LocalDownloader(_dir, []), new PenWriter());
        Assert.Throws<InvalidOperationException>(() =>
            queue.EnqueueDelete(_drive, new PenFileRef("a.bnl", "A"), 1));
    }

    // --- Which older files an update replaces --------------------------------------------------

    [Fact]
    public void ReplaceableOlderFiles_SameFileUnderSeveralBooks_CountsAsOne()
    {
        static BookFile Shared() => new() { FileName = "pohadkove-uceni_2951.bnl", Url = "https://example.test/p", Sha256 = "aa" };
        static Book B(string id, BookFile file) => new() { Id = id, Title = id, PageUrl = "https://example.test/" + id, Files = [file] };
        var book = B("pohadkove-uceni", Shared());
        var bundle = B("albi-tuzka-a-pohadkove-uceni", Shared());
        var other = B("jina-kniha", new BookFile { FileName = "jina.bnl", Url = "https://example.test/j", Sha256 = "bb" });
        var old = new PenFile("Pohadkove uceni.bnl", 1, DateTimeOffset.UnixEpoch);
        var mixed = new PenFile("mixed.bnl", 1, DateTimeOffset.UnixEpoch);

        var result = PenCatalogMatcher.ReplaceableOlderFiles(
        [
            new PenFileMatch(old, MatchKind.Older, [bundle, book]),
            new PenFileMatch(mixed, MatchKind.Older, [book, other]),
        ]);

        Assert.Equal(["Pohadkove uceni.bnl"], result[book.Key].Select(f => f.Name));
        Assert.Equal(["Pohadkove uceni.bnl"], result[bundle.Key].Select(f => f.Name));
        Assert.False(result.ContainsKey(other.Key));
    }

    [Fact]
    public void ReplaceableOlderFiles_OnlyUnambiguousOlderVersions()
    {
        static Book B(string id) => new() { Id = id, Title = id, PageUrl = "https://example.test/" + id, Files = [] };
        static PenFile F(string name) => new(name, 1, DateTimeOffset.UnixEpoch);
        PenFileMatch[] matches =
        [
            new(F("a-old.bnl"), MatchKind.Older, [B("a")]),
            new(F("a-older.bnl"), MatchKind.Older, [B("a")], Duplicate: true),
            new(F("maybe.bnl"), MatchKind.Older, [B("b"), B("c")]),
            new(F("b.bnl"), MatchKind.Current, [B("b")]),
            new(F("x.bnl"), MatchKind.Unknown, []),
        ];

        var result = PenCatalogMatcher.ReplaceableOlderFiles(matches);

        Assert.Equal([B("a").Key], result.Keys);
        Assert.Equal(["a-old.bnl", "a-older.bnl"], result[B("a").Key].Select(f => f.Name));
    }
}

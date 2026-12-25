using System.Security.Cryptography;
using PenShelf.App.ViewModels;
using PenShelf.Core;
using PenShelf.Core.Backups;
using PenShelf.Core.Catalog;
using PenShelf.Core.Library;
using PenShelf.Core.Pen;
using PenShelf.Core.Transfers;

namespace PenShelf.App.UnitTests;

/// <summary>What failed is tried again on the right pen only, and it is not forgotten too early. Folders are the pens.</summary>
public sealed class FailedJobsTests : IAsyncDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "penshelf-failed-" + Guid.NewGuid().ToString("N"));
    private readonly Drives _drives = new();
    private readonly PenWatcher _watcher;
    private readonly BackupStore _store;
    private readonly Downloader _downloader;
    private readonly Writer _writer = new();
    private readonly TransferQueue _queue;
    private readonly FailedJobs _failed;

    private static readonly byte[] New = Data(1, 50_000), Old = Data(2, 40_000);
    private static readonly Book Book = new()
    {
        Id = "kniha", Title = "Kniha", PageUrl = "kniha",
        Files = [new BookFile { FileName = "kniha.bnl", Url = "u", Size = New.Length, Sha256 = Convert.ToHexStringLower(SHA256.HashData(New)) }],
    };

    public FailedJobsTests()
    {
        _watcher = new PenWatcher(_drives, TimeSpan.FromHours(1));
        _store = new BackupStore(new AppPaths(Path.Combine(_dir, "app")), freeSpace: _ => long.MaxValue);
        _downloader = new Downloader(Path.Combine(_dir, "dl"));
        _queue = new TransferQueue(_downloader, _writer, _store);
        _failed = new FailedJobs(_queue, _watcher.Find);
        _watcher.PensChanged += (_, pens) => _queue.EndWithoutPen(pens);
    }

    public async ValueTask DisposeAsync()
    {
        await _queue.DisposeAsync();
        await _watcher.DisposeAsync();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static byte[] Data(int seed, int length)
    {
        var data = new byte[length];
        new Random(seed).NextBytes(data);
        return data;
    }

    private sealed class Drives : IDriveProvider
    {
        public List<DriveSnapshot> There { get; } = [];
        public IReadOnlyList<DriveSnapshot> GetDrives() => There.ToList();
    }

    private sealed class Downloader(string dir) : IBookDownloader
    {
        public bool IsOffline { get; set; }

        public async Task<string> GetAsync(BookFile file, IProgress<long>? progress, CancellationToken ct)
        {
            if (IsOffline) throw new DownloadFailedException("offline");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, Guid.NewGuid().ToString("N"));
            await File.WriteAllBytesAsync(path, New, ct);
            return path;
        }
    }

    /// <summary>The pen can be unplugged when the old version is gone and the new one has no name yet.</summary>
    private sealed class Writer : IPenFileWriter
    {
        private readonly PenWriter _inner = new(_ => long.MaxValue);
        public bool LosesOld { get; set; }
        /// <summary>Nothing is written until this completes.</summary>
        public TaskCompletionSource? Holds { get; set; }

        public async Task<WriteOutcome> WriteAsync(string penRoot, string sourcePath, string fileName, IProgress<long>? progress,
            Action? onVerifying, CancellationToken ct, Func<Task>? makeWay = null, long? reserve = PenWriter.SpaceReserve)
        {
            if (Holds is { } holds) await holds.Task.WaitAsync(ct);
            if (LosesOld && reserve is null) throw new PenUnavailableException("unplugged");
            if (LosesOld && makeWay is { } way)
                makeWay = async () =>
                {
                    await way();
                    throw new PenUnavailableException("unplugged");
                };
            return await _inner.WriteAsync(penRoot, sourcePath, fileName, progress, onVerifying, ct, makeWay, reserve);
        }

        public Task NameSoundAsync(string penRoot, string path, string name, CancellationToken ct) => _inner.NameSoundAsync(penRoot, path, name, ct);
        public Task DeleteAsync(string penRoot, string fileName, CancellationToken ct) => _inner.DeleteAsync(penRoot, fileName, ct);
        public long? FreeSpace(string penRoot) => _inner.FreeSpace(penRoot);
    }

    private async Task<PenDrive> PlugInAsync(string place, string label = "ALBI", long size = 16_000_000_000)
    {
        var root = Path.Combine(_dir, place);
        Directory.CreateDirectory(root);
        _drives.There.Add(new DriveSnapshot(root, label, DriveType.Removable, true, size, size));
        await _watcher.CheckNowAsync();
        return _watcher.Current.FirstOrDefault(p => p.Root == root) ?? new PenDrive(root, label, size, size);
    }

    private async Task UnplugAsync(string place)
    {
        var root = Path.Combine(_dir, place);
        _drives.There.RemoveAll(d => d.Root == root);
        if (Directory.Exists(root)) Directory.Move(root, root + "-" + Guid.NewGuid().ToString("N"));
        await _watcher.CheckNowAsync();
    }

    private async Task<TransferJob> EndOfAsync(TransferJob? job)
    {
        Assert.NotNull(job);
        for (var i = 0; i < 1000 && !job.IsFinished; i++) await Task.Delay(10);
        Assert.True(job.IsFinished);
        _failed.Finished(job);
        return job;
    }

    private async Task RetryAsync()
    {
        _failed.Retry();
        for (var i = 0; i < 1000 && _queue.Pending.Count > 0; i++) await Task.Delay(10);
        foreach (var job in _queue.TakeEnded()) _failed.Finished(job);
    }

    private static string FilesOn(PenDrive pen) => string.Join(", ", Directory.GetFiles(pen.Root).Select(Path.GetFileName));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnotherPen_ConnectedNextToTheRightOne_IsNotTheRightOne(bool isDeletion)
    {
        var right = await PlugInAsync("ALBI");
        File.WriteAllBytes(Path.Combine(right.Root, "kniha.bnl"), Old);
        _downloader.IsOffline = true;
        var seen = new PenFileRef("kniha.bnl", "Kniha", isDeletion ? Old.Length + 1 : Old.Length);
        var job = await EndOfAsync(isDeletion ? _queue.EnqueueDelete(right, seen, 1) : _queue.Enqueue(Book, right, [seen]));
        Assert.Equal(isDeletion ? TransferError.FileChanged : TransferError.Download, job.Error);
        _downloader.IsOffline = false;

        var other = await PlugInAsync("ALBI 1"); // the pen of the other child, with the same book
        File.WriteAllBytes(Path.Combine(other.Root, "kniha.bnl"), Old);
        await UnplugAsync("ALBI");
        await RetryAsync();
        Assert.Equal(Old, File.ReadAllBytes(Path.Combine(other.Root, "kniha.bnl")));
        Assert.Equal([job], _failed.All);
        Assert.True(_failed.WaitsForPen(job)); // so the user learns why nothing has happened

        // It comes back, in the place of the other one.
        await UnplugAsync("ALBI 1");
        var back = await PlugInAsync("ALBI 1");
        File.WriteAllBytes(Path.Combine(back.Root, "kniha.bnl"), Old);
        Assert.False(_failed.WaitsForPen(job));
        await RetryAsync();
        Assert.Empty(_failed.All);
        if (isDeletion) Assert.Equal("", FilesOn(back));
        else Assert.Equal(New, File.ReadAllBytes(Path.Combine(back.Root, "kniha.bnl")));
    }

    /// <summary>On Windows a flash disk may get the letter of the pen, and somebody may have copies of the books on it.</summary>
    [Fact]
    public async Task ADiskThatIsNoPen_IsLeftAlone()
    {
        var pen = await PlugInAsync("E");
        await UnplugAsync("E");
        var job = await EndOfAsync(_queue.EnqueueDelete(pen, new PenFileRef("kniha.bnl", "Kniha", Old.Length), Old.Length));
        Assert.Equal(TransferError.PenGone, job.Error);

        var disk = await PlugInAsync("E", label: "FLASH");
        File.WriteAllBytes(Path.Combine(disk.Root, "kniha.bnl"), Old);
        await RetryAsync();

        Assert.Equal("kniha.bnl", FilesOn(disk));
        Assert.Equal([job], _failed.All);
    }

    [Fact]
    public async Task APenOfAnotherSize_IsNotTheRightOne()
    {
        var pen = await PlugInAsync("ALBI");
        _downloader.IsOffline = true;
        var job = await EndOfAsync(_queue.Enqueue(Book, pen));
        _downloader.IsOffline = false;
        await UnplugAsync("ALBI");
        var other = await PlugInAsync("ALBI", size: 8_000_000_000);

        await RetryAsync();

        Assert.Equal("", FilesOn(other));
        Assert.Equal([job], _failed.All);
    }

    [Fact]
    public async Task WhatIsLost_IsToldUntilTheBookIsThereAgain()
    {
        var pen = await PlugInAsync("ALBI");
        File.WriteAllBytes(Path.Combine(pen.Root, "kniha.bnl"), Old);
        _writer.LosesOld = true;
        var first = await EndOfAsync(_queue.Enqueue(Book, pen, [new PenFileRef("kniha.bnl", "Kniha", Old.Length)]));
        Assert.True(first.HasLostOld);
        _writer.LosesOld = false;

        // Ordered from the card of the book instead of "Try again", which knows nothing about the old version.
        _downloader.IsOffline = true;
        var second = await EndOfAsync(_queue.Enqueue(Book, pen));
        Assert.Equal([second], _failed.All); // told once
        Assert.True(second.HasLostOld);

        // The same book on another pen does not help this one.
        _downloader.IsOffline = false;
        var other = await PlugInAsync("ALBI 1");
        Assert.Equal(TransferState.Done, (await EndOfAsync(_queue.Enqueue(Book, other))).State);
        Assert.Equal([second], _failed.All);

        var canceled = _queue.Enqueue(Book, pen)!;
        canceled.Cancel();
        await EndOfAsync(canceled);
        Assert.Contains(second, _failed.All);

        await RetryAsync();
        Assert.Empty(_failed.All);
        Assert.Equal(New, File.ReadAllBytes(Path.Combine(pen.Root, "kniha.bnl")));
        Assert.Equal(Old, File.ReadAllBytes(_store.PathOf(Assert.Single(_store.List()))));
    }

    /// <summary>The pen plays songs in the order in which they got to it.</summary>
    [Fact]
    public async Task EverythingIsTriedAgain_InTheOriginalOrder()
    {
        var pen = await PlugInAsync("ALBI");
        _downloader.IsOffline = true;
        Book Named(string id) => Book with { Id = id, PageUrl = id, Files = [Book.Files[0] with { FileName = id + ".bnl" }] };
        var jobs = new[] { "c", "a", "b" }.Select(id => _queue.Enqueue(Named(id), pen)!).ToList();
        foreach (var job in jobs.AsEnumerable().Reverse()) await EndOfAsync(job); // told in another order
        _downloader.IsOffline = false;

        var again = new List<string>();
        _queue.JobChanged += (_, j) =>
        {
            if (j.State == TransferState.Done) lock (again) again.Add(j.Title + j.Book!.Id);
        };
        await RetryAsync();

        Assert.Equal(["Knihac", "Knihaa", "Knihab"], again.Distinct());
    }

    [Fact]
    public async Task ACanceledAttempt_ThatStillHasTheOldVersionToPutBack_Waits()
    {
        var pen = await PlugInAsync("ALBI");
        File.WriteAllBytes(Path.Combine(pen.Root, "kniha.bnl"), Old);
        _writer.LosesOld = true;
        await EndOfAsync(_queue.Enqueue(Book, pen, [new PenFileRef("kniha.bnl", "Kniha", Old.Length)]));
        _writer.LosesOld = false;

        // Canceled before its turn has come, so it could not put anything back.
        _writer.Holds = new TaskCompletionSource();
        var other = Book with { Id = "jina", PageUrl = "jina", Files = [Book.Files[0] with { FileName = "jina.bnl" }] };
        var running = _queue.Enqueue(other, pen)!;
        _failed.Retry();
        Assert.Empty(_failed.All);
        var again = _queue.Pending.Single(j => j != running);
        again.Cancel();
        await EndOfAsync(again);
        Assert.Equal((TransferState.Canceled, true), (again.State, again.HasLostOld));
        Assert.Equal([again], _failed.All);

        _writer.Holds.SetResult();
        await EndOfAsync(running);
        await RetryAsync();
        Assert.Empty(_failed.All);
        Assert.Equal("jina.bnl, kniha.bnl", string.Join(", ", FilesOn(pen).Split(", ").Order()));
    }
}

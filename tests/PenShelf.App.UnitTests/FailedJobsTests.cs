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
        /// <summary>The download takes until this completes.</summary>
        public TaskCompletionSource? Holds { get; set; }

        public async Task<string> GetAsync(BookFile file, IProgress<long>? progress, CancellationToken ct)
        {
            if (Holds is { } holds) await holds.Task.WaitAsync(ct);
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
        /// <summary>What happens when a file with this name is just going to be copied to the pen, and nothing there has changed yet.</summary>
        public Func<string, Task>? Meanwhile { get; set; }

        public async Task<WriteOutcome> WriteAsync(string penRoot, string sourcePath, string fileName, IProgress<long>? progress,
            Action? onVerifying, CancellationToken ct, Func<Task>? makeWay = null, long? reserve = PenWriter.SpaceReserve)
        {
            if (Holds is { } holds) await holds.Task.WaitAsync(ct);
            if (Meanwhile is { } happens && reserve is not null) await happens(fileName);
            ct.ThrowIfCancellationRequested();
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

    /// <param name="books">"kniha.bnl" is the old version of <see cref="Book"/>, the others are whatever else is on that pen.</param>
    private async Task<PenDrive> PlugInAsync(string place, string label = "ALBI", long size = 16_000_000_000, params string[] books)
    {
        var root = Path.Combine(_dir, place);
        Directory.CreateDirectory(root);
        foreach (var name in books) File.WriteAllBytes(Path.Combine(root, name), name == "kniha.bnl" ? Old : Data(name.Length, 100 + name.Length));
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

    private static async Task<TransferJob> WaitAsync(TransferJob? job)
    {
        Assert.NotNull(job);
        for (var i = 0; i < 1000 && !job.IsFinished; i++) await Task.Delay(10);
        Assert.True(job.IsFinished);
        return job;
    }

    private async Task<TransferJob> EndOfAsync(TransferJob? job)
    {
        _failed.Finished(await WaitAsync(job));
        return job!;
    }

    /// <summary>The pens the user was asked about.</summary>
    private readonly List<PenDrive> _asked = [];
    private Func<PenDrive, bool> _isRightPen = _ => false;

    private async Task RetryAsync()
    {
        await _failed.RetryAsync((_, pen) =>
        {
            _asked.Add(pen);
            return Task.FromResult(_isRightPen(pen));
        });
        for (var i = 0; i < 1000 && _queue.Pending.Count > 0; i++) await Task.Delay(10);
        foreach (var job in _queue.TakeEnded()) _failed.Finished(job);
    }

    private static string FilesOn(PenDrive pen) => string.Join(", ", Directory.GetFiles(pen.Root).Select(Path.GetFileName));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnotherPen_ConnectedNextToTheRightOne_IsNotTheRightOne(bool isDeletion)
    {
        var right = await PlugInAsync("ALBI", books: ["kniha.bnl", "vlaky.bnl"]);
        _downloader.IsOffline = true;
        var seen = new PenFileRef("kniha.bnl", "Kniha", isDeletion ? Old.Length + 1 : Old.Length);
        var job = await EndOfAsync(isDeletion ? _queue.EnqueueDelete(right, seen, 1) : _queue.Enqueue(Book, right, [seen]));
        Assert.Equal(isDeletion ? TransferError.FileChanged : TransferError.Download, job.Error);
        _downloader.IsOffline = false;

        var other = await PlugInAsync("ALBI 1", books: ["kniha.bnl", "vlaky.bnl"]); // the pen of the other child, with the same books
        await UnplugAsync("ALBI");
        await RetryAsync();
        Assert.Equal(Old, File.ReadAllBytes(Path.Combine(other.Root, "kniha.bnl")));
        Assert.Equal([job], _failed.All);
        Assert.True(_failed.WaitsForPen(job)); // so the user learns why nothing has happened

        // It comes back, in the place of the other one.
        await UnplugAsync("ALBI 1");
        var back = await PlugInAsync("ALBI 1", books: ["kniha.bnl", "vlaky.bnl"]);
        Assert.False(_failed.WaitsForPen(job));
        await RetryAsync();
        Assert.Empty(_failed.All);
        Assert.Empty(_asked); // it is known by its books
        if (isDeletion) Assert.Equal("vlaky.bnl", FilesOn(back));
        else Assert.Equal(New, File.ReadAllBytes(Path.Combine(back.Root, "kniha.bnl")));
    }

    /// <summary>One cable, two pens, one after the other. The system does not see any difference.</summary>
    [Theory]
    [InlineData("kniha.bnl,vlaky.bnl", "kniha.bnl,doprava.bnl")]
    [InlineData("kniha.bnl", "kniha.bnl")] // there is nothing to go by
    public async Task APenWithOtherBooks_IsUsedOnlyWhenTheUserSaysThatItIsTheRightOne(string books, string otherBooks)
    {
        var mine = await PlugInAsync("ALBI", books: books.Split(','));
        await WaitAsync(_queue.EnqueueDelete(mine, new PenFileRef("kniha.bnl", "Kniha", 1), 1)); // somebody has seen what is there
        await UnplugAsync("ALBI");
        var job = await EndOfAsync(_queue.EnqueueDelete(mine, new PenFileRef("kniha.bnl", "Kniha", Old.Length), Old.Length));
        Assert.Equal(TransferError.PenGone, job.Error);
        var other = await PlugInAsync("ALBI", books: otherBooks.Split(','));

        await RetryAsync();
        Assert.Equal((1, true), (_asked.Count, File.Exists(Path.Combine(other.Root, "kniha.bnl"))));
        Assert.Equal([job], _failed.All);
        Assert.False(_failed.WaitsForPen(job)); // there is a pen, only not the right one

        _isRightPen = _ => true;
        await RetryAsync();
        Assert.Equal((2, false), (_asked.Count, File.Exists(Path.Combine(other.Root, "kniha.bnl"))));
        Assert.Empty(_failed.All);
    }

    /// <summary>Unplugged while the question was on the screen.</summary>
    [Fact]
    public async Task APenThatGoesAwayBeforeTheAnswer_IsNotUsed_NorTheNextOneInItsPlace()
    {
        var mine = await PlugInAsync("ALBI", books: ["kniha.bnl", "vlaky.bnl"]);
        await UnplugAsync("ALBI");
        var job = await EndOfAsync(_queue.EnqueueDelete(mine, new PenFileRef("kniha.bnl", "Kniha", Old.Length), Old.Length));
        await PlugInAsync("ALBI", books: ["kniha.bnl", "doprava.bnl"]);

        await _failed.RetryAsync(async (_, _) =>
        {
            await UnplugAsync("ALBI");
            await PlugInAsync("ALBI", books: ["kniha.bnl", "atlas.bnl"]);
            return true;
        });

        Assert.Equal([job], _failed.All);
        Assert.Empty(_queue.Pending);
        Assert.Contains("kniha.bnl", FilesOn(_watcher.Current.Single()));
    }

    /// <summary>
    /// The transfer has failed before it did anything, so the book it was about has to be there when the pen comes back. The pen of the
    /// other child differs only in that it has never had it.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task APenWithoutTheBook_IsNotTheOneThatHasIt(bool isDeletion)
    {
        var mine = await PlugInAsync("ALBI", books: ["kniha.bnl", "vlaky.bnl", "atlas.bnl"]);
        _downloader.IsOffline = true;
        var seen = new PenFileRef("kniha.bnl", "Kniha", isDeletion ? 1 : Old.Length);
        var job = await EndOfAsync(isDeletion ? _queue.EnqueueDelete(mine, seen, 1) : _queue.Enqueue(Book, mine, [seen]));
        _downloader.IsOffline = false;
        for (var i = 0; i < 100 && _queue.Pending.Count > 0; i++) await Task.Delay(10);
        await UnplugAsync("ALBI");
        var other = await PlugInAsync("ALBI", books: ["vlaky.bnl", "atlas.bnl"]);

        await RetryAsync();

        Assert.Equal([other], _asked);
        Assert.Equal([job], _failed.All);
        Assert.Equal("atlas.bnl, vlaky.bnl", string.Join(", ", FilesOn(other).Split(", ").Order()));
    }

    public enum Moment { Downloading, Copying, CopyingAndExchanged }

    /// <summary>
    /// The cable comes loose when the book is only being downloaded, or copied under another name, so nothing has changed on the pen yet.
    /// Perhaps the other pen is in its place even before the transfer notices.
    /// </summary>
    [Theory]
    [InlineData(Moment.Downloading)]
    [InlineData(Moment.Copying)]
    [InlineData(Moment.CopyingAndExchanged)]
    public async Task APenUnpluggedBeforeAnythingHasChanged_HasToHaveTheBookWhenItIsBack(Moment moment)
    {
        var mine = await PlugInAsync("ALBI", books: ["kniha.bnl", "vlaky.bnl", "atlas.bnl"]);
        async Task ExchangeAsync()
        {
            await UnplugAsync("ALBI");
            await PlugInAsync("ALBI", books: ["vlaky.bnl", "atlas.bnl"]);
        }
        if (moment == Moment.Downloading) _downloader.Holds = new TaskCompletionSource();
        if (moment == Moment.Copying) _writer.Holds = new TaskCompletionSource();
        if (moment == Moment.CopyingAndExchanged) _writer.Meanwhile = _ => ExchangeAsync();
        var job = _queue.Enqueue(Book, mine, [new PenFileRef("kniha.bnl", "Kniha", Old.Length)])!;
        if (moment != Moment.CopyingAndExchanged)
        {
            for (var i = 0; i < 500 && job.State != (moment == Moment.Downloading ? TransferState.Downloading : TransferState.Copying); i++) await Task.Delay(10);
            await ExchangeAsync();
        }
        await EndOfAsync(job);
        Assert.Equal((TransferError.PenGone, false), (job.Error, job.HasLostOld));
        (_downloader.Holds, _writer.Holds, _writer.Meanwhile) = (null, null, null);
        var other = _watcher.Current.Single();

        await RetryAsync();

        Assert.Equal([other], _asked);
        Assert.Equal([job], _failed.All);
        Assert.Equal("atlas.bnl, vlaky.bnl", string.Join(", ", FilesOn(other).Split(", ").Order()));
    }

    /// <summary>The question makes the user look at the pen: it is the wrong one, so they connect the right one and say "Yes, try again".</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhenThePensAreExchangedDuringTheQuestion_TheRightOneIsUsed(bool isTheWrongOneLeftThere)
    {
        var mine = await PlugInAsync("ALBI", books: ["kniha.bnl", "vlaky.bnl"]);
        _downloader.IsOffline = true;
        await EndOfAsync(_queue.Enqueue(Book, mine, [new PenFileRef("kniha.bnl", "Kniha", Old.Length)]));
        await UnplugAsync("ALBI");
        var wrong = await PlugInAsync("ALBI", books: ["kniha.bnl", "doprava.bnl"]);
        PenDrive? right = null;
        await _failed.RetryAsync(async (_, pen) =>
        {
            _asked.Add(pen);
            if (!isTheWrongOneLeftThere) await UnplugAsync("ALBI");
            right = await PlugInAsync(isTheWrongOneLeftThere ? "ALBI 1" : "ALBI", books: ["kniha.bnl", "vlaky.bnl"]);
            _failed.PensChanged();
            await Task.Delay(200);
            return true;
        });
        for (var i = 0; i < 1000 && _queue.Pending.Count > 0; i++) await Task.Delay(10);
        foreach (var job in _queue.TakeEnded()) _failed.Finished(job); // still offline
        Assert.Equal(right!.Connection, Assert.Single(_failed.All).Pen.Connection);

        // Later the wrong one is there alone again, and it is still the wrong one.
        await UnplugAsync(isTheWrongOneLeftThere ? "ALBI 1" : "ALBI");
        if (!isTheWrongOneLeftThere) wrong = await PlugInAsync("ALBI", books: ["kniha.bnl", "doprava.bnl"]);
        _failed.PensChanged();
        _downloader.IsOffline = false;
        await RetryAsync();
        Assert.Equal(Old, File.ReadAllBytes(Path.Combine(wrong.Root, "kniha.bnl")));
        Assert.Single(_failed.All);

        right = await PlugInAsync("ALBI 2", books: ["kniha.bnl", "vlaky.bnl"]);
        await RetryAsync();
        Assert.Equal(New, File.ReadAllBytes(Path.Combine(right.Root, "kniha.bnl")));
        Assert.Empty(_failed.All);
    }

    /// <summary>The pen does not answer at first, so the user is asked, and before they have read the question it is clear.</summary>
    [Fact]
    public async Task APenRecognizedDuringTheQuestion_IsUsed()
    {
        var mine = await PlugInAsync("ALBI", books: ["kniha.bnl", "vlaky.bnl"]);
        _downloader.IsOffline = true;
        await EndOfAsync(_queue.Enqueue(Book, mine, [new PenFileRef("kniha.bnl", "Kniha", Old.Length)]));
        _downloader.IsOffline = false;
        await UnplugAsync("ALBI");
        var back = await PlugInAsync("ALBI", books: ["kniha.bnl", "vlaky.bnl"]);
        Directory.Move(back.Root, back.Root + "-sleeps");

        await _failed.RetryAsync(async (_, _) =>
        {
            Directory.Move(back.Root + "-sleeps", back.Root);
            _failed.PensChanged();
            await Task.Delay(200);
            return true;
        });

        for (var i = 0; i < 1000 && _queue.Pending.Count > 0; i++) await Task.Delay(10);
        Assert.Equal(New, File.ReadAllBytes(Path.Combine(back.Root, "kniha.bnl")));
    }

    /// <summary>Neither of them can be recognized, so the user has to say which one it is, and only once.</summary>
    [Fact]
    public async Task WithTwoPens_TheUserIsAskedAboutEach_AndTheAnswerIsRemembered()
    {
        var mine = await PlugInAsync("ALBI", books: ["kniha.bnl"]);
        _downloader.IsOffline = true;
        await EndOfAsync(_queue.Enqueue(Book, mine, [new PenFileRef("kniha.bnl", "Kniha", Old.Length)]));
        await UnplugAsync("ALBI");
        var other = await PlugInAsync("ALBI", books: ["kniha.bnl"]);
        mine = await PlugInAsync("ALBI 1", books: ["kniha.bnl"]);
        _isRightPen = pen => pen.Root == mine.Root;

        await RetryAsync(); // still offline
        Assert.Equal([other, mine], _asked);
        Assert.Equal(mine.Connection, Assert.Single(_failed.All).Pen.Connection);

        _downloader.IsOffline = false;
        await RetryAsync();
        Assert.Equal(2, _asked.Count);
        Assert.Empty(_failed.All);
        Assert.Equal((Old.Length, New.Length), (new FileInfo(Path.Combine(other.Root, "kniha.bnl")).Length, new FileInfo(Path.Combine(mine.Root, "kniha.bnl")).Length));
    }

    /// <summary>Another book gets to the pen between two connections, so it is not like it was when the transfer failed.</summary>
    [Fact]
    public async Task APen_IsRecognizedByWhatItWasLikeTheLastTime()
    {
        var mine = await PlugInAsync("ALBI", books: ["kniha.bnl", "vlaky.bnl"]);
        _writer.LosesOld = true;
        var lost = await EndOfAsync(_queue.Enqueue(Book, mine, [new PenFileRef("kniha.bnl", "Kniha", Old.Length)]));
        _writer.LosesOld = false;
        await UnplugAsync("ALBI");
        var second = await PlugInAsync("ALBI", books: ["vlaky.bnl"]);
        await _failed.LookForLostAsync(second, PenContentReader.Read(second));
        await EndOfAsync(_queue.Enqueue(Book with { Id = "jina", PageUrl = "jina", Files = [Book.Files[0] with { FileName = "jina.bnl" }] }, second));
        await UnplugAsync("ALBI");
        var third = await PlugInAsync("ALBI", books: ["vlaky.bnl"]);
        File.WriteAllBytes(Path.Combine(third.Root, "jina.bnl"), New);
        await _failed.LookForLostAsync(third, PenContentReader.Read(third));
        Assert.True(lost.HasLostOld);

        File.WriteAllBytes(Path.Combine(third.Root, "kniha.bnl"), Old);
        await _failed.LookForLostAsync(third, PenContentReader.Read(third));
        Assert.False(lost.HasLostOld);
        await RetryAsync();
        Assert.Empty(_asked);
        Assert.Empty(_failed.All);
    }

    /// <summary>A disk that has just been connected may not answer at first.</summary>
    [Fact]
    public async Task APenThatCannotBeReadYet_IsLookedAtOnceMore()
    {
        var mine = await PlugInAsync("ALBI", books: ["kniha.bnl", "vlaky.bnl"]);
        _downloader.IsOffline = true;
        await EndOfAsync(_queue.Enqueue(Book, mine, [new PenFileRef("kniha.bnl", "Kniha", Old.Length)]));
        _downloader.IsOffline = false;
        await UnplugAsync("ALBI");
        var back = await PlugInAsync("ALBI", books: ["kniha.bnl", "vlaky.bnl"]);
        Directory.Move(back.Root, back.Root + "-sleeps");
        _failed.PensChanged();
        await Task.Delay(300);

        Directory.Move(back.Root + "-sleeps", back.Root);
        await RetryAsync();

        Assert.Empty(_asked);
        Assert.Empty(_failed.All);
    }

    /// <summary>The user does what the message says. The pen has no other book, so nobody can tell that it is the same one.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARestoredBackup_IsNotMissingAnyMore(bool isTheRightPen)
    {
        var mine = await PlugInAsync("ALBI", books: ["kniha.bnl"]);
        _writer.LosesOld = true;
        var lost = await EndOfAsync(_queue.Enqueue(Book, mine, [new PenFileRef("kniha.bnl", "Kniha", Old.Length)]));
        _writer.LosesOld = false;
        Assert.True(lost.HasLostOld);
        var other = await PlugInAsync("ALBI 1"); // there at the same time, so it is certainly another one
        await UnplugAsync("ALBI");
        var back = await PlugInAsync("ALBI");
        _failed.PensChanged();
        await Task.Delay(300); // the pens are compared in the background

        await EndOfAsync(_queue.EnqueueRestore(isTheRightPen ? back : other, _store.List().Single()));

        Assert.Equal(!isTheRightPen, lost.HasLostOld);
        Assert.Equal([lost], _failed.All); // the update itself is still not done
    }

    /// <summary>What the pen of one child has lost is not forgotten when the book gets to the pen of the other.</summary>
    [Theory]
    [InlineData("vlaky.bnl", "doprava.bnl", true)]
    [InlineData("", "", true)]
    [InlineData("vlaky.bnl", "vlaky.bnl", false)] // it has come back, and has the book now
    public async Task WhatIsLost_IsForgottenOnlyWithTheRightPen(string books, string booksNow, bool isTold)
    {
        var mine = await PlugInAsync("ALBI", books: ["kniha.bnl", .. books.Split(',', StringSplitOptions.RemoveEmptyEntries)]);
        _writer.LosesOld = true;
        var lost = await EndOfAsync(_queue.Enqueue(Book, mine, [new PenFileRef("kniha.bnl", "Kniha", Old.Length)]));
        Assert.True(lost.HasLostOld);
        _writer.LosesOld = false;
        await UnplugAsync("ALBI");

        var now = await PlugInAsync("ALBI", books: booksNow.Split(',', StringSplitOptions.RemoveEmptyEntries));
        _failed.PensChanged();
        await Task.Delay(300); // the pens are compared in the background
        Assert.Equal(TransferState.Done, (await EndOfAsync(_queue.Enqueue(Book, now))).State); // from the card, not with "Try again"

        Assert.Equal(isTold ? [lost] : [], _failed.All);
    }

    /// <summary>The cable came loose just before the old file was deleted, or the user has restored it as the message advises.</summary>
    [Fact]
    public async Task AFileThatIsThereAfterAll_IsNotSaidToBeMissing()
    {
        var mine = await PlugInAsync("ALBI", books: ["kniha.bnl", "vlaky.bnl"]);
        _writer.LosesOld = true;
        var lost = await EndOfAsync(_queue.Enqueue(Book, mine, [new PenFileRef("kniha.bnl", "Kniha", Old.Length)]));
        await UnplugAsync("ALBI");
        var told = 0;
        _failed.Changed += () => told++;

        var other = await PlugInAsync("ALBI", books: ["kniha.bnl", "doprava.bnl"]);
        await _failed.LookForLostAsync(other, PenContentReader.Read(other));
        Assert.Equal((true, 0), (lost.HasLostOld, told));

        await UnplugAsync("ALBI");
        var empty = await PlugInAsync("ALBI", books: ["vlaky.bnl"]);
        await _failed.LookForLostAsync(empty, PenContentReader.Read(empty));
        Assert.Equal((true, 0), (lost.HasLostOld, told));

        File.WriteAllBytes(Path.Combine(empty.Root, "KNIHA.bnl"), Old);
        await _failed.LookForLostAsync(empty, PenContentReader.Read(empty));
        Assert.Equal((false, 1), (lost.HasLostOld, told));
        Assert.Equal([lost], _failed.All); // the update itself is still not done
    }

    /// <summary>The pens of both children have the same books, and both are connected.</summary>
    [Fact]
    public async Task WhatIsOnTheOtherPen_IsNotOnThisOne()
    {
        var mine = await PlugInAsync("ALBI", books: ["kniha.bnl", "vlaky.bnl"]);
        var other = await PlugInAsync("ALBI 1", books: ["kniha.bnl", "vlaky.bnl"]);
        _writer.LosesOld = true;
        var lost = await EndOfAsync(_queue.Enqueue(Book, mine, [new PenFileRef("kniha.bnl", "Kniha", Old.Length)]));

        await _failed.LookForLostAsync(other, PenContentReader.Read(other));
        Assert.True(lost.HasLostOld);
        await UnplugAsync("ALBI");
        await _failed.LookForLostAsync(other, PenContentReader.Read(other));
        Assert.True(lost.HasLostOld);
    }

    /// <summary>The update replaced two files. The user restores one after the other.</summary>
    [Fact]
    public async Task OfTwoMissingFiles_TheOneThatIsBack_IsNotMissingAnyMore()
    {
        var pen = await PlugInAsync("ALBI", books: ["kniha.bnl", "stara.bnl", "vlaky.bnl"]);
        var second = File.ReadAllBytes(Path.Combine(pen.Root, "stara.bnl"));
        _writer.LosesOld = true;
        var lost = await EndOfAsync(_queue.Enqueue(Book, pen, [new PenFileRef("kniha.bnl", "Kniha", Old.Length), new PenFileRef("stara.bnl", "Kniha", second.Length)]));
        Assert.Equal(["kniha.bnl", "stara.bnl"], lost.AllLost.Select(b => b.FileName).Order());

        File.WriteAllBytes(Path.Combine(pen.Root, "kniha.bnl"), Old);
        await _failed.LookForLostAsync(pen, PenContentReader.Read(pen));
        Assert.True(lost.HasLostOld);
        Assert.Equal(["stara.bnl"], lost.AllLost.Select(b => b.FileName));

        File.WriteAllBytes(Path.Combine(pen.Root, "stara.bnl"), second);
        await _failed.LookForLostAsync(pen, PenContentReader.Read(pen));
        Assert.False(lost.HasLostOld);
        Assert.Equal([lost], _failed.All);
    }

    private async Task<(PenDrive Pen, IReadOnlyList<BackupEntry> Backups)> FailToUndoAsync(Func<string, Task> what)
    {
        var pen = await PlugInAsync("ALBI", books: ["kniha.bnl", "stara.bnl", "vlaky.bnl"]);
        var delete = await EndOfAsync(_queue.EnqueueDelete(pen, [new PenFileRef("kniha.bnl", "Kniha"), new PenFileRef("stara.bnl", "Kniha")]));
        _writer.Meanwhile = what;
        TransferJob? undo = null;
        _queue.JobChanged += (_, job) => undo ??= job;
        Assert.True(_queue.EnqueueUndo(delete));
        await EndOfAsync(undo);
        _writer.Meanwhile = null;
        Assert.Equal([undo!], _failed.All);
        return (pen, delete.Backups);
    }

    /// <summary>"Undo" of a deletion of two files has failed. The user restores them from the list of backups, one after the other.</summary>
    [Fact]
    public async Task AFailedUndo_IsOverWhenEverythingWasRestoredByHand()
    {
        var (pen, backups) = await FailToUndoAsync(_ => throw new IOException("The device is not ready."));

        await EndOfAsync(_queue.EnqueueRestore(pen, backups[0]));
        Assert.Single(_failed.All);
        await EndOfAsync(_queue.EnqueueRestore(pen, backups[1]));

        Assert.Empty(_failed.All);
        Assert.Equal("kniha.bnl, stara.bnl, vlaky.bnl", string.Join(", ", FilesOn(pen).Split(", ").Order()));
    }

    /// <summary>
    /// The cable comes loose when "Undo" has brought back the first of two files. The user restores that one by hand as well, and then tries
    /// the old "Undo" again and cancels it. What they have restored themselves has to stay.
    /// </summary>
    [Fact]
    public async Task WhatWasRestoredByHand_IsNotTakenAwayByTheOldUndo()
    {
        var (_, backups) = await FailToUndoAsync(async name =>
        {
            if (name == "stara.bnl") await UnplugAsync("ALBI");
        });
        var pen = await PlugInAsync("ALBI", books: ["kniha.bnl", "vlaky.bnl"]); // as it was when the cable came loose
        _failed.PensChanged();
        await Task.Delay(200);
        var byHand = await EndOfAsync(_queue.EnqueueRestore(pen, backups.Single(b => b.FileName == "kniha.bnl")));
        Assert.True(byHand.AlreadyPresent);

        _writer.Meanwhile = name =>
        {
            if (name == "stara.bnl") _queue.CancelAll();
            return Task.CompletedTask;
        };
        await RetryAsync();

        Assert.Equal("kniha.bnl, vlaky.bnl", string.Join(", ", FilesOn(pen).Split(", ").Order()));
    }

    /// <summary>The user has read only about the last failure.</summary>
    [Fact]
    public async Task AFileThatHasChanged_IsTakenOnlyWhenTheUserKnowsAboutIt()
    {
        var pen = await PlugInAsync("ALBI", books: ["kniha.bnl", "vlaky.bnl"]);
        var changed = await EndOfAsync(_queue.EnqueueDelete(pen, new PenFileRef("vlaky.bnl", "Vlaky", 1), 1));
        Assert.Equal(TransferError.FileChanged, changed.Error);
        _downloader.IsOffline = true;
        await EndOfAsync(_queue.Enqueue(Book with { Id = "jina", PageUrl = "jina", Files = [Book.Files[0] with { FileName = "jina.bnl" }] }, pen));
        _downloader.IsOffline = false;

        await RetryAsync();
        Assert.Equal("jina.bnl, kniha.bnl, vlaky.bnl", string.Join(", ", FilesOn(pen).Split(", ").Order()));
        Assert.Equal(TransferError.FileChanged, Assert.Single(_failed.All).Error); // now it is the last one

        await RetryAsync();
        Assert.Empty(_failed.All);
        Assert.Equal("jina.bnl, kniha.bnl", string.Join(", ", FilesOn(pen).Split(", ").Order()));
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
        foreach (var i in new[] { 1, 0, 2 }) await EndOfAsync(jobs[i]); // told in another order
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
        await _failed.RetryAsync((_, _) => Task.FromResult(false));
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

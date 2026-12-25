using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using PenShelf.Core.Backups;
using PenShelf.Core.Catalog;
using PenShelf.Core.Library;
using PenShelf.Core.Pen;
using PenShelf.Core.Transfers;

namespace PenShelf.Core.Tests;

/// <summary>While the pen is busy with one book, the next one is already being downloaded.</summary>
public sealed class DownloadAheadTests : IDisposable
{
    private const int Size = 10;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "penshelf-ahead-" + Guid.NewGuid().ToString("N"));
    private readonly Work _downloads = new();
    private readonly Work _pen = new();

    public DownloadAheadTests() => Directory.CreateDirectory(Pen.Root);

    private PenDrive Pen => new(Path.Combine(_dir, "pen"), "ALBI", 1000, 1000);

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    /// <summary>Counts what runs, and lets the test hold up or break the work on a file.</summary>
    private sealed class Work
    {
        private readonly ConcurrentDictionary<string, TaskCompletionSource> _held = new();
        private readonly ConcurrentQueue<string> _started = new();
        private int _running, _most;

        public IReadOnlyList<string> Started => [.. _started];
        public int Running => _running;
        public int MostAtOnce => _most;
        /// <summary>The first attempt on these files fails.</summary>
        public ConcurrentDictionary<string, Exception> FailsOnce { get; } = new();

        public void Hold(string name) => _held[name] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Release(string name)
        {
            if (_held.TryRemove(name, out var gate)) gate.SetResult();
        }

        public async Task RunAsync(string name, CancellationToken ct)
        {
            _started.Enqueue(name);
            var now = Interlocked.Increment(ref _running);
            for (var most = _most; now > most; most = _most) Interlocked.CompareExchange(ref _most, now, most);
            try
            {
                if (_held.TryGetValue(name, out var gate)) await gate.Task.WaitAsync(ct);
                else await Task.Delay(2, ct);
                if (FailsOnce.TryRemove(name, out var error)) throw error;
            }
            finally
            {
                Interlocked.Decrement(ref _running);
            }
        }
    }

    private sealed class Downloader(Work work) : IBookDownloader
    {
        public async Task<string> GetAsync(BookFile file, IProgress<long>? progress, CancellationToken ct)
        {
            progress?.Report(4);
            await work.RunAsync(file.FileName, ct);
            progress?.Report(Size);
            return file.FileName;
        }
    }

    private sealed class Writer(Work work) : IPenFileWriter
    {
        public async Task<WriteOutcome> WriteAsync(string penRoot, string sourcePath, string fileName, IProgress<long>? progress,
            Action? onVerifying, CancellationToken ct, Func<Task>? makeWay = null, long? reserve = PenWriter.SpaceReserve)
        {
            await work.RunAsync(fileName, ct);
            if (makeWay is not null) await makeWay();
            return WriteOutcome.Written;
        }

        public Task NameSoundAsync(string penRoot, string path, string name, CancellationToken ct) => work.RunAsync(path, ct);
        public Task DeleteAsync(string penRoot, string fileName, CancellationToken ct) => work.RunAsync(fileName, ct);
        public long? FreeSpace(string penRoot) => null;
    }

    private TransferQueue Queue() => new(new Downloader(_downloads), new Writer(_pen));

    private static Book BookOf(string id, string? sha = null, long size = Size) => new()
    {
        Id = id, Title = id, PageUrl = "https://example.test/" + id,
        Files = [new BookFile { FileName = id, Url = "https://example.test/" + id, Size = size, Sha256 = sha ?? id }],
    };

    private TransferJob Order(TransferQueue queue, string id) => queue.Enqueue(BookOf(id), Pen)!;

    private static async Task WaitUntil(Func<bool> condition, string what)
    {
        for (var i = 0; i < 1000 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition(), what);
    }

    /// <summary>Long enough for something to start that should not.</summary>
    private static Task AMoment() => Task.Delay(100);

    [Fact]
    public async Task WhileThePenIsBusy_TheNextBookIsDownloaded_ButNotTheOneAfterIt()
    {
        await using var queue = Queue();
        _pen.Hold("a");
        _downloads.Hold("b");
        var (a, b, c) = (Order(queue, "a"), Order(queue, "b"), Order(queue, "c"));

        await WaitUntil(() => a.State == TransferState.Copying && b.PhaseBytes == 4, "b is on its way");
        Assert.Equal((TransferState.Queued, true, false), (b.State, b.IsAhead, b.IsRunning));

        _downloads.Release("b");
        await WaitUntil(() => b.PhaseBytes == b.TotalBytes, "b is here");
        await AMoment();
        Assert.Equal((TransferState.Copying, TransferState.Queued), (a.State, b.State));
        Assert.Equal(["a", "b"], _downloads.Started);
        Assert.False(c.IsAhead);

        _pen.Release("a");
        await WaitUntil(() => c.IsFinished, "all done");
        Assert.Equal([TransferState.Done, TransferState.Done, TransferState.Done], new[] { a, b, c }.Select(j => j.State));
        Assert.Equal(["a", "b", "c"], _pen.Started);
    }

    [Fact]
    public async Task ABookOrderedWhileThePenIsBusy_IsDownloadedRightAway()
    {
        await using var queue = Queue();
        _pen.Hold("a");
        var a = Order(queue, "a");
        await WaitUntil(() => a.State == TransferState.Copying, "a is being written");

        var b = Order(queue, "b");

        await WaitUntil(() => b.IsAhead && b.PhaseBytes == b.TotalBytes, "b is here");
        Assert.Equal(TransferState.Copying, a.State);
    }

    [Fact]
    public async Task ThereAreNeverTwoDownloads_NorTwoJobsOnThePen()
    {
        var backups = new BackupStore(new AppPaths(_dir));
        await using var queue = new TransferQueue(new Downloader(_downloads), new Writer(_pen), backups);
        var jobs = new List<TransferJob>();
        for (var i = 0; i < 24; i++)
        {
            var name = $"{i}.bnl";
            File.WriteAllBytes(Path.Combine(Pen.Root, name), [1]);
            jobs.Add(i % 3 == 2 ? queue.EnqueueDelete(Pen, new PenFileRef(name, name), 1)! : queue.Enqueue(BookOf("book" + name), Pen)!);
            if (i % 5 == 4) jobs[^1].Cancel();
            if (i % 7 == 6) await Task.Delay(5);
        }

        await WaitUntil(() => jobs.All(j => j.IsFinished), "all done");

        Assert.Equal((1, 1), (_downloads.MostAtOnce, _pen.MostAtOnce));
        Assert.DoesNotContain(jobs, j => j.State == TransferState.Failed);
        Assert.Empty(queue.Pending);
    }

    [Fact]
    public async Task WhileABookIsDownloadedInItsTurn_NothingElseIs()
    {
        await using var queue = Queue();
        _downloads.Hold("a");
        var a = Order(queue, "a");
        Order(queue, "b");
        await WaitUntil(() => a.State == TransferState.Downloading, "a is on its way");

        await AMoment();

        Assert.Equal(["a"], _downloads.Started);
    }

    [Fact]
    public async Task CancelingTheNextBook_StopsItsDownload_AndAnotherTakesItsPlace()
    {
        await using var queue = Queue();
        _pen.Hold("a");
        _downloads.Hold("b");
        var (a, b, c, d) = (Order(queue, "a"), Order(queue, "b"), Order(queue, "c"), Order(queue, "d"));
        await WaitUntil(() => _downloads.Started.Contains("b"), "b is on its way");

        b.Cancel();
        await WaitUntil(() => c.PhaseBytes == c.TotalBytes, "c is here instead");
        Assert.Equal((false, 0), (b.IsAhead, b.PhaseBytes));

        c.Cancel(); // also one that has been downloaded already
        await WaitUntil(() => d.PhaseBytes == d.TotalBytes, "d is here instead");

        _pen.Release("a");
        await WaitUntil(() => d.IsFinished, "all done");
        Assert.Equal([TransferState.Done, TransferState.Canceled, TransferState.Canceled, TransferState.Done],
            new[] { a, b, c, d }.Select(j => j.State));
        Assert.Equal(1, _downloads.MostAtOnce);
    }

    [Fact]
    public async Task WhatFailsAhead_IsTriedAgainInItsTurn_AndNobodyIsToldBefore()
    {
        await using var queue = Queue();
        _pen.Hold("a");
        _downloads.FailsOnce["b"] = new DownloadFailedException("no network for a moment");
        var told = new ConcurrentQueue<TransferState>();
        queue.JobChanged += (_, job) => { if (job.Title == "b") told.Enqueue(job.State); };
        var (a, b, c) = (Order(queue, "a"), Order(queue, "b"), Order(queue, "c"));

        await WaitUntil(() => _downloads.FailsOnce.IsEmpty && _downloads.Running == 0, "it failed");
        await AMoment();
        Assert.Equal((TransferState.Queued, false, 0), (b.State, b.IsAhead, b.PhaseBytes));
        Assert.Equal([TransferState.Queued], told);
        Assert.False(c.IsAhead); // the network is the likely reason, so c would hardly do better

        _pen.Release("a");
        await WaitUntil(() => c.IsFinished, "all done");
        Assert.Equal([TransferState.Done, TransferState.Done, TransferState.Done], new[] { a, b, c }.Select(j => j.State));
    }

    [Fact]
    public async Task ClosingTheQueue_AlsoEndsTheDownloadAhead()
    {
        var queue = Queue();
        _pen.Hold("a");
        _downloads.Hold("b");
        var (a, b) = (Order(queue, "a"), Order(queue, "b"));
        Order(queue, "c");
        await WaitUntil(() => _downloads.Started.Contains("b"), "b is on its way");

        await queue.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal((0, 0), (_downloads.Running, _pen.Running));
        Assert.Equal((TransferState.Canceled, TransferState.Canceled), (a.State, b.State));
        Assert.Equal(["a", "b"], _downloads.Started);
    }

    /// <summary>Sends the first half of each book, and the rest once the test allows it.</summary>
    private sealed class SlowServer(Dictionary<string, byte[]> books) : HttpMessageHandler
    {
        public ConcurrentQueue<string> Requests { get; } = new();
        public TaskCompletionSource Rest { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var name = request.RequestUri!.Segments[^1];
            Requests.Enqueue(name);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new Halves(books[name], Rest.Task), 1 << 16),
            });
        }

        private sealed class Halves(byte[] data, Task rest) : MemoryStream(data)
        {
            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
            {
                var half = Length / 2;
                if (Position >= half) await rest.WaitAsync(ct);
                else if (buffer.Length > half - Position) buffer = buffer[..(int)(half - Position)];
                return await base.ReadAsync(buffer, ct);
            }
        }
    }

    [Fact]
    public async Task ABookOnItsWay_GoesOn_WhenItsTurnComes()
    {
        var data = new Dictionary<string, byte[]> { ["a"] = new byte[300_000], ["b"] = new byte[400_000] };
        Random.Shared.NextBytes(data["a"]);
        Random.Shared.NextBytes(data["b"]);
        TransferJob Add(TransferQueue to, string id) =>
            to.Enqueue(BookOf(id, Convert.ToHexStringLower(SHA256.HashData(data[id])), data[id].Length), Pen)!;
        var server = new SlowServer(data);
        var paths = new AppPaths(_dir);
        Directory.CreateDirectory(paths.BooksDirectory);
        var store = new BookStore(new HttpClient(server), paths);
        File.WriteAllBytes(store.PathFor(BookOf("a", Convert.ToHexStringLower(SHA256.HashData(data["a"]))).Files[0]), data["a"]);
        await using var queue = new TransferQueue(store, new Writer(_pen));
        _pen.Hold("a");
        var states = new ConcurrentQueue<(TransferState State, long Bytes)>();
        queue.JobChanged += (_, job) => { if (job.Title == "b") states.Enqueue((job.State, job.PhaseBytes)); };
        var (a, b) = (Add(queue, "a"), Add(queue, "b"));
        await WaitUntil(() => b.IsAhead && b.PhaseBytes == 200_000, "half of b is here");

        _pen.Release("a");
        await WaitUntil(() => a.IsFinished && b.State == TransferState.Downloading, "the turn of b");
        Assert.Equal(200_000, b.PhaseBytes); // not from the beginning
        Assert.False(b.IsAhead);
        server.Rest.SetResult();

        await WaitUntil(() => b.IsFinished, "all done");
        Assert.Equal(TransferState.Done, b.State);
        Assert.Equal(["b"], server.Requests);
        Assert.All(states.Where(s => s.State == TransferState.Downloading), s => Assert.InRange(s.Bytes, 200_000, 400_000));
    }
}

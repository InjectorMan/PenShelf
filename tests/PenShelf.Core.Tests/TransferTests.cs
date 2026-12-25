using System.Net;
using System.Security.Cryptography;
using PenShelf.Core.Catalog;
using PenShelf.Core.Library;
using PenShelf.Core.Pen;
using PenShelf.Core.Transfers;

namespace PenShelf.Core.Tests;

public sealed class TransferTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "penshelf-transfer-" + Guid.NewGuid().ToString("N"));
    private readonly AppPaths _paths;
    private readonly string _pen;

    public TransferTests()
    {
        _paths = new AppPaths(Path.Combine(_dir, "app"));
        _pen = Path.Combine(_dir, "pen");
        Directory.CreateDirectory(_pen);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static byte[] Data(int seed, int length)
    {
        var d = new byte[length];
        new Random(seed).NextBytes(d);
        return d;
    }

    private static BookFile FileFor(string name, byte[] data, params string[] altUrls) => new()
    {
        FileName = name,
        Url = "https://example.test/" + name,
        AltUrls = [.. altUrls],
        Size = data.Length,
        Sha256 = Convert.ToHexStringLower(SHA256.HashData(data)),
    };

    private sealed class Server(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request.RequestUri!.ToString());
            return Task.FromResult(respond(request));
        }
    }

    private static HttpResponseMessage Ok(byte[] data) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };

    private sealed class SyncProgress(List<long> reports) : IProgress<long>
    {
        public void Report(long value) => reports.Add(value);
    }

    // --- BookStore ---------------------------------------------------------------------------

    [Fact]
    public async Task Store_DownloadsVerifiesAndReuses()
    {
        var data = Data(1, 300_000);
        var file = FileFor("kniha_1234.bnl", data);
        var server = new Server(_ => Ok(data));
        var store = new BookStore(new HttpClient(server), _paths);
        var reports = new List<long>();

        var path = await store.GetAsync(file, new SyncProgress(reports), CancellationToken.None);
        Assert.Equal(data, File.ReadAllBytes(path));
        Assert.Equal(data.Length, reports[^1]);
        Assert.EndsWith(file.Sha256 + ".bnl", path);

        await store.GetAsync(file, null, CancellationToken.None);
        Assert.Single(server.Requests); // second call uses the local copy
        Assert.Empty(Directory.GetFiles(_paths.BooksDirectory, "*.part"));
    }

    [Fact]
    public async Task Store_WrongContent_ThrowsAndLeavesNothing()
    {
        var file = FileFor("kniha.bnl", Data(1, 1000));
        var store = new BookStore(new HttpClient(new Server(_ => Ok(Data(2, 1000)))), _paths);

        await Assert.ThrowsAsync<ChecksumMismatchException>(() => store.GetAsync(file, null, CancellationToken.None));
        Assert.Empty(Directory.GetFiles(_paths.BooksDirectory));
    }

    [Fact]
    public async Task Store_FallsBackToAltUrl()
    {
        var data = Data(3, 5000);
        var file = FileFor("kniha.bnl", data, "https://mirror.test/kniha.bnl");
        var server = new Server(r => r.RequestUri!.Host == "mirror.test" ? Ok(data) : new HttpResponseMessage(HttpStatusCode.NotFound));
        var store = new BookStore(new HttpClient(server), _paths);

        var path = await store.GetAsync(file, null, CancellationToken.None);
        Assert.Equal(data, File.ReadAllBytes(path));
        Assert.Equal(2, server.Requests.Count);
    }

    [Fact]
    public async Task Store_AllUrlsFail_ThrowsDownloadFailed()
    {
        var file = FileFor("kniha.bnl", Data(3, 10));
        var store = new BookStore(new HttpClient(new Server(_ => throw new HttpRequestException("offline"))), _paths);
        await Assert.ThrowsAsync<DownloadFailedException>(() => store.GetAsync(file, null, CancellationToken.None));
    }

    private sealed class ManualTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task Store_ForgetsWhatWasNotUsedForAMonth()
    {
        var books = new Dictionary<string, byte[]> { ["a.bnl"] = Data(1, 1_000), ["b.bnl"] = Data(2, 1_000) };
        var server = new Server(r => Ok(books[r.RequestUri!.Segments[^1]]));
        var time = new ManualTime(new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero));
        var store = new BookStore(new HttpClient(server), _paths, time: time);
        store.Prune(); // nothing has been downloaded yet
        var (a, b) = (FileFor("a.bnl", books["a.bnl"]), FileFor("b.bnl", books["b.bnl"]));
        await store.GetAsync(a, null, CancellationToken.None);
        await store.GetAsync(b, null, CancellationToken.None);
        var leftover = store.PathFor(a) + ".part";
        File.WriteAllBytes(leftover, [1]);
        File.SetLastWriteTimeUtc(leftover, time.Now.UtcDateTime);

        time.Now += TimeSpan.FromDays(20);
        store.Prune();
        Assert.Equal(3, Directory.GetFiles(_paths.BooksDirectory).Length);
        await store.GetAsync(b, null, CancellationToken.None); // used again

        time.Now += TimeSpan.FromDays(11);
        store.Prune();
        Assert.Equal([store.PathFor(b)], Directory.GetFiles(_paths.BooksDirectory));
        await store.GetAsync(a, null, CancellationToken.None);
        Assert.Equal(["a.bnl", "b.bnl", "a.bnl"], server.Requests.Select(r => new Uri(r).Segments[^1]));
    }

    [Fact]
    public async Task Store_NotEnoughLocalSpace()
    {
        var file = FileFor("kniha.bnl", Data(3, 10_000));
        var store = new BookStore(new HttpClient(new Server(_ => Ok([]))), _paths, _ => 100);
        var ex = await Assert.ThrowsAsync<InsufficientSpaceException>(() => store.GetAsync(file, null, CancellationToken.None));
        Assert.False(ex.OnPen);
    }

    [Fact]
    public async Task Store_Canceled_LeavesNoPartFile()
    {
        var file = FileFor("kniha.bnl", Data(4, 200_000));
        using var cts = new CancellationTokenSource();
        var server = new Server(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new CancelingStream(cts, 50_000)) });
        var store = new BookStore(new HttpClient(server), _paths);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.GetAsync(file, null, cts.Token));
        Assert.Empty(Directory.GetFiles(_paths.BooksDirectory));
    }

    [Fact]
    public async Task Store_DownloadThatStandsStill_CountsAsFailed()
    {
        var data = Data(4, 200_000);
        var file = FileFor("kniha.bnl", data, "https://mirror.test/kniha.bnl");
        var server = new Server(r => r.RequestUri!.Host == "mirror.test" ? Ok(data)
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new StuckStream()) });
        var store = new BookStore(new HttpClient(server), _paths, patience: TimeSpan.FromMilliseconds(100));

        var path = await store.GetAsync(file, null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(data, File.ReadAllBytes(path)); // from the other address
        Assert.Empty(Directory.GetFiles(_paths.BooksDirectory, "*.part"));
        await Assert.ThrowsAsync<DownloadFailedException>(() =>
            store.GetAsync(FileFor("jina.bnl", Data(5, 10)), null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10)));
    }

    /// <summary>A connection that was lost without anybody noticing: the next bytes never come.</summary>
    private sealed class StuckStream : MemoryStream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        }
    }

    /// <summary>Endless stream that cancels the token after a number of bytes.</summary>
    private sealed class CancelingStream(CancellationTokenSource cts, int cancelAfter) : Stream
    {
        private long _pos;
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_pos >= cancelAfter) cts.Cancel();
            _pos += count;
            return count;
        }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _pos; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    // --- PenWriter ---------------------------------------------------------------------------

    private string Source(byte[] data)
    {
        var path = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".src");
        File.WriteAllBytes(path, data);
        return path;
    }

    [Fact]
    public async Task Writer_CopiesRenamesAndVerifies()
    {
        var data = Data(5, 2_500_000);
        var file = FileFor("velka-kniha-her_3810.bnl", data);
        var reports = new List<long>();
        var verifying = false;

        var outcome = await new PenWriter(_ => long.MaxValue)
            .WriteAsync(_pen, Source(data), file, new SyncProgress(reports), () => verifying = true, CancellationToken.None);

        Assert.Equal(WriteOutcome.Written, outcome);
        Assert.Equal(data, File.ReadAllBytes(Path.Combine(_pen, file.FileName)));
        Assert.True(verifying);
        Assert.Equal(data.Length, reports[^1]);
        Assert.Empty(Directory.GetFiles(_pen, "*.part"));
    }

    [Fact]
    public async Task Writer_WhenThePenStoresSomethingElse_SaysSo_AndLeavesNothingThere()
    {
        var data = Data(5, 200_000);
        void Spoil() => File.WriteAllBytes(Path.Combine(_pen, "kniha.bnl.part"), Data(6, data.Length));

        var error = await Assert.ThrowsAsync<ChecksumMismatchException>(() => new PenWriter(_ => long.MaxValue)
            .WriteAsync(_pen, Source(data), FileFor("kniha.bnl", data), null, Spoil, CancellationToken.None));

        Assert.Equal(TransferError.PenWrite, error.Error);
        Assert.Empty(Directory.GetFiles(_pen));
    }

    [Fact]
    public async Task Writer_SameFileAlreadyThere_IsSkipped()
    {
        var data = Data(6, 100_000);
        var file = FileFor("kniha.bnl", data);
        File.WriteAllBytes(Path.Combine(_pen, "kniha.bnl"), data);

        var outcome = await new PenWriter(_ => long.MaxValue).WriteAsync(_pen, Source(data), file, null, null, CancellationToken.None);
        Assert.Equal(WriteOutcome.AlreadyPresent, outcome);
    }

    [Fact]
    public async Task Writer_DifferentFileWithSameName_IsNeverOverwritten()
    {
        var old = Data(7, 100_000);
        File.WriteAllBytes(Path.Combine(_pen, "kniha.bnl"), old);
        var data = Data(8, 120_000);

        await Assert.ThrowsAsync<NameConflictException>(() =>
            new PenWriter(_ => long.MaxValue).WriteAsync(_pen, Source(data), FileFor("kniha.bnl", data), null, null, CancellationToken.None));
        Assert.Equal(old, File.ReadAllBytes(Path.Combine(_pen, "kniha.bnl")));
    }

    [Fact]
    public async Task Writer_NotEnoughSpace_WritesNothing()
    {
        var data = Data(9, 100_000);
        var ex = await Assert.ThrowsAsync<InsufficientSpaceException>(() =>
            new PenWriter(_ => 50_000).WriteAsync(_pen, Source(data), FileFor("kniha.bnl", data), null, null, CancellationToken.None));
        Assert.True(ex.OnPen);
        Assert.Empty(Directory.GetFiles(_pen));
    }

    [Fact]
    public async Task Writer_Canceled_LeavesNothing()
    {
        var data = Data(10, 5_000_000);
        using var cts = new CancellationTokenSource();
        var progress = new SyncProgressAction(_ => cts.Cancel());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new PenWriter(_ => long.MaxValue).WriteAsync(_pen, Source(data), FileFor("kniha.bnl", data), progress, null, cts.Token));
        Assert.Empty(Directory.GetFiles(_pen));
    }

    [Fact]
    public async Task Writer_MissingPen_ThrowsPenUnavailable()
    {
        var data = Data(11, 10);
        await Assert.ThrowsAsync<PenUnavailableException>(() =>
            new PenWriter(_ => long.MaxValue).WriteAsync(Path.Combine(_dir, "unplugged"), Source(data), FileFor("k.bnl", data), null, null, CancellationToken.None));
    }

    [Theory]
    [InlineData("..\\evil.bnl")]
    [InlineData("sub/dir.bnl")]
    [InlineData("a:b.bnl")]
    [InlineData("what?.bnl")]
    [InlineData("tab\t.bnl")]
    [InlineData("SystemVoiceData.bin")]
    public async Task Writer_RejectsUnexpectedNames(string name)
    {
        var data = Data(12, 10);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            new PenWriter(_ => long.MaxValue).WriteAsync(_pen, Source(data), FileFor(name, data), null, null, CancellationToken.None));
    }

    private sealed class SyncProgressAction(Action<long> report) : IProgress<long>
    {
        public void Report(long value) => report(value);
    }

    // --- TransferQueue -----------------------------------------------------------------------

    private sealed class FakeDownloader(Func<BookFile, CancellationToken, Task<string>> get) : IBookDownloader
    {
        public Task<string> GetAsync(BookFile file, IProgress<long>? progress, CancellationToken ct) => get(file, ct);
    }

    private sealed class FakeWriter(Func<string, CancellationToken, Task<WriteOutcome>> write) : IPenFileWriter
    {
        public List<string> Written { get; } = [];
        /// <summary>Of the running write.</summary>
        public IProgress<long>? Progress { get; private set; }

        public async Task<WriteOutcome> WriteAsync(string penRoot, string sourcePath, string fileName,
            IProgress<long>? progress, Action? onVerifying, CancellationToken ct,
            Func<Task>? makeWay = null, long? reserve = PenWriter.SpaceReserve)
        {
            Progress = progress;
            var r = await write(fileName, ct);
            lock (Written) Written.Add(fileName);
            onVerifying?.Invoke();
            return r;
        }

        public Task NameSoundAsync(string penRoot, string path, string name, CancellationToken ct) => Task.CompletedTask;

        public Task DeleteAsync(string penRoot, string fileName, CancellationToken ct) =>
            throw new NotSupportedException();

        public long? FreeSpace(string penRoot) => null;
    }

    private static Book BookOf(string id) => new()
    {
        Id = id, Title = id, PageUrl = "https://example.test/" + id,
        Files = [new BookFile { FileName = id + ".bnl", Url = "https://example.test/" + id, Size = 10, Sha256 = "aa" }],
    };

    private PenDrive PenE => new(_pen, "ALBI", 1000, 1000);

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++) await Task.Delay(20);
        Assert.True(condition());
    }

    [Fact]
    public async Task Queue_RunsSequentially_WithStates()
    {
        var running = 0;
        var maxParallel = 0;
        var writer = new FakeWriter(async (_, ct) =>
        {
            var now = Interlocked.Increment(ref running);
            maxParallel = Math.Max(maxParallel, now);
            await Task.Delay(30, ct);
            Interlocked.Decrement(ref running);
            return WriteOutcome.Written;
        });
        await using var queue = new TransferQueue(new FakeDownloader((_, _) => Task.FromResult("x")), writer);
        var states = new List<TransferState>();
        queue.JobChanged += (_, j) => { if (j.Book?.Id == "a") lock (states) if (states.Count == 0 || states[^1] != j.State) states.Add(j.State); };

        var a = queue.Enqueue(BookOf("a"), PenE)!;
        var b = queue.Enqueue(BookOf("b"), PenE)!;
        await WaitUntil(() => a.IsFinished && b.IsFinished);

        Assert.Equal(1, maxParallel);
        Assert.Equal(["a.bnl", "b.bnl"], writer.Written);
        Assert.Equal([TransferState.Queued, TransferState.Downloading, TransferState.Copying, TransferState.Verifying, TransferState.Done], states);
        Assert.Empty(queue.Pending);
    }

    [Fact]
    public async Task Queue_IgnoresDuplicate_AndCancelDoesNotStopOthers()
    {
        var gate = new TaskCompletionSource();
        var writer = new FakeWriter(async (f, ct) =>
        {
            if (f == "a.bnl") await gate.Task.WaitAsync(ct);
            return WriteOutcome.Written;
        });
        await using var queue = new TransferQueue(new FakeDownloader((_, _) => Task.FromResult("x")), writer);

        var a = queue.Enqueue(BookOf("a"), PenE)!;
        Assert.Null(queue.Enqueue(BookOf("a"), PenE));
        Assert.True(queue.IsPending(BookOf("a").Key, PenE));
        var b = queue.Enqueue(BookOf("b"), PenE)!;

        await WaitUntil(() => a.State == TransferState.Copying);
        a.Cancel();
        await WaitUntil(() => b.IsFinished);

        Assert.Equal(TransferState.Canceled, a.State);
        Assert.Equal(TransferState.Done, b.State);
    }

    [Fact]
    public async Task Queue_MapsErrors()
    {
        var writer = new FakeWriter((_, _) => throw new NameConflictException("a.bnl"));
        await using var queue = new TransferQueue(new FakeDownloader((_, _) => Task.FromResult("x")), writer);
        var a = queue.Enqueue(BookOf("a"), PenE)!;
        await WaitUntil(() => a.IsFinished);
        Assert.Equal(TransferState.Failed, a.State);
        Assert.Equal(TransferError.NameConflict, a.Error);
    }

    [Fact]
    public async Task Queue_DropsACanceledWaitingJobAtOnce_SoItIsNotInTheWay()
    {
        var gate = new TaskCompletionSource();
        var writer = new FakeWriter(async (f, ct) =>
        {
            if (f == "a.bnl") await gate.Task.WaitAsync(ct);
            return WriteOutcome.Written;
        });
        await using var queue = new TransferQueue(new FakeDownloader((_, _) => Task.FromResult("x")), writer);
        var a = queue.Enqueue(BookOf("a"), PenE)!;
        await WaitUntil(() => a.State == TransferState.Copying);
        var b = queue.Enqueue(BookOf("b"), PenE)!;

        b.Cancel();
        Assert.Equal((TransferState.Canceled, false), (b.State, b.HasStarted));
        Assert.Equal([a], queue.Pending);
        Assert.False(queue.IsPending(BookOf("b").Key, PenE));

        var again = queue.Enqueue(BookOf("b"), PenE)!;
        gate.SetResult();
        await WaitUntil(() => again.IsFinished);
        Assert.Equal((TransferState.Done, TransferState.Done), (a.State, again.State));
        Assert.Equal(["a.bnl", "b.bnl"], writer.Written);
    }

    [Fact]
    public async Task Queue_EndsTheJobsOfAPenThatIsGone_BeforeAnotherOneGetsItsPlace()
    {
        var other = PenE with { Root = _pen + "-2", Connection = 2 };
        Directory.CreateDirectory(other.Root);
        var writer = new FakeWriter(async (f, ct) =>
        {
            if (f == "a.bnl") await Task.Delay(Timeout.Infinite, ct);
            return WriteOutcome.Written;
        });
        await using var queue = new TransferQueue(new FakeDownloader((_, _) => Task.FromResult("x")), writer);
        var a = queue.Enqueue(BookOf("a"), PenE)!;
        var b = queue.Enqueue(BookOf("b"), PenE)!;
        var c = queue.Enqueue(BookOf("c"), other)!;
        await WaitUntil(() => a.State == TransferState.Copying);

        queue.EndWithoutPen([PenE, other]);
        Assert.Equal([a, b, c], queue.Pending);

        // Another pen of the same model in the same place, or a flash disk that has got the letter.
        queue.EndWithoutPen([other, PenE with { Connection = 3 }]);
        await WaitUntil(() => a.IsFinished && c.IsFinished);

        Assert.Equal((TransferState.Failed, TransferError.PenGone), (a.State, a.Error));
        Assert.Equal((TransferState.Failed, TransferError.PenGone), (b.State, b.Error));
        Assert.Equal(TransferState.Done, c.State);
        Assert.Equal(["c.bnl"], writer.Written);

        // Ordered in the very moment when the pen was unplugged. The queue has nothing else to do, so it would start at once.
        for (var i = 0; i < 200; i++)
        {
            var late = queue.Enqueue(BookOf("d" + i), PenE)!;
            await WaitUntil(() => late.IsFinished);
            Assert.Equal((TransferState.Failed, TransferError.PenGone), (late.State, late.Error));
        }
        Assert.Equal(["c.bnl"], writer.Written);
    }

    [Fact]
    public async Task Queue_TakesTheSameBookForAnotherPen_ButOnlyOnceForEach()
    {
        var other = PenE with { Root = _pen + "-2", Connection = 2 };
        Directory.CreateDirectory(other.Root);
        var gate = new TaskCompletionSource();
        var writer = new FakeWriter(async (_, ct) =>
        {
            await gate.Task.WaitAsync(ct);
            return WriteOutcome.Written;
        });
        await using var queue = new TransferQueue(new FakeDownloader((_, _) => Task.FromResult("x")), writer);

        var jobs = new[] { queue.Enqueue(BookOf("a"), PenE), queue.Enqueue(BookOf("a"), other) };

        Assert.All(jobs, Assert.NotNull);
        Assert.Null(queue.Enqueue(BookOf("a"), PenE));
        Assert.Null(queue.Enqueue(BookOf("a"), other));
        Assert.Equal((true, true), (queue.IsPending(BookOf("a").Key, other), queue.IsFilePending("A.BNL", other)));
        gate.SetResult();
        await WaitUntil(() => jobs.All(j => j!.IsFinished));
        Assert.Equal(["a.bnl", "a.bnl"], writer.Written);
    }

    /// <summary>The pen has been silent for longer than that already, but it goes on a moment after the user closed the app.</summary>
    [Fact]
    public async Task Stopping_CountsTheSilence_FromTheMomentWhenItBegins()
    {
        var answer = new TaskCompletionSource();
        var writer = new FakeWriter(async (_, _) =>
        {
            await answer.Task;
            return WriteOutcome.Written;
        });
        await using var queue = new TransferQueue(new FakeDownloader((_, _) => Task.FromResult("x")), writer);
        var job = queue.Enqueue(BookOf("a"), PenE)!;
        await WaitUntil(() => job.State == TransferState.Copying);
        await Task.Delay(700);

        var stopping = queue.StopAsync(TimeSpan.FromMilliseconds(600));
        Assert.False(stopping.IsCompleted);
        answer.SetResult();
        Assert.True(await stopping);

        queue.Resume();
        Assert.NotNull(queue.Enqueue(BookOf("b"), PenE));
    }

    /// <summary>A cable that came loose: the system says first that it cannot write, and only then that there is no disk.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnErrorOfAPenThatIsJustDisappearing_SaysThatItIsGone(bool disappears)
    {
        var writer = new FakeWriter((_, _) =>
        {
            if (disappears) _ = Task.Delay(200).ContinueWith(_ => Directory.Delete(_pen));
            throw new IOException("Input/output error");
        });
        await using var queue = new TransferQueue(new FakeDownloader((_, _) => Task.FromResult("x")), writer);
        var before = TransferQueue.LeavingTime;
        if (disappears) TransferQueue.LeavingTime = TimeSpan.FromSeconds(30);
        try
        {
            var job = queue.Enqueue(BookOf("a"), PenE)!;
            await WaitUntil(() => job.IsFinished);

            Assert.Equal(disappears ? TransferError.PenGone : TransferError.Other, job.Error);
            Assert.Contains("Input/output error", job.Exception!.ToString());
        }
        finally
        {
            TransferQueue.LeavingTime = before;
        }
    }

    [Fact]
    public async Task Queue_WithoutThePen_DownloadsNothing_AndAFailedJobCanBeOrderedAgain()
    {
        var downloads = 0;
        var writer = new FakeWriter((_, _) => Task.FromResult(WriteOutcome.Written));
        await using var queue = new TransferQueue(new FakeDownloader((_, _) =>
        {
            Interlocked.Increment(ref downloads);
            return Task.FromResult("x");
        }), writer);
        Directory.Delete(_pen); // unplugged
        var (a, b) = (queue.Enqueue(BookOf("a"), PenE)!, queue.Enqueue(BookOf("b"), PenE)!);
        await WaitUntil(() => a.IsFinished && b.IsFinished);
        Assert.Equal((TransferError.PenGone, TransferError.PenGone, 0), (a.Error, b.Error, downloads));

        Directory.CreateDirectory(_pen);
        var again = queue.EnqueueAgain(a, PenE)!;
        Assert.True(again.IsSameAs(a));
        Assert.False(again.IsSameAs(b));
        await WaitUntil(() => again.IsFinished);
        Assert.Equal(TransferState.Done, again.State);
        Assert.Equal(["a.bnl"], writer.Written);
    }

    [Fact]
    public async Task Queue_RemembersWhatHasEnded_UntilSomebodyTakesIt()
    {
        var gate = new TaskCompletionSource();
        var writer = new FakeWriter(async (_, ct) =>
        {
            await gate.Task.WaitAsync(ct);
            return WriteOutcome.Written;
        });
        await using var queue = new TransferQueue(new FakeDownloader((_, _) => Task.FromResult("x")), writer);
        var a = queue.Enqueue(BookOf("a"), PenE)!;
        var b = queue.Enqueue(BookOf("b"), PenE)!;
        Assert.Empty(queue.Ended);

        b.Cancel();
        Assert.Equal([b], queue.Ended);
        gate.SetResult();
        await WaitUntil(() => queue.Pending.Count == 0);

        Assert.Equal([b, a], queue.Ended); // at the latest in the moment when it is not among the waiting ones
        Assert.Equal([b, a], queue.TakeEnded());
        Assert.Empty(queue.Ended);
    }

    [Fact]
    public async Task Queue_ThatIsStopped_TakesNoOrders()
    {
        var writer = new FakeWriter((_, _) => Task.FromResult(WriteOutcome.Written));
        await using var queue = new TransferQueue(new FakeDownloader((_, _) => Task.FromResult("x")), writer);
        var failed = queue.Enqueue(BookOf("a"), PenE)!;
        await WaitUntil(() => failed.IsFinished);

        Assert.True(await queue.StopAsync(TimeSpan.FromSeconds(5)));

        Assert.Null(queue.Enqueue(BookOf("b"), PenE));
        Assert.Null(queue.EnqueueAgain(failed, PenE));
        Assert.Empty(queue.Pending);
    }

    /// <summary>A big book goes back to a slow pen for minutes; one that does not answer at all is another thing.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Stopping_WaitsAsLongAsThePenAnswers(bool answers)
    {
        var end = new TaskCompletionSource();
        FakeWriter? writer = null;
        writer = new FakeWriter(async (_, _) =>
        {
            for (var i = 0; answers && i < 12; i++)
            {
                await Task.Delay(100);
                writer!.Progress!.Report(i);
            }
            if (!answers) await end.Task;
            return WriteOutcome.Written;
        });
        await using var queue = new TransferQueue(new FakeDownloader((_, _) => Task.FromResult("x")), writer);
        var job = queue.Enqueue(BookOf("a"), PenE)!;
        await WaitUntil(() => job.State == TransferState.Copying);

        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(answers, await queue.StopAsync(TimeSpan.FromMilliseconds(500)));
        Assert.Equal(answers, job.IsFinished);
        if (answers) Assert.InRange(watch.Elapsed.TotalSeconds, 0.9, 30);
        end.TrySetResult();
    }
}

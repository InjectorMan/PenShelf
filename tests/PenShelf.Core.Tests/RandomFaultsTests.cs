using System.Collections.Concurrent;
using System.Security.Cryptography;
using PenShelf.Core.Backups;
using PenShelf.Core.Catalog;
using PenShelf.Core.Library;
using PenShelf.Core.Pen;
using PenShelf.Core.Sounds;
using PenShelf.Core.Transfers;

namespace PenShelf.Core.Tests;

/// <summary>
/// Random faults, cancellations, loose cables and other pens at every step of a transfer that replaces something. Whatever
/// happens, what was on the pen is still there, or the job says that it is only among the backups. The attempt without any
/// fault succeeds, and undoing it brings back exactly what was there.
/// </summary>
/// <remarks>More of it: FAULTS_ROUNDS=3000 FAULTS_FROM=1000 FAULTS_AT_ONCE=50 dotnet test … --filter RandomFaults</remarks>
public sealed class RandomFaultsTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "penshelf-faults-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static int Setting(string name, int otherwise) =>
        int.TryParse(Environment.GetEnvironmentVariable(name), out var value) ? value : otherwise;

    private enum Kind { Book, BookWithTwoFiles, Restore, RestoreInsteadOfAnotherName, Sound }

    [Fact]
    public async Task NothingDisappears_WithoutAWord()
    {
        var ends = new ConcurrentQueue<string>();
        // Most of the time they wait: without room the writer gives the system a moment to count it.
        await Parallel.ForEachAsync(Enumerable.Range(Setting("FAULTS_FROM", 1), Setting("FAULTS_ROUNDS", 60)),
            new ParallelOptions { MaxDegreeOfParallelism = Setting("FAULTS_AT_ONCE", 20) },
            async (seed, _) => await new Round(seed, Path.Combine(_dir, $"{seed}")).RunAsync(ends));
        foreach (var end in ends.GroupBy(e => e).OrderBy(g => g.Key)) output.WriteLine($"{end.Key}: {end.Count()}");
    }

    private sealed class Round
    {
        private const string Stranger = "cizi.bnl", Song = "Rec/Rec306.wav";
        private readonly Random _random;
        private readonly List<string> _log = [];
        private readonly Kind _kind;
        private readonly string _dir, _pen;
        private readonly Dictionary<string, byte[]> _old = [], _new = [];
        private readonly byte[] _stranger;
        private readonly FaultyWriter _writer;
        private readonly Downloader _downloader;
        private readonly BackupStore _store;
        private readonly TransferQueue _queue;
        private PenDrive _drive;

        public Round(int seed, string dir)
        {
            (_random, _kind, _dir, _pen) = (new Random(seed), (Kind)(seed % 5), dir, Path.Combine(dir, "pen"));
            _log.Add($"{_kind}, seed {seed}");
            Directory.CreateDirectory(Path.Combine(_pen, "Rec"));
            _stranger = Data(500);
            string[] names = _kind switch
            {
                Kind.Sound => [Song],
                Kind.Book => [_random.Next(3) == 0 ? "nova.bnl" : "a.bnl"],
                Kind.BookWithTwoFiles => ["a.bnl", _random.Next(3) == 0 ? "nova.bnl" : "b.bnl"],
                _ => ["a.bnl"],
            };
            foreach (var name in names) _new[name] = Data(_random.Next(1000, 6000));
            _old[_kind switch { Kind.Sound => Song, Kind.RestoreInsteadOfAnotherName => "novejsi.bnl", _ => "a.bnl" }] = Data(_random.Next(1000, 6000));
            if (_kind is Kind.Book or Kind.BookWithTwoFiles)
                foreach (var name in new[] { "b.bnl", "starsi.bnl" })
                    if (_random.Next(2) == 0) _old[name] = Data(_random.Next(1000, 6000));
            foreach (var (name, data) in _old) File.WriteAllBytes(Path.Combine(_pen, name), data);
            File.WriteAllBytes(Path.Combine(_pen, Stranger), _stranger);

            // Without room for both versions the old one has to go first; everything here is small, so the reserve is as well.
            var used = _old.Values.Sum(v => v.Length) + _stranger.Length;
            var room = _random.Next(2) == 0 ? 1_000_000
                : Math.Max(used, _stranger.Length + _new.Values.Sum(v => v.Length) + FaultyWriter.Reserve + _random.Next(200));
            _writer = new FaultyWriter(new PenWriter(root => Directory.Exists(root)
                ? room - Directory.GetFiles(root, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length) : null), Point);
            _downloader = new Downloader(Path.Combine(dir, "downloads"), _new);
            _store = new BackupStore(new AppPaths(Path.Combine(dir, "app")), freeSpace: _ => long.MaxValue);
            _queue = new TransferQueue(_downloader, _writer, _store);
            _drive = new PenDrive(_pen, "ALBI", 1000, 1000) { Connection = 1 };
        }

        private byte[] Data(int length)
        {
            var data = new byte[length];
            _random.NextBytes(data);
            return data;
        }

        private static string Sha(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

        // ---- faults ----

        private bool _isUnplugged, _isReplaced, _isCalm;
        private TransferJob? _job;

        private string Away => _pen + "-away";

        /// <summary>The transfer has got here; something may happen.</summary>
        private void Point(string where)
        {
            // Another pen would take everything.
            if (_isUnplugged && !_isReplaced) throw new PenUnavailableException("gone at " + where);
            if (_isCalm || _isReplaced || _random.NextDouble() >= 0.12) return;
            var fault = _random.Next(5);
            _log.Add($"   {(fault switch { 0 => "fault", 1 => "denied", 2 => "canceled", 3 => "unplugged", _ => "another pen" })} at {where}");
            switch (fault)
            {
                case 0: throw new IOException("fault at " + where);
                case 1: throw new UnauthorizedAccessException("denied at " + where);
                case 2:
                    _job?.Cancel();
                    break;
                case 3:
                    Unplug();
                    throw new PenUnavailableException("unplugged at " + where);
                default:
                    Unplug();
                    _isReplaced = true;
                    Directory.CreateDirectory(_pen);
                    File.WriteAllBytes(Path.Combine(_pen, Stranger), _stranger);
                    _queue.EndWithoutPen([_drive with { Connection = 1000 }]);
                    throw new PenUnavailableException("another pen at " + where);
            }
        }

        private void Unplug()
        {
            _isUnplugged = true;
            Directory.Move(_pen, Away);
        }

        private void PlugIn()
        {
            if (!_isUnplugged) return;
            if (_isReplaced) Directory.Delete(_pen, recursive: true);
            Directory.Move(Away, _pen);
            (_isUnplugged, _isReplaced) = (false, false);
            _drive = _drive with { Connection = _drive.Connection + 1 };
        }

        // ---- the transfer ----

        public async Task RunAsync(ConcurrentQueue<string> ends)
        {
            var original = Content();
            for (var attempt = 1; ; attempt++)
            {
                PlugIn();
                _isCalm = attempt == 4;
                _downloader.IsOffline = !_isCalm && _random.Next(8) == 0;
                if (!_isCalm && _random.Next(8) == 0) Unplug(); // it was ordered again too early
                var cancelsAtOnce = !_isCalm && _random.Next(8) == 0;
                _log.Add($"attempt {attempt}: {string.Join(" ", Content().Keys.Order())}{(_isUnplugged ? ", unplugged" : "")}"
                    + $"{(_downloader.IsOffline ? ", offline" : "")}{(cancelsAtOnce ? ", canceled at once" : "")}");
                _job = _job is null ? Order(await SourceAsync()) : _queue.EnqueueAgain(_job, _drive);
                if (cancelsAtOnce) _job!.Cancel();
                await EndAsync(_job!);
                ends.Enqueue($"{_kind} {_job!.State}{(_job.HasLostOld ? " with a loss" : "")}");
                Check(_job, hasLooked: !cancelsAtOnce);
                if (_job.State == TransferState.Done) break;
                if (_isCalm) Fail("the attempt without any fault did not succeed");
            }

            // "Undo" as the app does it.
            if (_job.CanUndo)
            {
                PlugIn();
                _isCalm = true;
                IReadOnlyList<PenFileRef> written = _new.Select(n => new PenFileRef(n.Key, "K", n.Value.Length)).ToList();
                foreach (var backup in _job.Backups)
                {
                    var undo = _queue.EnqueueRestore(_drive, backup, written)!;
                    await EndAsync(undo);
                    if (undo.State != TransferState.Done) Fail($"undoing has failed: {undo.Exception}");
                    written = [];
                }
                if (!Content().OrderBy(f => f.Key).SequenceEqual(original.OrderBy(f => f.Key))) Fail($"undoing left {string.Join(" ", Content().Keys)}");
            }
            PlugIn();
            await _queue.DisposeAsync();
            Directory.Delete(_dir, recursive: true);
        }

        private async Task<BackupEntry?> SourceAsync()
        {
            if (_kind is not (Kind.Restore or Kind.RestoreInsteadOfAnotherName)) return null;
            var elsewhere = Path.Combine(_dir, "elsewhere");
            Directory.CreateDirectory(elsewhere);
            await File.WriteAllBytesAsync(Path.Combine(elsewhere, "a.bnl"), _new["a.bnl"]);
            return await _store.CreateAsync(elsewhere, "a.bnl", new BackupInfo("K", "ALBI", BackupReason.Deleted), null, CancellationToken.None);
        }

        private TransferJob? Order(BackupEntry? source)
        {
            var replaces = _old.Select(o => new PenFileRef(o.Key, "K", o.Value.Length)).ToList();
            if (source is not null) return _queue.EnqueueRestore(_drive, source, replaces);
            if (_kind == Kind.Sound)
            {
                var file = Path.Combine(_dir, "sound.wav");
                File.WriteAllBytes(file, _new[Song]);
                return _queue.EnqueueSound(_drive, new SoundFile(file, Song), "S", replaces[0]);
            }
            return _queue.Enqueue(new Book
            {
                Id = "k", Title = "K", PageUrl = "k",
                Files = _new.Select(n => new BookFile { FileName = n.Key, Url = n.Key, Size = n.Value.Length, Sha256 = Sha(n.Value) }).ToList(),
            }, _drive, replaces);
        }

        private async Task EndAsync(TransferJob job)
        {
            for (var i = 0; i < 3000 && !(job.IsFinished && _queue.Pending.Count == 0); i++) await Task.Delay(2);
            if (!job.IsFinished) Fail("it has never ended");
            _log.Add($"   -> {job.State} {job.Error}{(job.HasLostOld ? ", old one lost" : "")}, backups {string.Join(" ", job.Backups.Select(b => b.FileName))}, "
                + $"pen {string.Join(" ", Content().Keys.Order())} {job.Exception?.Message}");
        }

        // ---- promises ----

        /// <summary>Finished files on the right pen, wherever it is.</summary>
        private Dictionary<string, string> Content()
        {
            var root = _isUnplugged ? Away : _pen;
            return Directory.GetFiles(root, "*", SearchOption.AllDirectories).Where(f => !f.EndsWith(".part", StringComparison.Ordinal))
                .ToDictionary(f => Path.GetRelativePath(root, f).Replace('\\', '/'), f => Sha(File.ReadAllBytes(f)));
        }

        private bool IsAmong(IEnumerable<BackupEntry> backups, string name, string sha) =>
            backups.Any(b => b.FileName == name && File.Exists(_store.PathOf(b)) && Sha(File.ReadAllBytes(_store.PathOf(b))) == sha);

        /// <param name="hasLooked">The job has got to the pen, or at least could have.</param>
        private void Check(TransferJob job, bool hasLooked)
        {
            var now = Content();
            if (now.GetValueOrDefault(Stranger) != Sha(_stranger)) Fail("a file of somebody else has changed");
            if (_isReplaced && Directory.GetFiles(_pen, "*", SearchOption.AllDirectories).Length != 1) Fail("something was written to another pen");
            if (!_isUnplugged && hasLooked && Directory.GetFiles(_pen, "*.part", SearchOption.AllDirectories).Length > 0) Fail("something unfinished was left");

            var isDone = job.State == TransferState.Done;
            foreach (var (name, data) in _old)
            {
                if (now.GetValueOrDefault(name) == Sha(data)) continue;
                if (!isDone && !job.HasLostOld) Fail($"{name} is not on the pen, and nobody says so");
                if (!IsAmong(isDone ? job.Backups : _store.List(), name, Sha(data))) Fail($"{name} is nowhere");
            }
            foreach (var (name, data) in _new)
                if (isDone && now.GetValueOrDefault(name) != Sha(data)) Fail($"{name} is not on the pen although it is done");

            // One that has not got to the pen only repeats what the attempt before it had to say.
            if (job is { HasLostOld: true, HasChangedPen: true } && !_isUnplugged && _old.All(o => now.GetValueOrDefault(o.Key) == Sha(o.Value)))
                Fail("nothing is lost, and yet it says so");
            if (!isDone && !job.HasLostOld && now.Count != _old.Count + 1) Fail("something new was left, although it is not done");
        }

        private void Fail(string what) => throw new InvalidOperationException($"{what}\n{string.Join("\n", _log)}");
    }

    private sealed class Downloader(string dir, Dictionary<string, byte[]> files) : IBookDownloader
    {
        public bool IsOffline { get; set; }

        public async Task<string> GetAsync(BookFile file, IProgress<long>? progress, CancellationToken ct)
        {
            if (IsOffline) throw new DownloadFailedException("offline");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, file.Sha256!);
            if (!File.Exists(path)) await File.WriteAllBytesAsync(path, files[file.FileName], ct);
            return path;
        }
    }

    /// <summary>The real writer, with something that may happen at every step.</summary>
    private sealed class FaultyWriter(PenWriter inner, Action<string> point) : IPenFileWriter
    {
        public const int Reserve = 1000;

        private sealed class Progress(Action<long> report) : IProgress<long>
        {
            public void Report(long value) => report(value);
        }

        public async Task<WriteOutcome> WriteAsync(string penRoot, string sourcePath, string fileName, IProgress<long>? progress,
            Action? onVerifying, CancellationToken ct, Func<Task>? makeWay = null, long? reserve = PenWriter.SpaceReserve)
        {
            point("the start of " + fileName);
            return await inner.WriteAsync(penRoot, sourcePath, fileName,
                new Progress(bytes =>
                {
                    progress?.Report(bytes);
                    point("writing of " + fileName);
                }),
                () =>
                {
                    onVerifying?.Invoke();
                    point("verifying of " + fileName);
                }, ct,
                makeWay is null ? null : async () =>
                {
                    point("making way for " + fileName);
                    await makeWay();
                    point("naming of " + fileName);
                }, reserve > 0 ? Reserve : reserve);
        }

        public async Task DeleteAsync(string penRoot, string fileName, CancellationToken ct)
        {
            point("deleting of " + fileName);
            await inner.DeleteAsync(penRoot, fileName, ct);
            point("the end of deleting of " + fileName);
        }

        public Task NameSoundAsync(string penRoot, string path, string name, CancellationToken ct) => inner.NameSoundAsync(penRoot, path, name, ct);
        public void RemoveLeftovers(string penRoot) => inner.RemoveLeftovers(penRoot);

        /// <summary>The queue counts with the real reserve.</summary>
        public long? FreeSpace(string penRoot) => inner.FreeSpace(penRoot) + PenWriter.SpaceReserve;
    }
}

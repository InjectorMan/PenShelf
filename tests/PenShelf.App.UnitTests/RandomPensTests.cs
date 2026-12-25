using System.Collections.Concurrent;
using System.Security.Cryptography;
using PenShelf.App.ViewModels;
using PenShelf.Core;
using PenShelf.Core.Backups;
using PenShelf.Core.Catalog;
using PenShelf.Core.Library;
using PenShelf.Core.Pen;
using PenShelf.Core.Sounds;
using PenShelf.Core.Transfers;

namespace PenShelf.App.UnitTests;

/// <summary>
/// Two pens, many transfers, loose cables, "Try again", "Undo", backups that are restored and the end of the app, in a random order.
/// The pens are exchanged at any time, also while the user is being asked which one it is. A model knows what the user had seen on the
/// pen when they ordered something. After every transfer it checks that nothing else has changed, on neither of the pens, and in every
/// quiet moment that the window tells exactly what is missing. Sometimes the pens have nearly the same books, or hardly any; a round
/// ends when not even the best app could tell them apart.
/// </summary>
/// <remarks>More of it: PENS_ROUNDS=3000 PENS_FROM=1000 PENS_AT_ONCE=40 dotnet test … --filter RandomPens</remarks>
public sealed class RandomPensTests(ITestOutputHelper output)
{
    private static int Setting(string name, int otherwise) => int.TryParse(Environment.GetEnvironmentVariable(name), out var value) ? value : otherwise;

    static RandomPensTests() => TransferQueue.LeavingTime = TimeSpan.Zero;

    [Fact]
    public async Task EveryPenKeepsItsFiles_AndTheWindowTellsWhatIsMissing()
    {
        var dir = Path.Combine(Path.GetTempPath(), "penshelf-pens-" + Guid.NewGuid().ToString("N"));
        var (failures, stats) = (new ConcurrentQueue<string>(), new ConcurrentDictionary<string, int>());
        await Parallel.ForEachAsync(Enumerable.Range(Setting("PENS_FROM", 1), Setting("PENS_ROUNDS", 60)),
            new ParallelOptions { MaxDegreeOfParallelism = Setting("PENS_AT_ONCE", 8) }, async (seed, _) =>
            {
                var round = new Round(seed, Path.Combine(dir, $"{seed}"), stats);
                if (await WindowThread.RunAsync(round.RunAsync) is { } ex)
                    failures.Enqueue($"=== seed {seed}: {(ex is RoundException ? ex.Message : ex)}\n{string.Join("\n", round.Log)}");
            });
        foreach (var (what, count) in stats.OrderBy(s => s.Key)) output.WriteLine($"{what}: {count}");
        string KindOf(string failure) => System.Text.RegularExpressions.Regex.Replace(failure.Split('\n')[0], @"seed \d+|#\d+|:[0-9a-f]{4}|\S+\.(bnl|wav)", "");
        if (!failures.IsEmpty) Assert.Fail($"{failures.Count} rounds; the shortest one of every kind:\n{string.Join("\n\n", failures.GroupBy(KindOf).Select(g => $"{g.Count()}x {g.MinBy(f => f.Length)}"))}");
        if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
    }

    private sealed class RoundException(string message) : Exception(message);

    /// <summary>The failed jobs belong to the thread of the window, so every round has one of its own.</summary>
    private sealed class WindowThread : SynchronizationContext
    {
        private readonly BlockingCollection<(SendOrPostCallback, object?)> _work = [];

        public override void Post(SendOrPostCallback d, object? state) => _work.Add((d, state));

        public static async Task<Exception?> RunAsync(Func<Task> round)
        {
            var end = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _ = Task.Delay(TimeSpan.FromSeconds(40)).ContinueWith(_ => end.TrySetResult(new RoundException("the window hangs")), TaskScheduler.Default);
            new Thread(() =>
            {
                var window = new WindowThread();
                SetSynchronizationContext(window);
                var task = round();
                task.ContinueWith(_ => window.Post(_ => { }, null), TaskScheduler.Default);
                while (!task.IsCompleted)
                {
                    var (work, state) = window._work.Take();
                    work(state);
                }
                end.TrySetResult(task.Exception?.InnerException);
            }) { IsBackground = true }.Start();
            return await end.Task;
        }
    }

    /// <summary>One of the two pens, wherever it is.</summary>
    private sealed class Pen(string name, string home)
    {
        public string Name { get; } = name;
        /// <summary>Its files when it is not connected.</summary>
        public string Home { get; } = home;
        public string? Mount { get; set; }
        public string Where => Mount ?? Home;
        /// <summary>What was on it after the last job or the last recording.</summary>
        public Dictionary<string, string> Files { get; set; } = [];
    }

    private sealed class Drives : IDriveProvider
    {
        public List<string> Roots { get; } = [];

        public IReadOnlyList<DriveSnapshot> GetDrives()
        {
            lock (Roots) return Roots.Select(r => new DriveSnapshot(r, "ALBI", DriveType.Removable, true, 16_000_000_000, 1_000_000_000)).ToList();
        }
    }

    private sealed class Downloader(string dir, Func<string, byte[]> content) : IBookDownloader
    {
        private int _count;
        public bool IsOffline { get; set; }

        public async Task<string> GetAsync(BookFile file, IProgress<long>? progress, CancellationToken ct)
        {
            await Task.Yield();
            if (Interlocked.Increment(ref _count) % 3 == 0) await Task.Delay(25, ct);
            if (IsOffline) throw new DownloadFailedException("offline");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, file.Sha256!);
            if (File.Exists(path)) return path;
            var unfinished = path + Guid.NewGuid().ToString("N");
            await File.WriteAllBytesAsync(unfinished, content(file.FileName), ct);
            File.Move(unfinished, path, overwrite: true);
            return path;
        }
    }

    /// <summary>The real writer, with something that may happen at every step.</summary>
    /// <param name="changes">Until now all the files on the pen have been as before the transfer.</param>
    private sealed class Writer(PenWriter inner, Action<string, string> point, Action changes) : IPenFileWriter
    {
        private sealed class Progress(Action<long> report) : IProgress<long>
        {
            public void Report(long value) => report(value);
        }

        public async Task<WriteOutcome> WriteAsync(string penRoot, string sourcePath, string fileName, IProgress<long>? progress,
            Action? onVerifying, CancellationToken ct, Func<Task>? makeWay = null, long? reserve = PenWriter.SpaceReserve)
        {
            point(penRoot, "the start of " + fileName);
            return await inner.WriteAsync(penRoot, sourcePath, fileName,
                new Progress(bytes =>
                {
                    progress?.Report(bytes);
                    point(penRoot, "writing of " + fileName);
                }),
                () =>
                {
                    onVerifying?.Invoke();
                    changes();
                    point(penRoot, "verifying of " + fileName);
                }, ct,
                makeWay is null ? null : async () =>
                {
                    point(penRoot, "making way for " + fileName);
                    await makeWay();
                    point(penRoot, "naming of " + fileName);
                }, reserve > 0 ? 0 : reserve);
        }

        public async Task DeleteAsync(string penRoot, string fileName, CancellationToken ct)
        {
            changes();
            point(penRoot, "deleting of " + fileName);
            await inner.DeleteAsync(penRoot, fileName, ct);
            point(penRoot, "the end of deleting of " + fileName);
        }

        public Task NameSoundAsync(string penRoot, string path, string name, CancellationToken ct) => inner.NameSoundAsync(penRoot, path, name, ct);
        public void RemoveLeftovers(string penRoot) => inner.RemoveLeftovers(penRoot);

        /// <summary>The queue counts with the real reserve, and everything here is small.</summary>
        public long? FreeSpace(string penRoot) => inner.FreeSpace(penRoot) + PenWriter.SpaceReserve;
        public Task<long?> FreeSpaceAsync(string penRoot, long wanted, CancellationToken ct) => Task.FromResult(FreeSpace(penRoot));
    }

    private sealed class Round
    {
        private static readonly string[] Stickers = ["Rec/Rec301.wav", "Rec/Rec302.wav"];
        /// <summary>The names under which the two books may be on a pen.</summary>
        private static readonly Dictionary<string, string[]> NamesOf = new() { ["X"] = ["a.bnl", "b.bnl", "x-stara.bnl"], ["Y"] = ["y.bnl", "y-stara.bnl"] };

        private readonly Random _random, _faults;
        private readonly string _dir;
        private readonly ConcurrentDictionary<string, int> _stats;
        private readonly Pen[] _pens;
        private readonly string[] _mounts;
        private readonly Drives _drives = new();
        private readonly PenWatcher _watcher;
        private readonly BackupStore _store;
        private readonly Downloader _downloader;
        private readonly TransferQueue _queue;
        private readonly FailedJobs _failed;
        private readonly OverlayHost _overlay = new();
        private readonly LeavingViewModel _leaving;
        private readonly Book[] _books;
        private readonly Dictionary<string, byte[]> _new = [];
        private readonly HashSet<string> _newShas;
        private readonly double _faultRate;
        /// <summary>Held by whoever changes a pen or the model of it.</summary>
        private readonly Lock _lock = new();
        private readonly ConcurrentDictionary<long, Pen> _penOf = new();
        /// <summary>What the user knew to be on the pen when they ordered the job.</summary>
        private readonly ConcurrentDictionary<TransferJob, Dictionary<string, string>> _known = new();
        /// <summary>The file that was on the pen instead of the one the user knew about.</summary>
        private readonly ConcurrentDictionary<TransferJob, string> _found = new();
        /// <summary>Gone from the pen although nothing was done.</summary>
        private readonly Dictionary<(Pen Pen, string Name), string> _missing = [];
        private readonly List<TransferJob> _ended = [];
        private readonly ConcurrentDictionary<TransferJob, bool> _checked = new();
        private readonly ConcurrentQueue<string> _problems = new();
        private PenDrive? _shown;
        private PenContent? _content;
        private Dictionary<string, string> _shownFiles = [];
        private TransferJob? _undoable;
        private long _shownConnections;
        private int _contents, _failedDeletions;
        private bool _hasLeft;

        /// <summary>There may be no other books on the pens than those of the transfers, so nobody can tell whose they are.</summary>
        private readonly bool _isBare;
        /// <summary>What the app can know about the pen of a connection: its books, and those that a transfer was just changing.</summary>
        private readonly Dictionary<long, (Dictionary<string, long> Books, HashSet<string> Unsure)> _memory = [];
        /// <summary>The running job may have changed some of its files already.</summary>
        private bool _mayHaveChanged;
        /// <summary>One of the pens looks like the other one did, so whatever comes next is excused.</summary>
        private bool _isAmbiguous;
        /// <summary>The one the window is just learning about.</summary>
        private TransferJob? _finishing;

        public ConcurrentQueue<string> Log { get; } = new();

        public Round(int seed, string dir, ConcurrentDictionary<string, int> stats)
        {
            (_random, _faults, _dir, _stats) = (new Random(seed), new Random(seed * 7919), dir, stats);
            var isFull = _random.Next(4) == 0;
            _faultRate = _random.Next(3) switch { 0 => 0, 1 => 0.02, _ => 0.06 };
            foreach (var name in new[] { "a.bnl", "b.bnl", "y.bnl" }) _new[name] = Data();
            _newShas = _new.Values.Select(Sha).ToHashSet();
            _books = [BookOf("X", "a.bnl", "b.bnl"), BookOf("Y", "y.bnl")];
            _mounts = [Path.Combine(dir, "m1"), Path.Combine(dir, "m2")];
            _pens = [new Pen("A", Path.Combine(dir, "pen-A")), new Pen("B", Path.Combine(dir, "pen-B"))];
            var shared = NamesOf.Values.SelectMany(n => n).ToDictionary(n => n, _ => Data());
            _isBare = _random.Next(3) == 0;
            var common = _random.Next(3) == 0 ? null : Data();
            foreach (var pen in _pens)
            {
                Directory.CreateDirectory(Path.Combine(pen.Home, "Rec"));
                void Put(string name, byte[] data) => File.WriteAllBytes(Path.Combine(pen.Home, name), data);
                if (!_isBare) Put("jen-jedna.bnl", common ?? Data()); // the same one, or each its own
                foreach (var (name, data) in shared) if (_random.Next(_isBare ? 4 : 2) == 0) Put(name, data);
                foreach (var name in Stickers) if (_random.Next(2) == 0) Put(name, Data());
                pen.Files = Snapshot(pen);
            }

            _watcher = new PenWatcher(_drives, TimeSpan.FromHours(1));
            _store = new BackupStore(new AppPaths(Path.Combine(dir, "app")), freeSpace: _ => long.MaxValue);
            _downloader = new Downloader(Path.Combine(dir, "downloads"), name => _new[name]);
            _queue = new TransferQueue(_downloader, new Writer(new PenWriter(root => Directory.Exists(root)
                ? (isFull ? 26_000 : 1_000_000) - Directory.GetFiles(root, "*", SearchOption.AllDirectories).Sum(SizeOf) : null), Point, () => _mayHaveChanged = true), _store);
            _failed = new FailedJobs(_queue, _watcher.Find);
            _failed.GivenUp += job =>
            {
                if (_finishing is { } now && _penOf[now.Pen.Connection] is var its && its != _penOf[job.Pen.Connection])
                    Problem($"{Name(job)} of {_penOf[job.Pen.Connection].Name} is forgotten because of {Name(now)} on {its.Name}");
            };
            _leaving = new LeavingViewModel(_queue, _failed, _overlay);
            _watcher.PensChanged += (_, pens) => _queue.EndWithoutPen(pens);
            _queue.JobChanged += (_, job) =>
            {
                if (job is not { IsFinished: true, HasStarted: true }) return;
                try
                {
                    CheckEnd(job);
                }
                catch (Exception ex) // it would end the queue
                {
                    Problem(ex.ToString());
                }
                _checked[job] = true;
            };
            Say($"seed {seed}{(isFull ? ", full" : "")}, faults {_faultRate}");
            foreach (var pen in _pens) Say($"   {pen.Name}: {Show(pen.Files)}");
        }

        private static long SizeOf(string file)
        {
            try
            {
                return new FileInfo(file).Length;
            }
            catch (IOException)
            {
                return 0;
            }
        }

        private byte[] Data()
        {
            var data = new byte[1000 + 7 * ++_contents + 400 * _random.Next(10)]; // every one has another size, like real books
            _random.NextBytes(data);
            return data;
        }

        private static string Sha(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

        private Book BookOf(string id, params string[] names) => new()
        {
            Id = id, Title = id, PageUrl = id,
            Files = names.Select(n => new BookFile { FileName = n, Url = n, Size = _new[n].Length, Sha256 = Sha(_new[n]) }).ToList(),
        };

        /// <summary>Finished files on the pen, wherever it is.</summary>
        private static Dictionary<string, string> Snapshot(Pen pen) =>
            Directory.GetFiles(pen.Where, "*", SearchOption.AllDirectories).Where(f => !f.EndsWith(".part", StringComparison.Ordinal))
                .ToDictionary(f => Path.GetRelativePath(pen.Where, f).Replace('\\', '/'), f => Sha(File.ReadAllBytes(f)));

        private static string Show(IReadOnlyDictionary<string, string> files) => string.Join(" ", files.OrderBy(f => f.Key).Select(f => $"{f.Key}:{f.Value[..4]}"));

        private static string Name(TransferJob job) =>
            $"#{job.Number} {job.Kind} {job.Book?.Title ?? job.Sound?.PenPath ?? string.Join("+", job.Targets.Select(t => t.FileName).Concat(job.Sources.Select(b => b.FileName)))}"
            + (job.Replaces.Count > 0 ? $" instead of {string.Join("+", job.Replaces.Select(r => r.FileName))}" : "");

        private void Say(string what) => Log.Enqueue(what);
        private void Count(string what) => _stats.AddOrUpdate(what, 1, (_, n) => n + 1);

        private void Problem(string what)
        {
            if (_isAmbiguous) return;
            Say("   ### " + what);
            _problems.Enqueue(what);
        }

        private static Dictionary<string, long> BooksOf(Pen pen) => Directory.GetFiles(pen.Where, "*.bnl").ToDictionary(f => Path.GetFileName(f), SizeOf);

        /// <summary>The pen has the books that the app remembers from that connection.</summary>
        private bool IsLike(long connection, Pen pen)
        {
            var ((then, unsure), now) = (_memory[connection], BooksOf(pen));
            var names = now.Keys.Union(then.Keys).Except(unsure).ToList();
            return names.Count > 0 && names.All(n => now.TryGetValue(n, out var size) && then.TryGetValue(n, out var before) && size == before);
        }

        // ---- what may happen, on the thread of the queue ----

        private void Point(string root, string where)
        {
            bool isUnplugged;
            lock (_lock)
            {
                if (_faults.NextDouble() >= _faultRate) return;
                isUnplugged = _faults.Next(2) == 0;
            }
            if (!isUnplugged)
            {
                Say($"      ! fault at {where}");
                if (where.StartsWith("deleting", StringComparison.Ordinal)) _failedDeletions++;
                throw new IOException("fault at " + where);
            }
            if (_pens.FirstOrDefault(p => p.Mount == root) is not { } pen) return;
            Say($"      ! {pen.Name} unplugged at {where}");
            Unplug(pen);
            throw new PenUnavailableException("unplugged at " + where);
        }

        private void Unplug(Pen pen)
        {
            lock (_lock)
            {
                if (pen.Mount is not { } mount) return;
                lock (_drives.Roots) _drives.Roots.Remove(mount);
                Directory.Move(mount, pen.Home);
                for (var i = 0; i < 10; i++)
                    try
                    {
                        if (Directory.Exists(mount)) Directory.Delete(mount, recursive: true);
                        File.WriteAllText(mount, ""); // so that nobody can make the folder again, as on a real system
                        break;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                    }
                pen.Mount = null;
            }
        }

        /// <summary>A job has just ended, and the next one has not begun yet.</summary>
        private void CheckEnd(TransferJob job)
        {
            lock (_lock)
            {
                var mine = _penOf[job.Pen.Connection];
                var isUnsure = _mayHaveChanged && job.Error == TransferError.PenGone;
                _mayHaveChanged = false;
                // One that has not even found its pen says nothing new about it.
                if (isUnsure || job.Error != TransferError.PenGone)
                {
                    _memory[job.Pen.Connection] = (BooksOf(mine), isUnsure ? TransferQueue.TouchedFiles(job).ToHashSet(StringComparer.OrdinalIgnoreCase) : []);
                    // The other pen may have been connected before the transfer noticed that its own was gone.
                    _isAmbiguous |= _pens.Any(p => p != mine && p.Mount is not null && IsLike(job.Pen.Connection, p));
                }
                Say($"   -> {Name(job)} on {mine.Name}{job.Pen.Connection}: {job.State} {job.Error}{(job.HasLostOld ? " LOST " + string.Join(" ", job.AllLost.Select(b => b.FileName)) : "")} {job.Exception?.Message}");
                Count($"{job.Kind} {job.State}{(job.HasLostOld ? " with a loss" : "")}");
                foreach (var pen in _pens)
                {
                    var (before, after) = (pen.Files, Snapshot(pen));
                    pen.Files = after;
                    var gone = before.Where(f => after.GetValueOrDefault(f.Key) != f.Value).ToList();
                    var added = after.Where(f => before.GetValueOrDefault(f.Key) != f.Value).ToList();
                    if (pen == mine)
                    {
                        Say($"      {pen.Name}: {Show(after)}");
                        CheckMine(job, pen, gone, added);
                    }
                    else if (gone.Count + added.Count > 0) Problem($"{Name(job)} has changed the other pen {pen.Name}");
                }
            }
        }

        private bool IsInBackups(string name, string sha) =>
            _store.List().Any(b => b.FileName == name && b.Sha256 == sha && File.Exists(_store.PathOf(b)) && Sha(File.ReadAllBytes(_store.PathOf(b))) == sha);

        private void CheckMine(TransferJob job, Pen pen, List<KeyValuePair<string, string>> gone, List<KeyValuePair<string, string>> added)
        {
            var isDone = job.State == TransferState.Done;
            var after = pen.Files;
            var touched = TransferQueue.TouchedFiles(job).Concat(job.AllLost.Concat(job.Backups).Select(b => b.FileName)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            // A part of what is new, from the attempt before; it goes away when the old version comes back.
            bool IsPart(string name, string sha) => job.Book?.Files.Any(f => f.FileName == name && f.Sha256 == sha) == true
                || job.Sources.Any(b => (job.NewFileName ?? b.FileName) == name && b.Sha256 == sha);
            foreach (var (name, sha) in gone)
            {
                if (!isDone && IsPart(name, sha)) continue;
                // The user wanted it to go away, whatever the job says in the end.
                var isWanted = isDone || job.Targets.Any(t => t.FileName == name);
                if (!touched.Contains(name)) Problem($"{Name(job)} has changed {name}");
                if (!_newShas.Contains(sha) && !IsInBackups(name, sha)) Problem($"{name}:{sha[..4]} is nowhere after {Name(job)}");
                if (isWanted && _known[job].GetValueOrDefault(name) != sha && !_newShas.Contains(sha)) // that one the user has just ordered
                    Problem($"{Name(job)} has taken away {name}:{sha[..4]}, which the user did not know about ({_known[job].GetValueOrDefault(name)?[..4] ?? "nothing"})");
                if (!isWanted && !job.HasLostOld) Problem($"{name}:{sha[..4]} is gone after {Name(job)} {job.State}, and it does not say so");
                if (!isWanted && !after.ContainsKey(name)) _missing[(pen, name)] = sha;
            }
            if (isDone)
            {
                if (job.Book is { } book && book.Files.Any(f => after.GetValueOrDefault(f.FileName) != f.Sha256)) Problem($"{Name(job)} is done and the book is not there");
                if (job.Sources.Any(b => after.GetValueOrDefault(job.NewFileName ?? b.FileName) != b.Sha256)) Problem($"{Name(job)} is done and the backup is not there");
                if (job.Kind == TransferKind.Delete && job.Targets.Any(t => after.ContainsKey(t.FileName))) Problem($"{Name(job)} is done and the file is still there");
                // The user has got what they wanted, so nothing is missing any more, not even what an earlier attempt has taken away for it.
                foreach (var name in touched.Concat(job.Book is null ? [] : NamesOf[job.Book.Id])
                    .Concat(_ended.Where(e => e.IsSameAs(job) && _penOf[e.Pen.Connection] == pen).SelectMany(TransferQueue.TouchedFiles))) _missing.Remove((pen, name));
                // On a pen that cannot be recognized the app believes the user, who has restored what was missing.
                if (_isBare) foreach (var key in _missing.Where(m => job.Sources.Any(b => b.Sha256 == m.Value)).Select(m => m.Key).ToList()) _missing.Remove(key);
            }
            // Without the pen nobody can take it away.
            else if (!job.HasLostOld && pen.Mount is not null && job.Error != TransferError.PenGone && _failedDeletions == 0
                && added.Any(a => IsPart(a.Key, a.Value) && !job.Backups.Any(b => b.FileName == a.Key && b.Sha256 == a.Value)))
                Problem($"{Name(job)} {job.State} has left {string.Join(" ", added.Select(a => a.Key))}");
            foreach (var key in _missing.Where(m => m.Key.Pen == pen && after.GetValueOrDefault(m.Key.Name) == m.Value).Select(m => m.Key).ToList()) _missing.Remove(key);
            if (job.Exception is FileChangedException changed && after.TryGetValue(changed.FileName, out var found)) _found[job] = found;
            _ended.Add(job);
        }

        // ---- the user and the window ----

        public async Task RunAsync()
        {
            await PlugInAsync(_pens[0]);
            for (var i = _random.Next(6, 50); i > 0 && _problems.IsEmpty && !_hasLeft && !_isAmbiguous; i--)
            {
                await StepAsync();
                await RefreshAsync();
                if (_problems.IsEmpty && _random.Next(3) == 0) await RestAsync();
            }
            if (_problems.IsEmpty && !_hasLeft) await RestAsync();
            if (_isAmbiguous) Count("round with pens that nobody can tell apart");
            foreach (var pen in _pens) Unplug(pen);
            await _queue.DisposeAsync();
            await _watcher.DisposeAsync();
            if (_problems.TryPeek(out var first)) throw new RoundException(first);
            Directory.Delete(_dir, recursive: true);
        }

        private bool IsBusy(string name) => _shown is { } pen && _queue.IsFilePending(name, pen);

        private async Task StepAsync()
        {
            switch (_random.Next(24))
            {
                case < 4 when _content is not null:
                    Upload(_books[_random.Next(2)]);
                    break;
                case 4 or 5 when _content is not null:
                    Delete();
                    break;
                case 6 or 7 or 8 when _content is not null:
                    Record(Stickers[_random.Next(2)]);
                    break;
                case 9 when _content is not null:
                    Restore();
                    break;
                case 10 or 11:
                    Undo();
                    break;
                case 12 when _queue.Pending is { Count: > 0 } pending:
                    if (_random.Next(3) == 0)
                    {
                        Say("cancel all");
                        _queue.CancelAll();
                        break;
                    }
                    var job = pending[_random.Next(pending.Count)];
                    Say("cancel " + Name(job));
                    job.Cancel();
                    break;
                case 13 or 14 when _pens.Where(p => p.Mount is not null).ToList() is { Count: > 0 } there:
                    var gone = there[_random.Next(there.Count)];
                    Say($"{gone.Name} unplugged");
                    Unplug(gone);
                    if (_random.Next(2) == 0) await _watcher.CheckNowAsync();
                    break;
                case 15 or 16 or 17 when _pens.Where(p => p.Mount is null).ToList() is { Count: > 0 } away:
                    var pen = away[_random.Next(away.Count)];
                    if (_random.Next(4) == 0) RecordWithThePen(pen, Stickers[_random.Next(2)]);
                    await PlugInAsync(pen);
                    break;
                case 18 or > 19 when _failed.All.Count > 0:
                    if (_random.Next(12) > 0) await RetryAsync();
                    else Dismiss();
                    break;
                case 19 when _random.Next(4) == 0:
                    await LeaveAsync();
                    break;
            }
        }

        private void Upload(Book book)
        {
            var names = NamesOf[book.Id];
            var there = _content!.Files.Where(f => names.Contains(f.Name)).ToList();
            // It is there already, or something is just happening to it.
            if (there.Any(f => book.Files.Any(n => n.FileName == f.Name && n.Size == f.Size)) || _queue.IsPending(book.Key, _shown!) || names.Any(IsBusy)) return;
            _downloader.IsOffline = _random.Next(10) == 0;
            Order(() => _queue.Enqueue(book, _shown!, there.Select(f => new PenFileRef(f.Name, book.Title, f.Size)).ToList()));
        }

        private void Delete()
        {
            var files = _content!.Files.Select(f => new PenFileRef(f.Name, f.Name, f.Size)).Concat(_content.Sounds.Select(s => new PenFileRef(s.Path, s.Path, s.Size)))
                .Where(f => f.FileName != "jen-jedna.bnl" && !IsBusy(f.FileName)).OrderBy(_ => _random.Next()).Take(_random.Next(1, 4)).ToList();
            if (files.Count > 0) Order(() => _queue.EnqueueDelete(_shown!, files));
        }

        private void Record(string sticker)
        {
            if (IsBusy(sticker)) return;
            var local = Path.Combine(_dir, $"sound{_contents}.wav");
            File.WriteAllBytes(local, Data());
            var there = _content!.Sounds.FirstOrDefault(s => s.Path == sticker);
            Order(() => _queue.EnqueueSound(_shown!, new SoundFile(local, sticker) { IsOnlyCopy = true }, sticker, there is null ? null : new PenFileRef(sticker, sticker, there.Size)));
        }

        private void Restore()
        {
            var backups = _store.List().Where(b => !IsBusy(b.FileName)).ToList();
            if (backups.Count == 0) return;
            var backup = backups[_random.Next(backups.Count)];
            var there = _content!.Files.Where(f => f.Name == backup.FileName).Select(f => new PenFileRef(f.Name, f.Name, f.Size))
                .Concat(_content.Sounds.Where(s => s.Path == backup.FileName).Select(s => new PenFileRef(s.Path, s.Path, s.Size))).ToList();
            Order(() => _queue.EnqueueRestore(_shown!, backup, there));
        }

        private void Undo()
        {
            if (_undoable is not { } done || !_watcher.Current.Any(done.Pen.IsSameAs) || !done.Backups.All(b => _store.Contains(b.Id))) return;
            lock (_lock)
            {
                Say("undo of " + Name(done));
                Count("undo");
                TransferJob? undo = null;
                void OnChanged(object? sender, TransferJob job)
                {
                    if (job.State == TransferState.Queued && !_known.ContainsKey(job)) undo ??= job;
                }
                _queue.JobChanged += OnChanged;
                // The offer was there all the time, so the user knows what the transfer has made of the pen, and nothing else.
                if (_queue.EnqueueUndo(done)) Ordered(undo!, new(_penOf[done.Pen.Connection].Files));
                _queue.JobChanged -= OnChanged;
            }
            _undoable = null;
        }

        private void Order(Func<TransferJob?> order)
        {
            lock (_lock) // it may be over before the model knows what the user knew
                if (order() is { } job) Ordered(job, new(_shownFiles));
        }

        private void Ordered(TransferJob job, Dictionary<string, string> known)
        {
            _known[job] = known;
            Say($"ordered {Name(job)} on {_penOf[job.Pen.Connection].Name}{job.Pen.Connection}");
        }

        private void RecordWithThePen(Pen pen, string sticker)
        {
            lock (_lock)
            {
                File.WriteAllBytes(Path.Combine(pen.Home, sticker), Data());
                pen.Files = Snapshot(pen);
                Say($"the child has recorded {sticker}:{pen.Files[sticker][..4]} on {pen.Name}");
                _missing.Remove((pen, sticker)); // nobody would look for the old one
            }
        }

        private void Dismiss()
        {
            Say("dismiss");
            lock (_lock)
                foreach (var job in _failed.All.Where(j => j.HasLostOld))
                    foreach (var lost in job.AllLost) _missing.Remove((_penOf[job.Pen.Connection], lost.FileName));
            _failed.GiveUp(_failed.All.ToList());
        }

        private async Task RetryAsync()
        {
            Count("try again");
            var waiting = _failed.All.ToList();
            Say($"try again: {string.Join(", ", waiting.Select(Name))}");
            _downloader.IsOffline = false;
            var shown = waiting[^1];
            void OnChanged(object? sender, TransferJob job)
            {
                if (job.State != TransferState.Queued || _known.ContainsKey(job)) return;
                // Which one it is instead of: they are ordered one after another, but the same thing may have failed on both pens.
                var now = _penOf[job.Pen.Connection];
                var from = waiting.Where(w => w.IsSameAs(job) && w.Sound?.LocalPath == job.Sound?.LocalPath).OrderByDescending(w => _penOf[w.Pen.Connection] == now).ThenBy(w => w.Number).First();
                waiting.Remove(from);
                if (_penOf[from.Pen.Connection] is var its && its != now) Problem($"{Name(from)} of {its.Name} was tried again on {now.Name}");
                var known = new Dictionary<string, string>(_known[from]);
                // The user has just read that this file is another one, so now they know about the one that was found there.
                if (from == shown && _found.TryGetValue(from, out var found)) known[((FileChangedException)from.Exception!).FileName] = found;
                Ordered(job, known);
            }
            _queue.JobChanged += OnChanged;
            try
            {
                await _failed.RetryAsync(async (job, pen) =>
                {
                    Count("question");
                    await Task.Yield();
                    Say($"   is {_penOf[pen.Connection].Name}{pen.Connection} the {_penOf[job.Pen.Connection].Name}{job.Pen.Connection}?");
                    if (_random.Next(2) == 0) await ExchangeAsync();
                    // The user looks at the pen that is now in the place the question names.
                    var isRight = _watcher.Current.FirstOrDefault(p => p.Root == pen.Root) is { } there && _penOf[there.Connection] == _penOf[job.Pen.Connection];
                    Say(isRight ? "   yes" : "   no");
                    return isRight;
                });
            }
            finally
            {
                _queue.JobChanged -= OnChanged;
            }
        }

        /// <summary>The question has told the user that it is the wrong pen, or the cable is loose.</summary>
        private async Task ExchangeAsync()
        {
            Count("exchange during a question");
            foreach (var pen in _pens.Where(p => p.Mount is not null && _random.Next(3) > 0).ToList())
            {
                Say($"   {pen.Name} unplugged");
                Unplug(pen);
            }
            await _watcher.CheckNowAsync();
            foreach (var pen in _pens.Where(p => p.Mount is null).OrderBy(_ => _random.Next()).ToList())
                if (_random.Next(3) > 0) await PlugInAsync(pen);
            await RefreshAsync();
        }

        private async Task LeaveAsync()
        {
            Say("leaves");
            Count("leaves");
            await RefreshAsync();
            HashSet<(Pen, string)> known;
            lock (_lock) known = _missing.Keys.ToHashSet();
            var leaving = _leaving.LeaveAsync();
            for (var i = 0; !leaving.IsCompleted; i++)
            {
                if (_overlay.Dialog is { } question) question.ConfirmCommand.Execute(null);
                if (i < 5 && _random.Next(6) == 0 && _pens.FirstOrDefault(p => p.Mount is not null) is { } pen)
                {
                    Say($"   {pen.Name} unplugged");
                    Unplug(pen);
                    await _watcher.CheckNowAsync();
                }
                await Task.Delay(2);
            }
            _hasLeft = await leaving;
            Say($"   -> {(_hasLeft ? "closed" : "stays")}");
            if (!_hasLeft) return;
            lock (_lock)
                foreach (var (pen, name) in _missing.Keys.Except(known)) Problem($"closed, and nobody has said that {name} is missing on {pen.Name}");
        }

        private async Task PlugInAsync(Pen pen)
        {
            var mount = _mounts.Where(m => _pens.All(p => p.Mount != m)).OrderBy(_ => _random.Next()).First();
            // Nobody changes them quicker than the app looks, a transfer without its pen ends and the window learns about it.
            await _watcher.CheckNowAsync();
            for (var i = 0; i < 2000 && _queue.Pending.Any(j => !_watcher.Current.Any(j.Pen.IsSameAs)); i++) await Task.Delay(1);
            await RefreshAsync();
            lock (_lock)
            {
                File.Delete(mount);
                Directory.Move(pen.Home, mount);
                pen.Mount = mount;
                lock (_drives.Roots) _drives.Roots.Add(mount);
            }
            // Unplugged again already? There is just one other possibility.
            void OnChanged(object? sender, IReadOnlyList<PenDrive> pens)
            {
                foreach (var p in pens) _penOf.TryAdd(p.Connection, p.Root == mount ? pen : _pens.First(x => x != pen));
            }
            _watcher.PensChanged += OnChanged;
            await _watcher.CheckNowAsync();
            _watcher.PensChanged -= OnChanged;
            lock (_lock)
                if (pen.Mount is not null && _watcher.Current.FirstOrDefault(p => p.Root == mount) is { } its)
                {
                    _memory.TryAdd(its.Connection, (BooksOf(pen), []));
                    _isAmbiguous |= _memory.Keys.Any(c => _penOf[c] != pen && IsLike(c, pen));
                }
            Say($"{pen.Name} connected, now there are {string.Join(" ", _watcher.Current.Select(p => $"{_penOf[p.Connection].Name}{p.Connection}"))}");
        }

        /// <summary>What the window does when something has changed.</summary>
        private async Task RefreshAsync()
        {
            var pens = _watcher.Current;
            var shown = pens.FirstOrDefault(p => p.IsSameAs(_shown)) ?? pens.FirstOrDefault();
            if (pens.Count == 2 && _random.Next(3) == 0) shown = pens[_random.Next(2)];
            var reads = shown?.Connection != _shown?.Connection;
            if (reads) (_shown, _content) = (shown, null);
            var connections = pens.Sum(p => p.Connection * 1000);
            if (connections != _shownConnections)
            {
                _shownConnections = connections;
                _failed.PensChanged();
                await Task.Delay(5);
            }
            foreach (var done in _queue.TakeEnded())
            {
                // It is among them a moment before the queue tells everybody.
                while (done.HasStarted && !_checked.ContainsKey(done)) await Task.Delay(1);
                _finishing = done;
                if ((done.HasStarted || done.State != TransferState.Canceled || done.Sound is not null || done.HasLostOld) && !_failed.Finished(done))
                    _undoable = done.CanUndo ? done : null;
                _finishing = null;
                reads |= done.HasChangedPen && done.Pen.IsSameAs(_shown);
            }
            if (reads || _random.Next(8) == 0) await ReadAsync();
            if (_random.Next(2) == 0) await Task.Delay(_random.Next(4));
        }

        private async Task ReadAsync()
        {
            if (_shown is not { } pen) return;
            try
            {
                lock (_lock) (_content, _shownFiles) = (PenContentReader.Read(pen), Snapshot(_penOf[pen.Connection]));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return;
            }
            _queue.Pens.Remember(pen, _content);
            await _failed.LookForLostAsync(pen, _content);
        }

        /// <summary>Everything is done and shown. Does the window tell the truth?</summary>
        private async Task RestAsync()
        {
            for (var i = 0; _queue.Pending.Count > 0; i++)
            {
                if (i > 5000) throw new RoundException("it has never ended");
                await Task.Delay(2);
            }
            await _watcher.CheckNowAsync();
            await RefreshAsync();
            await ReadAsync();
            lock (_lock)
            {
                foreach (var ((pen, name), sha) in _missing)
                    if (!_failed.All.Any(j => j.HasLostOld && _penOf[j.Pen.Connection] == pen && j.AllLost.Any(b => b.FileName == name)))
                        Problem($"nobody says that {name}:{sha[..4]} is missing on {pen.Name}");
                if (_shown is null || _content is null || _isBare) return; // the message stays when nobody knows whose pen it is
                var here = _penOf[_shown.Connection];
                foreach (var job in _failed.All.Where(j => j.HasLostOld && _penOf[j.Pen.Connection] == here && j.AllLost.All(b => here.Files.GetValueOrDefault(b.FileName) == b.Sha256)))
                    Problem($"{Name(job)} says that {string.Join(" ", job.AllLost.Select(b => b.FileName))} is missing on {here.Name}, and it is there");
            }
        }
    }
}

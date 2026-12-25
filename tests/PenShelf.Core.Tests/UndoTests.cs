using System.Security.Cryptography;
using PenShelf.Core.Backups;
using PenShelf.Core.Catalog;
using PenShelf.Core.Library;
using PenShelf.Core.Pen;
using PenShelf.Core.Transfers;

namespace PenShelf.Core.Tests;

/// <summary>
/// "Undo" and another attempt after a failure: each is one step, whatever happens in the middle of it, and neither touches a file
/// that the user does not know about.
/// </summary>
public sealed class UndoTests : IDisposable
{
    private const string Sticker = "Rec/Rec306.wav";
    private static readonly byte[] OldA = Data(1, 100_000), OldB = Data(2, 90_000), NewA = Data(3, 80_000), NewB = Data(4, 70_000);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "penshelf-undo-" + Guid.NewGuid().ToString("N"));
    private readonly BackupStore _store;
    private readonly PenDrive _drive;

    public UndoTests()
    {
        _store = new BackupStore(new AppPaths(Path.Combine(_dir, "app")), freeSpace: _ => long.MaxValue);
        _drive = new PenDrive(Path.Combine(_dir, "pen"), "ALBI", 1000, 1000) { Connection = 1 };
        Directory.CreateDirectory(OnPen("Rec"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static byte[] Data(int seed, int length)
    {
        var data = new byte[length];
        new Random(seed).NextBytes(data);
        return data;
    }

    private string OnPen(string name) => Path.Combine(_drive.Root, name);

    private void Put(string name, byte[] data) => File.WriteAllBytes(OnPen(name), data);

    /// <summary>What is on the pen, by the names of the data in this test; not what is unfinished.</summary>
    private string Content(params (string Name, byte[] Data)[] others)
    {
        (string Name, byte[] Data)[] known = [("oldA", OldA), ("oldB", OldB), ("newA", NewA), ("newB", NewB), .. others];
        return string.Join(" ", Directory.GetFiles(_drive.Root, "*", SearchOption.AllDirectories)
            .Where(f => !f.EndsWith(".part", StringComparison.Ordinal))
            .Select(f => (Name: Path.GetRelativePath(_drive.Root, f).Replace('\\', '/'), Data: File.ReadAllBytes(f)))
            .OrderBy(f => f.Name, StringComparer.Ordinal)
            .Select(f => $"{f.Name}={known.FirstOrDefault(k => k.Data.SequenceEqual(f.Data)).Name ?? "?"}"));
    }

    private sealed class Downloader(string dir, params (string Name, byte[] Data)[] files) : IBookDownloader
    {
        public async Task<string> GetAsync(BookFile file, IProgress<long>? progress, CancellationToken ct)
        {
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, Guid.NewGuid().ToString("N"));
            await File.WriteAllBytesAsync(path, files.Single(f => f.Name == file.FileName).Data, ct);
            return path;
        }
    }

    private TransferQueue Queue(IPenFileWriter? writer = null, params (string Name, byte[] Data)[] files)
    {
        var queue = new TransferQueue(new Downloader(Path.Combine(_dir, "downloads"), files), writer ?? new PenWriter(_ => 1L << 40), _store);
        queue.EndWithoutPen([_drive]);
        return queue;
    }

    private static Book BookOf(string title, params (string Name, byte[] Data)[] files) => new()
    {
        Id = title, Title = title, PageUrl = title,
        Files = files.Select(f => new BookFile { FileName = f.Name, Url = f.Name, Size = f.Data.Length, Sha256 = Convert.ToHexStringLower(SHA256.HashData(f.Data)) }).ToList(),
    };

    private static readonly Book Both = BookOf("Kniha", ("a.bnl", NewA), ("b.bnl", NewB));
    private static readonly (string, byte[])[] BothFiles = [("a.bnl", NewA), ("b.bnl", NewB)];

    private static async Task<TransferJob> EndAsync(TransferQueue queue, TransferJob? job)
    {
        for (var i = 0; i < 1000 && !(job!.IsFinished && queue.Pending.Count == 0); i++) await Task.Delay(10);
        Assert.True(job!.IsFinished);
        return job;
    }

    private static Task<TransferJob> UndoAsync(TransferQueue queue, TransferJob done)
    {
        TransferJob? undo = null;
        queue.JobChanged += (_, j) => undo ??= j;
        Assert.True(queue.EnqueueUndo(done));
        return EndAsync(queue, undo);
    }

    private async Task<TransferJob> UpdateAsync(TransferQueue queue)
    {
        Put("a.bnl", OldA);
        Put("b.bnl", OldB);
        var update = await EndAsync(queue, queue.Enqueue(Both, _drive, [new PenFileRef("a.bnl", "Kniha", OldA.Length), new PenFileRef("b.bnl", "Kniha", OldB.Length)]));
        Assert.Equal((TransferState.Done, "a.bnl=newA b.bnl=newB"), (update.State, Content()));
        return update;
    }

    // ---- one step ----

    /// <summary>The user cancels it, or closes the window, when the first of two files is back already.</summary>
    [Fact]
    public async Task AnUndoCanceledInTheMiddle_LeavesThePenAsItWas()
    {
        var cancels = false;
        TransferQueue queue = null!;
        queue = Queue(new FaultyWriter(new PenWriter(_ => 1L << 40), where =>
        {
            if (!cancels || where != "writing of b.bnl") return;
            Assert.Equal("a.bnl=oldA b.bnl=newB", Content());
            queue.CancelAll();
        }), BothFiles);
        await using var _q = queue;
        var update = await UpdateAsync(queue);
        cancels = true;

        var undo = await UndoAsync(queue, update);

        Assert.Equal((TransferState.Canceled, false), (undo.State, undo.HasLostOld));
        Assert.Equal("a.bnl=newA b.bnl=newB", Content());
    }

    [Fact]
    public async Task AnUndoWithoutRoom_LeavesThePenAsItWas()
    {
        var other = Data(5, 180_000);
        long Used() => Directory.GetFiles(_drive.Root).Sum(f => new FileInfo(f).Length);
        long? room = null;
        await using var queue = Queue(new PenWriter(_ => room is { } r ? r - Used() : 1L << 40), BothFiles);
        var update = await UpdateAsync(queue);
        Put("jina.bnl", other); // another book has taken the room meanwhile
        room = Used() + 20_000;
        var states = new List<TransferState>();
        queue.JobChanged += (_, j) => states.Add(j.State);

        var undo = await UndoAsync(queue, update);

        Assert.Equal((TransferError.NoSpaceOnPen, false), (undo.Error, undo.HasLostOld));
        Assert.Equal("a.bnl=newA b.bnl=newB jina.bnl=other", Content(("other", other)));
        Assert.DoesNotContain(TransferState.Copying, states); // it is clear before anything is touched
    }

    /// <summary>The cable comes loose between the two files, and the attempt after that is canceled.</summary>
    [Fact]
    public async Task AnUnfinishedUndo_SaysThatSomethingIsMissing_AndTheNextAttemptPutsItRight()
    {
        var (isUnplugged, cancels) = (false, false);
        TransferQueue queue = null!;
        var writer = new FaultyWriter(new PenWriter(_ => 1L << 40), where =>
        {
            if (where == "writing of b.bnl" && isUnplugged)
            {
                Directory.Move(_drive.Root, _drive.Root + "-away");
                throw new PenUnavailableException("unplugged");
            }
            if (where == "writing of b.bnl" && cancels) queue.CancelAll();
        });
        queue = Queue(writer, BothFiles);
        await using var _q = queue;
        var update = await UpdateAsync(queue);
        isUnplugged = true;
        var undo = await UndoAsync(queue, update);
        Assert.Equal((TransferError.PenGone, true), (undo.Error, undo.HasLostOld));
        Directory.Move(_drive.Root + "-away", _drive.Root);
        Assert.Equal("a.bnl=oldA b.bnl=newB", Content());

        (isUnplugged, cancels) = (false, true);
        var second = await EndAsync(queue, queue.EnqueueAgain(undo, _drive));
        Assert.Equal((TransferState.Canceled, false), (second.State, second.HasLostOld));
        Assert.Equal("a.bnl=newA b.bnl=newB", Content());

        cancels = false;
        Assert.Equal(TransferState.Done, (await EndAsync(queue, queue.EnqueueAgain(second, _drive))).State);
        Assert.Equal("a.bnl=oldA b.bnl=oldB", Content());
    }

    [Fact]
    public async Task ABookThatIsThereTwice_IsDeletedAndBroughtBackInOneStep()
    {
        await using var queue = Queue();
        Put("a.bnl", OldA);
        Put("b.bnl", OldA);
        Put("jina.bnl", OldB);
        IReadOnlyList<PenFileRef> files = [new PenFileRef("a.bnl", "Kniha", OldA.Length), new PenFileRef("b.bnl", "Kniha", OldA.Length)];

        var delete = await EndAsync(queue, queue.EnqueueDelete(_drive, files));

        Assert.Equal((TransferState.Done, "jina.bnl=oldB"), (delete.State, Content()));
        Assert.Equal(TransferState.Done, (await UndoAsync(queue, delete)).State);
        Assert.Equal("a.bnl=oldA b.bnl=oldA jina.bnl=oldB", Content());
    }

    /// <summary>The cable comes loose when the first file is gone. "Undo" after the second attempt has to bring back both.</summary>
    [Fact]
    public async Task ADeletionFinishedByTheSecondAttempt_CanBeUndoneAsAWhole()
    {
        var isUnplugged = true;
        await using var queue = Queue(new FaultyWriter(new PenWriter(_ => 1L << 40), where =>
        {
            if (where != "deleting of b.bnl" || !isUnplugged) return;
            isUnplugged = false;
            throw new PenUnavailableException("unplugged");
        }));
        Put("a.bnl", OldA);
        Put("b.bnl", OldB);
        var first = await EndAsync(queue, queue.EnqueueDelete(_drive, [new PenFileRef("a.bnl", "Kniha", OldA.Length), new PenFileRef("b.bnl", "Kniha", OldB.Length)]));
        Assert.Equal((TransferError.PenGone, "b.bnl=oldB"), (first.Error, Content()));

        var second = await EndAsync(queue, queue.EnqueueAgain(first, _drive));
        Assert.Equal((TransferState.Done, ""), (second.State, Content()));

        Assert.Equal(TransferState.Done, (await UndoAsync(queue, second)).State);
        Assert.Equal("a.bnl=oldA b.bnl=oldB", Content());
    }

    [Fact]
    public async Task DeletingABook_LeavesOutTheFileThatIsBeingDeletedAlready()
    {
        var goesOn = new ManualResetEventSlim();
        await using var queue = Queue(new FaultyWriter(new PenWriter(_ => 1L << 40), where =>
        {
            if (where == "deleting of a.bnl") goesOn.Wait();
        }));
        Put("a.bnl", OldA);
        Put("b.bnl", OldB);
        var (a, b) = (new PenFileRef("a.bnl", "Kniha", OldA.Length), new PenFileRef("b.bnl", "Kniha", OldB.Length));
        var first = queue.EnqueueDelete(_drive, a, OldA.Length);

        var second = queue.EnqueueDelete(_drive, [a, b]);

        Assert.Equal([b], second!.Targets);
        Assert.Null(queue.EnqueueDelete(_drive, [a, b]));
        goesOn.Set();
        await EndAsync(queue, second);
        Assert.Equal((TransferState.Done, TransferState.Done, ""), (first!.State, second.State, Content()));
    }

    // ---- only what the user knows about ----

    /// <summary>"Undo" of a replaced recording fails because of the cable, and the child records something else on the sticker.</summary>
    [Fact]
    public async Task AnUndoTriedAgain_DoesNotReplaceARecordingMadeMeanwhile()
    {
        var child = Data(6, 40_000);
        await using var queue = Queue();
        Put(Sticker, OldA);
        var local = Path.Combine(_dir, "sound.wav");
        File.WriteAllBytes(local, NewA);
        var sound = await EndAsync(queue, queue.EnqueueSound(_drive, new SoundFile(local, Sticker), "REC306 · Děda", new PenFileRef(Sticker, "REC306 · Babička", OldA.Length)));
        Assert.True(sound.CanUndo);
        File.Delete(local); // nobody needs it any more
        queue.EndWithoutPen([]);
        var undo = await UndoAsync(queue, sound);
        Assert.Equal(TransferError.PenGone, undo.Error);

        Put(Sticker, child);
        queue.EndWithoutPen([_drive]);
        var again = await EndAsync(queue, queue.EnqueueAgain(undo, _drive));
        Assert.Equal((TransferError.FileChanged, Sticker + "=child"), (again.Error, Content(("child", child))));

        // Now the user has read that.
        Assert.Equal(TransferState.Done, (await EndAsync(queue, queue.EnqueueAgain(again, _drive, takesChanged: true))).State);
        Assert.Equal(Sticker + "=oldA", Content());
        Assert.Contains(_store.List(), b => b.Size == child.Length);
    }

    /// <summary>The user agreed to delete the file that was there then. The cable came loose, and now there is yet another one.</summary>
    [Fact]
    public async Task AgreeingToOneChangedFile_IsNotAgreeingToTheNextOne()
    {
        await using var queue = Queue();
        Put(Sticker, OldA);
        var first = await EndAsync(queue, queue.EnqueueDelete(_drive, new PenFileRef(Sticker, "REC306", 20_000), 20_000));
        Assert.Equal(TransferError.FileChanged, first.Error);
        queue.EndWithoutPen([]);
        var second = queue.EnqueueAgain(first, _drive, takesChanged: true)!;
        Assert.Equal(TransferError.PenGone, second.Error);

        Put(Sticker, OldB);
        queue.EndWithoutPen([_drive]);
        var third = await EndAsync(queue, queue.EnqueueAgain(second, _drive));
        Assert.Equal((TransferError.FileChanged, Sticker + "=oldB"), (third.Error, Content()));
    }

    /// <summary>Two files have changed, and the user has read only about the first one.</summary>
    [Fact]
    public async Task AgreeingToOneChangedFile_IsNotAgreeingToTheOther()
    {
        await using var queue = Queue();
        Put("a.bnl", OldA);
        Put("b.bnl", OldB);
        var first = await EndAsync(queue, queue.EnqueueDelete(_drive, [new PenFileRef("a.bnl", "Kniha", 1), new PenFileRef("b.bnl", "Kniha", 1)]));

        var second = await EndAsync(queue, queue.EnqueueAgain(first, _drive, takesChanged: true));

        Assert.Equal(("a.bnl", "b.bnl"), (((FileChangedException)first.Exception!).FileName, ((FileChangedException)second.Exception!).FileName));
        Assert.Equal("a.bnl=oldA b.bnl=oldB", Content());
        Assert.Equal(TransferState.Done, (await EndAsync(queue, queue.EnqueueAgain(second, _drive, takesChanged: true))).State);
    }

    /// <summary>The cable comes loose between the deletions of two old files, and the pen of the other child is there at once.</summary>
    [Fact]
    public async Task NothingIsDeletedFromAnotherPen_ThatHasJustTakenThePlace()
    {
        TransferQueue queue = null!;
        var writer = new FaultyWriter(new PenWriter(_ => 1L << 40), where =>
        {
            if (where != "the end of deleting of old1.bnl" || Directory.Exists(_drive.Root + "-away")) return;
            Directory.Move(_drive.Root, _drive.Root + "-away");
            Directory.CreateDirectory(_drive.Root);
            Put("old2.bnl", OldB);
            queue.EndWithoutPen([_drive with { Connection = 2 }]);
        });
        queue = Queue(writer, ("a.bnl", NewA));
        await using var _q = queue;
        Put("old1.bnl", OldA);
        Put("old2.bnl", OldB);

        var job = await EndAsync(queue, queue.Enqueue(BookOf("Kniha", ("a.bnl", NewA)), _drive,
            [new PenFileRef("old1.bnl", "Kniha", OldA.Length), new PenFileRef("old2.bnl", "Kniha", OldB.Length)]));

        Assert.Equal((TransferError.PenGone, true), (job.Error, job.HasLostOld));
        Assert.Equal("old2.bnl=oldB", Content());
    }

    // ---- what an earlier attempt has written ----

    /// <summary>One file of the new version was on the pen before the update, so it must stay there.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFileThatWasThereBeforeTheUpdate_IsNotTakenAwayByTheSecondAttempt(bool isCanceled)
    {
        var attempt = 1;
        TransferQueue queue = null!;
        var writer = new FaultyWriter(new PenWriter(_ => 1L << 40), where =>
        {
            if (attempt == 1 && where == "naming of b.bnl")
            {
                Directory.Move(_drive.Root, _drive.Root + "-away");
                throw new PenUnavailableException("unplugged");
            }
            if (attempt == 2 && isCanceled && where == "writing of b.bnl") queue.CancelAll();
        });
        queue = Queue(writer, BothFiles);
        await using var _q = queue;
        Put("jina.bnl", OldA);
        Put("a.bnl", NewA);
        var first = await EndAsync(queue, queue.Enqueue(Both, _drive, [new PenFileRef("jina.bnl", "Kniha", OldA.Length)]));
        Assert.True(first.HasLostOld);
        Directory.Move(_drive.Root + "-away", _drive.Root);
        attempt = 2;

        var second = await EndAsync(queue, queue.EnqueueAgain(first, _drive));

        Assert.Equal(isCanceled ? TransferState.Canceled : TransferState.Done, second.State);
        if (!isCanceled) await UndoAsync(queue, second);
        Assert.Equal("a.bnl=newA jina.bnl=oldA", Content());
    }

    /// <param name="isFromCard">The user first ordered the book once more from its card, and that failed even before it got to the pen.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HalfOfANewBook_DoesNotStay_WhenTheNextAttemptIsCanceled(bool isFromCard)
    {
        var attempt = 1;
        TransferQueue queue = null!;
        var writer = new FaultyWriter(new PenWriter(_ => 1L << 40), where =>
        {
            if (where != "writing of b.bnl") return;
            if (attempt == 2) queue.CancelAll();
            else
            {
                Directory.Move(_drive.Root, _drive.Root + "-away");
                throw new PenUnavailableException("unplugged");
            }
        });
        queue = Queue(writer, BothFiles);
        await using var _q = queue;
        var first = await EndAsync(queue, queue.Enqueue(Both, _drive));
        Directory.Move(_drive.Root + "-away", _drive.Root);
        Assert.Equal((TransferError.PenGone, "a.bnl=newA"), (first.Error, Content()));
        attempt = 2;
        if (isFromCard)
        {
            queue.EndWithoutPen([]);
            var another = queue.Enqueue(Both, _drive)!;
            another.TakeOver(first);
            first = another;
            queue.EndWithoutPen([_drive]);
        }

        var second = await EndAsync(queue, queue.EnqueueAgain(first, _drive));

        Assert.Equal((TransferState.Canceled, ""), (second.State, Content()));
    }

    /// <summary>The first file is there from the last attempt. Before the next one somebody replaces it with a file of their own.</summary>
    [Fact]
    public async Task AFileThatSomebodyHasPutThereMeanwhile_StaysThere()
    {
        var isUnplugged = true;
        await using var queue = Queue(new FaultyWriter(new PenWriter(_ => 1L << 40), where =>
        {
            if (where != "writing of b.bnl" || !isUnplugged) return;
            Directory.Move(_drive.Root, _drive.Root + "-away");
            throw new PenUnavailableException("unplugged");
        }), BothFiles);
        var first = await EndAsync(queue, queue.Enqueue(Both, _drive));
        Directory.Move(_drive.Root + "-away", _drive.Root);
        isUnplugged = false;
        Put("a.bnl", OldA);

        var second = await EndAsync(queue, queue.EnqueueAgain(first, _drive));

        Assert.Equal((TransferError.NameConflict, "a.bnl=oldA"), (second.Error, Content()));
    }

    /// <summary>The old version is missing, and the attempt that goes on with it was ordered from the card of the book.</summary>
    [Fact]
    public async Task AJobThatGoesOnWithSomethingMissing_IsBetweenVersions()
    {
        await using var queue = Queue(new FaultyWriter(new PenWriter(_ => 1L << 40), where =>
        {
            if (where != "naming of a.bnl") return;
            Directory.Move(_drive.Root, _drive.Root + "-away");
            throw new PenUnavailableException("unplugged");
        }), ("a.bnl", NewA));
        var pending = new List<bool>();
        Put("a.bnl", OldA);
        var book = BookOf("Kniha", ("a.bnl", NewA));
        var first = await EndAsync(queue, queue.Enqueue(book, _drive, [new PenFileRef("a.bnl", "Kniha", OldA.Length)]));
        Directory.Move(_drive.Root + "-away", _drive.Root);
        var plain = await EndAsync(queue, queue.EnqueueDelete(_drive, new PenFileRef("neni.bnl", "Jiná", 1), 1));
        Assert.Equal((false, false), (first.IsBetweenVersions, plain.IsBetweenVersions)); // over

        queue.JobChanged += (_, j) => pending.Add(j.IsBetweenVersions);
        await EndAsync(queue, queue.EnqueueAgain(first, _drive));
        Assert.True(pending[0]);
    }
}

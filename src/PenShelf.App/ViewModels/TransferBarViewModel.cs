using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PenShelf.App.Localization;
using PenShelf.Core;
using PenShelf.Core.Backups;
using PenShelf.Core.Pen;
using PenShelf.Core.Transfers;

namespace PenShelf.App.ViewModels;

/// <summary>What the card or the row of a book says about its transfer.</summary>
public sealed record TransferProgress(TransferJob Job, double Percent, string Text);

/// <summary>
/// The transfers: progress of the running one and the queue length (TransferCard in the sidebar), the result of the
/// last one and what failed (TransferBar over the page).
/// </summary>
public sealed partial class TransferBarViewModel : ObservableObject
{
    private static readonly TimeSpan SuccessMessageTime = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan UndoMessageTime = TimeSpan.FromSeconds(10);
    /// <summary>Before the next result comes, so that a second click does not hit a button of it.</summary>
    private static readonly TimeSpan BetweenMessages = TimeSpan.FromSeconds(1);

    private readonly TransferQueue _queue;
    private readonly FailedJobs _failed;
    private readonly OverlayHost _overlay;
    private readonly BackupStore _backups;
    private readonly DispatcherTimer _hideTimer;
    private int _refreshScheduled;
    private TransferJob? _active;
    /// <summary>The finished job <see cref="Message"/> describes.</summary>
    private TransferJob? _messageJob;
    /// <summary>One that finished while the user was about to press a button of the result on screen, or just after that.</summary>
    private TransferJob? _nextResult;
    /// <summary>A result has just gone away; the next one waits for a moment, see <see cref="BetweenMessages"/>.</summary>
    private bool _isPause;
    private bool _isRetrying;
    private IReadOnlyList<PenDrive> _pens = [];

    // Speed sample of the running phase.
    private (TransferJob? Job, TransferState State, long Bytes, DateTime At) _sample;
    private string _speed = "";

    public TransferBarViewModel(TransferQueue queue, FailedJobs failed, OverlayHost overlay, BackupStore backups)
    {
        _backups = backups;
        backups.Changed += (_, _) => Dispatcher.UIThread.Post(CheckUndo);
        _failed = failed;
        failed.Changed += ShowFailure;
        _overlay = overlay;
        _queue = queue;
        _hideTimer = new DispatcherTimer { Interval = SuccessMessageTime };
        _hideTimer.Tick += (_, _) => HideMessage();
        _queue.JobChanged += (_, job) =>
        {
            // A waiting one the user has just canceled leaves the list right under the mouse.
            if (job.IsFinished && Dispatcher.UIThread.CheckAccess()) Refresh();
            else ScheduleRefresh();
        };
        _queue.AheadChanged += (_, _) => ScheduleRefresh();
    }

    /// <summary>Progress arrives every few KB; coalesces it into one UI refresh at a time.</summary>
    private void ScheduleRefresh()
    {
        if (Interlocked.Exchange(ref _refreshScheduled, 1) == 0)
            Dispatcher.UIThread.Post(Refresh, DispatcherPriority.Background);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActive))]
    [NotifyCanExecuteChangedFor(nameof(CancelCurrentCommand))]
    public partial string? ActiveTitle { get; private set; }

    [ObservableProperty] public partial string PhaseText { get; private set; } = "";
    [ObservableProperty] public partial double Percent { get; private set; }
    [ObservableProperty] public partial bool IsIndeterminate { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasQueue), nameof(HasLongQueue))]
    [NotifyCanExecuteChangedFor(nameof(CancelAllCommand))]
    public partial int QueuedCount { get; private set; }

    /// <summary>Result of the last transfer; goes away by itself.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage), nameof(HasAny))]
    public partial string? Message { get; private set; }

    /// <summary>What failed; stays, also when other transfers end well, until the user does something about it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFailure), nameof(HasAny))]
    [NotifyCanExecuteChangedFor(nameof(RetryCommand))]
    public partial string? Failure { get; private set; }

    /// <summary>The finished delete or update the "Undo" button reverts; null when there is nothing to undo.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanUndo))]
    [NotifyCanExecuteChangedFor(nameof(UndoCommand))]
    public partial TransferJob? UndoJob { get; private set; }

    public bool CanUndo => UndoJob is not null;

    /// <summary>The user is about to press a button of the result; it must not disappear in that moment.</summary>
    public bool IsResultInUse { get; set; }

    /// <summary>An open panel needs the whole of a small window. The result waits, and then it gets its full time.</summary>
    public bool IsOutOfSight
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            if (value || !HasMessage) return;
            _hideTimer.Stop();
            _hideTimer.Start();
        }
    }

    /// <summary>The time of the result is up; one in use gets another round. Then comes the next one, if there is any.</summary>
    public void HideMessage()
    {
        if ((IsResultInUse || IsOutOfSight) && HasMessage) return;
        DismissMessage();
        _hideTimer.Stop();
        _isPause = false;
        if (_nextResult is { } next) Show(next);
    }

    /// <summary>The connected pens have changed. What was done on one that is gone cannot be undone.</summary>
    public void ShowPens(IReadOnlyList<PenDrive> pens)
    {
        _pens = pens;
        CheckUndo();
        _failed.PensChanged(); // the message may say that the pen has to be connected
    }

    /// <summary>Some backups were deleted. Without them there is nothing to go back to.</summary>
    public void CheckUndo()
    {
        if (UndoJob is { } job && !IsUndoable(job)) UndoJob = null;
    }

    private bool IsUndoable(TransferJob job) =>
        job.CanUndo && _pens.Any(job.Pen.IsSameAs) && job.Backups.All(b => _backups.Contains(b.Id));

    /// <summary>
    /// The transfers that are doing something, for the cards and the rows of the books: the running one, and the next
    /// book when it is being downloaded or is here already.
    /// </summary>
    public event Action<IReadOnlyList<TransferProgress>>? ProgressChanged;

    public bool HasActive => ActiveTitle is not null;
    public bool HasQueue => QueuedCount > 0;

    /// <summary>More than one waits, so the stack has two cards behind the front one.</summary>
    public bool HasLongQueue => QueuedCount > 1;

    /// <summary>The waiting transfers in their order.</summary>
    public ObservableCollection<QueuedTransferViewModel> Queue { get; } = [];

    /// <summary>The stack is spread out into a list of the waiting transfers.</summary>
    [ObservableProperty] public partial bool IsQueueOpen { get; set; }

    private void UpdateQueue(IReadOnlyList<TransferJob> waiting)
    {
        for (var i = Queue.Count - 1; i >= 0; i--)
            if (!waiting.Contains(Queue[i].Job)) Queue.RemoveAt(i);
        // New ones come at the end, and the order never changes.
        foreach (var job in waiting.Skip(Queue.Count)) Queue.Add(new QueuedTransferViewModel(job));
        QueuedCount = Queue.Count;
        if (Queue.Count == 0) IsQueueOpen = false;
    }
    public bool HasMessage => Message is not null;
    public bool HasFailure => Failure is not null;
    public bool HasAny => HasMessage || HasFailure;
    public string QueueText => Loc.Format("TransferQueuedMore", QueuedCount);

    [RelayCommand(CanExecute = nameof(HasActive))]
    private void CancelCurrent() => _active?.Cancel();

    [RelayCommand(CanExecute = nameof(HasQueue))]
    private void CancelAll() => _queue.CancelAll();

    [RelayCommand]
    private void DismissMessage()
    {
        Message = null;
        _messageJob = null;
        UndoJob = null;
        _isPause = true;
        _hideTimer.Interval = BetweenMessages;
        _hideTimer.Start();
    }

    /// <summary>Orders everything that failed once more.</summary>
    [RelayCommand(CanExecute = nameof(HasFailure), AllowConcurrentExecutions = true)]
    private async Task RetryAsync()
    {
        if (_isRetrying) return; // the button does not turn gray for that moment, it would lose the focus
        _isRetrying = true;
        try
        {
            await _failed.RetryAsync((job, pen) => _overlay.ConfirmAsync(Loc.Get("OtherPenTitle"),
                Loc.Format("OtherPenText", job.Title, pen.DisplayName), Loc.Get("OtherPenConfirm")));
        }
        finally
        {
            _isRetrying = false;
        }
        ShowFailure();
    }

    /// <summary>Asks when a recording would be thrown away: it exists nowhere else.</summary>
    [RelayCommand]
    private async Task DismissFailureAsync()
    {
        if (_isRetrying) return; // they are just being ordered again, so there is nothing to throw away
        var jobs = _failed.All.ToList();
        var recordings = jobs.Count(j => j.Sound is { IsOnlyCopy: true });
        if (recordings > 0 && !await _overlay.ConfirmAsync(
                recordings == 1 ? Loc.Get("RecordingLeaveTitle") : Loc.Format("RecordingsLeaveTitle", recordings),
                Loc.Get(recordings == 1 ? "RecordingLeaveText" : "RecordingsLeaveText"), Loc.Get("RecordingLeaveConfirm"), destructive: true))
            return;
        _failed.GiveUp(jobs); // not what has failed meanwhile
        ShowFailure();
    }

    private void ShowFailure()
    {
        if (_failed.All is not [.., var last])
        {
            Failure = null;
            return;
        }
        var text = ResultText(last, _failed.WaitsForPen(last) ? Loc.Get("ErrorPenAway") : null);
        if (_failed.All.Count > 1) text = Loc.Format("TransferFailedMore", text, _failed.All.Count);
        var missing = _failed.All.Where(j => j.HasLostOld).ToList();
        // Not necessarily what the text is about.
        var names = missing.SelectMany(j => j.AllLost).Select(b => b.Title).Distinct();
        if (missing.Count > 0)
            text = $"{text.TrimEnd('.')}. {(missing.All(j => j == last) ? Loc.Get("TransferOldInBackups") : Loc.Format("TransferMissing", string.Join(", ", names)))}";
        if (_failed.All.Any(j => j.Sound is { IsOnlyCopy: true })) text = $"{text.TrimEnd('.')}. {Loc.Get("TransferSoundKept")}";
        Failure = text;
    }

    /// <summary>Rebuilds the progress and result texts after a language change; timers and Undo stay as they are.</summary>
    public void RefreshTexts()
    {
        foreach (var item in Queue) item.RefreshTexts();
        if (_messageJob is { } job && Message is not null) Message = ResultText(job);
        ShowFailure();
        Refresh();
    }

    /// <summary>Reverts the deletion or the update, see <see cref="TransferQueue.EnqueueUndo"/>.</summary>
    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo()
    {
        if (UndoJob is { } job && _queue.EnqueueUndo(job)) DismissMessage();
    }

    private void Refresh()
    {
        Interlocked.Exchange(ref _refreshScheduled, 0);

        foreach (var done in _queue.TakeEnded())
        {
            // One that was canceled before its turn is gone from its card and from the list, which says enough. A sound
            // could still be wanted, and what an earlier attempt has lost is still missing.
            if (done.HasStarted || done.State != TransferState.Canceled || done.Sound is not null || done.HasLostOld) ShowResult(done);
        }

        var pending = _queue.Pending;
        _active = pending.FirstOrDefault(j => j.IsRunning);
        UpdateQueue(pending.Where(j => j.State == TransferState.Queued).ToList());
        OnPropertyChanged(nameof(QueueText));

        var progress = new List<TransferProgress>();
        foreach (var item in Queue)
        {
            item.Note = item.Job.IsAhead ? AheadText(item.Job) : null;
            if (item.Note is { } note) progress.Add(new TransferProgress(item.Job, PercentOf(item.Job), note));
        }

        if (_active is not { } job)
        {
            // Between two transfers the card stays: the next one starts in a moment.
            if (!HasQueue) ActiveTitle = null;
            ProgressChanged?.Invoke(progress);
            return;
        }

        ActiveTitle = job.Title;
        var percent = PercentOf(job);
        UpdateSpeed(job);
        IsIndeterminate = job.State is TransferState.Verifying or TransferState.Deleting;
        Percent = percent;
        var (phase, withSpeed) = job.State switch
        {
            _ when job.Kind == TransferKind.Name => (Loc.Get("SoundNaming"), false),
            TransferState.Downloading => (Loc.Format("TransferDownloading", (int)percent), true),
            TransferState.Copying when job.Kind == TransferKind.Restore =>
                (Loc.Format("TransferRestoring", (int)percent), true),
            TransferState.Copying => (Loc.Format("TransferCopying", (int)percent), true),
            TransferState.Verifying => (Loc.Get("TransferVerifying"), false),
            TransferState.BackingUp => (Loc.Format("TransferBackingUp", (int)percent), true),
            TransferState.PuttingBack => (Loc.Format("TransferPuttingBack", (int)percent), true),
            TransferState.Deleting => (Loc.Get("TransferDeleting"), false),
            _ => (Loc.Get("CardFinishing"), false),
        };
        PhaseText = char.ToUpper(phase[0], Loc.Culture) + phase[1..] + (withSpeed ? _speed : "");
        progress.Insert(0, new TransferProgress(job, percent, ShortPhase(job, (int)percent)));
        ProgressChanged?.Invoke(progress);
    }

    private static double PercentOf(TransferJob job) =>
        job.TotalBytes > 0 ? Math.Min(100, 100.0 * job.PhaseBytes / job.TotalBytes) : 0;

    /// <summary>The next book does not have to wait for the pen to be downloaded.</summary>
    private static string AheadText(TransferJob job) => job.PhaseBytes < job.TotalBytes
        ? Loc.Format("CardDownloading", (int)PercentOf(job)) : Loc.Get("CardDownloaded");

    /// <summary>The phase in one or two words, for the narrow card of a book.</summary>
    private static string ShortPhase(TransferJob job, int percent) => job.State switch
    {
        _ when job.Kind == TransferKind.Name => Loc.Get("SoundNaming"),
        TransferState.Downloading => Loc.Format("CardDownloading", percent),
        TransferState.Copying => Loc.Format("CardCopying", percent),
        TransferState.BackingUp => Loc.Format("CardBackingUp", percent),
        TransferState.PuttingBack => Loc.Format("CardPuttingBack", percent),
        _ => Loc.Get("CardFinishing"),
    };

    private void UpdateSpeed(TransferJob job)
    {
        var now = DateTime.UtcNow;
        if (_sample.Job != job || _sample.State != job.State)
        {
            _sample = (job, job.State, job.PhaseBytes, now);
            _speed = "";
            return;
        }
        var seconds = (now - _sample.At).TotalSeconds;
        if (seconds < 1) return;
        var bytesPerSecond = (long)((job.PhaseBytes - _sample.Bytes) / seconds);
        _speed = $" · {SizeFormat.Rounded(Math.Max(0, bytesPerSecond), Loc.Culture)}/s";
        _sample = (job, job.State, job.PhaseBytes, now);
    }

    private void ShowResult(TransferJob job)
    {
        var failed = _failed.Finished(job);
        ShowFailure();
        if (failed) return;
        // "Undo" must not begin to mean something else under the finger, nor appear there.
        if (_isPause || IsResultInUse && HasMessage) _nextResult = job;
        else Show(job);
    }

    private void Show(TransferJob job)
    {
        _nextResult = null;
        _messageJob = job;
        Message = ResultText(job);
        UndoJob = IsUndoable(job) ? job : null;
        _hideTimer.Stop();
        _hideTimer.Interval = CanUndo ? UndoMessageTime : SuccessMessageTime;
        _hideTimer.Start();
    }

    /// <param name="problem">Why it cannot be tried again now, instead of why it failed.</param>
    private static string ResultText(TransferJob job, string? problem = null)
    {
        var title = job.Title;
        return (job.State, job.Kind) switch
        {
            (TransferState.Done, _) when job.AlreadyPresent => Loc.Format("TransferAlreadyPresent", title),
            (TransferState.Done, TransferKind.Delete) => Loc.Format("TransferDeleted", title),
            (TransferState.Done, TransferKind.Restore) => Loc.Format("TransferRestored", title),
            (TransferState.Done, TransferKind.Name) => Loc.Format("SoundNamed", title),
            (TransferState.Done, TransferKind.Sound) => Loc.Format("TransferDone", title),
            (TransferState.Done, _) when job.Backups.Count > 0 => Loc.Format("TransferUpdated", title),
            (TransferState.Done, _) => Loc.Format("TransferDone", title),
            (TransferState.Canceled, _) when problem is null => Loc.Format("TransferCanceled", title),
            (_, TransferKind.Name) => Loc.Format("SoundNamingFailed", title, problem ?? ErrorText(job)),
            (_, TransferKind.Delete) => Loc.Format("TransferDeleteFailed", title, problem ?? ErrorText(job)),
            (_, TransferKind.Restore) => Loc.Format("TransferRestoreFailed", title, problem ?? ErrorText(job)),
            _ => Loc.Format("TransferFailed", title, problem ?? ErrorText(job)),
        };
    }

    private static string ErrorText(TransferJob job)
    {
        var culture = Loc.Culture;
        return job.Error switch
        {
            TransferError.NoSpaceOnPen when job.Exception is InsufficientSpaceException s =>
                Loc.Format("ErrorNoSpace", SizeFormat.Auto(s.Required, culture), SizeFormat.Auto(s.Available, culture)),
            TransferError.NoSpaceLocal => Loc.Get("ErrorLocalSpace"),
            TransferError.NameConflict when job.Exception is NameConflictException n => Loc.Format("ErrorNameConflict", n.FileName),
            TransferError.FileChanged when job.Exception is FileChangedException c => Loc.Format("ErrorFileChanged", c.FileName),
            TransferError.Checksum => Loc.Get("ErrorChecksum"),
            TransferError.PenWrite => Loc.Get("ErrorPenWrite"),
            TransferError.BackupDamaged => Loc.Get("ErrorBackupDamaged"),
            TransferError.BackupFailed => Loc.Get("ErrorBackupFailed"),
            TransferError.Download => Loc.Get("ErrorDownload"),
            TransferError.PenGone => Loc.Get("ErrorPenGone"),
            _ => Loc.Format("ErrorOther", job.Exception?.Message),
        };
    }
}

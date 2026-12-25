using System.Windows.Input;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using PenShelf.App.UiTests.Fakes;
using PenShelf.App.ViewModels;
using PenShelf.Core.Sounds;
using static PenShelf.App.UiTests.Fakes.TestCatalog;

namespace PenShelf.App.UiTests;

/// <summary>
/// Random clicks on everything that has to do with the user's own sounds, while cables come loose, writes fail and two pens
/// come and go. No recording may disappear unless the user agreed to that, nothing may stay busy, and no file may be left over.
/// </summary>
/// <remarks>
/// Every recording has another length, so it can be found wherever it is: in the working folder, on a pen, among the backups.
/// More of it: CLICKS_SEEDS=100 CLICKS_FROM=1000 CLICKS_STEPS=300 dotnet test … --filter RandomClicks
/// </remarks>
public sealed class RandomClicksTests(ITestOutputHelper output)
{
    private static readonly int[] Numbers = [301, 302, 303, 304, 305, 306];

    private static int Setting(string name, int otherwise) =>
        int.TryParse(Environment.GetEnvironmentVariable(name), out var value) ? value : otherwise;

    public static TheoryData<int> Seeds => [.. Enumerable.Range(Setting("CLICKS_FROM", 1), Setting("CLICKS_SEEDS", 4))];

    [AvaloniaTheory, MemberData(nameof(Seeds))]
    public async Task NoRecordingIsLost(int seed) => await new Session(seed, output).RunAsync(Setting("CLICKS_STEPS", 150));

    private sealed class Session(int seed, ITestOutputHelper output)
    {
        private readonly Random _random = new(seed);
        private readonly List<string> _log = [];
        /// <summary>Recordings by their length in hundredths of a second, and where they came from.</summary>
        private readonly Dictionary<int, string> _recordings = [];
        /// <summary>The user said that they are not wanted, or made a better one.</summary>
        private readonly HashSet<int> _agreed = [];
        /// <summary>What the open question is about; a recording may end by itself before the answer.</summary>
        private Func<HashSet<int>> _asked = () => [];
        /// <summary>An editor whose recording was sent, and the panel with the earlier recording behind it.</summary>
        private (SoundEditorViewModel Editor, object? Behind, HashSet<int> Recordings)? _sent;
        /// <summary>The user is being asked whether to throw away the recording in that panel.</summary>
        private (SoundEditorViewModel Editor, ConfirmDialogViewModel Question)? _throwsAway;
        private readonly List<TaskCompletionSource> _held = [];
        private readonly bool[] _isPlugged = [false, false];
        private int _lengths;
        private UiSession _ui = null!;
        private FakePen[] _pens = null!;

        private MainWindowViewModel Main => _ui.Host.MainViewModel;
        private SoundsViewModel Sounds => _ui.Host.Sounds!;
        private TransferBarViewModel Transfers => Main.Transfers;
        private OverlayHost Overlay => Main.Overlay;

        private TimeSpan NewLength() => TimeSpan.FromSeconds(1) + TimeSpan.FromMilliseconds(10 * ++_lengths);
        private static int IdOf(TimeSpan length) => (int)Math.Round(length.TotalSeconds * 100);
        private static int IdOf(string? path) => path is not null && WavFile.TryReadInfo(path) is { } info ? IdOf(info.Duration) : 0;
        private static string FolderOf(FakePen pen) => pen.Root.TrimEnd(Path.DirectorySeparatorChar);
        private static string AwayOf(FakePen pen) => FolderOf(pen) + ".away";

        public async Task RunAsync(int steps)
        {
            await using var ui = _ui = await UiSession.StartAsync($"clicks-{seed}");
            _pens = [ui.NewPen("penA"), ui.NewPen("penB")]; // of the same size
            foreach (var pen in _pens)
            {
                Directory.CreateDirectory(pen.PathOf("Rec"));
                pen.WithFile("neznama.bnl", Bytes("unknown", 1_234));
                foreach (var number in new[] { 301, 302 })
                {
                    var length = NewLength();
                    pen.WithFile($"Rec/Rec{number}.wav", FakeSoundTools.Tone(length, 0.1));
                    _recordings[IdOf(length)] = $"{Path.GetFileName(FolderOf(pen))} {number}";
                }
            }
            foreach (var pen in _pens) Directory.Move(FolderOf(pen), AwayOf(pen));
            await PlugAsync(0);
            if (_random.Next(2) == 0) await PlugAsync(1);
            ui.Show(AppPage.Sounds);
            await ui.WaitUntil(() => Sounds.CanReadPen, "read");
            ui.Writer.Hold = HoldAsync;

            var isClosed = false;
            for (var step = 0; step < steps && !isClosed; step++)
            {
                isClosed = await StepAsync();
                for (var k = _random.Next(6); k >= 0; k--)
                {
                    Dispatcher.UIThread.RunJobs();
                    if (_random.Next(3) == 0) await Task.Delay(_random.Next(12));
                }
                await CheckAsync($"step {_log.Count}");
            }
            await CheckTheEndAsync(isClosed);
            output.WriteLine($"{_log.Count} clicks, {_recordings.Count} recordings, {_agreed.Count} not wanted any more");
        }

        /// <summary>Some writes and songs wait until something else has happened, or fail then.</summary>
        private Task HoldAsync(string file)
        {
            if (_random.Next(3) > 0) return Task.CompletedTask;
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_held) _held.Add(gate);
            return gate.Task;
        }

        private async Task PlugAsync(int i)
        {
            Cable.PlugIn(AwayOf(_pens[i]), FolderOf(_pens[i]));
            _isPlugged[i] = true;
            await _ui.ConnectAsync(_pens[i]);
        }

        private async Task UnplugAsync(int i)
        {
            Cable.Unplug(FolderOf(_pens[i]), AwayOf(_pens[i]));
            _isPlugged[i] = false;
            // The running write may notice before the watcher does.
            for (var k = _random.Next(6); k > 0; k--)
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(3);
            }
            await _ui.DisconnectAsync(_pens[i]);
        }

        private void Log(string what) => _log.Add($"{_log.Count + 1} {what}   [{Overlay.Panel?.GetType().Name.Replace("ViewModel", "") ?? "no panel"}, "
            + $"{Overlay.Dialog?.Title ?? "no question"}, pen {(_ui.Host.Pen.SelectedPen is { } pen ? Path.GetFileName(pen.Root.TrimEnd('/')) : "none")}, "
            + $"{Transfers.QueuedCount} waiting{(Transfers.HasActive ? ", one runs" : "")}{(Transfers.HasFailure ? ", failed" : "")}]");

        private void Click(string name, ICommand command)
        {
            if (!command.CanExecute(null)) return;
            Log(name);
            command.Execute(null);
        }

        /// <returns>True when the window is closed.</returns>
        private async Task<bool> StepAsync()
        {
            switch (_random.Next(100))
            {
                case < 12:
                    ClickInTheResults();
                    return false;
                case < 18:
                    if (_random.Next(3) == 0) Click("cancel all", Transfers.CancelAllCommand);
                    else if (_random.Next(2) == 0) Click("cancel the running one", Transfers.CancelCurrentCommand);
                    else if (Transfers.Queue.Count > 0) Click("cancel a waiting one", Transfers.Queue[_random.Next(Transfers.Queue.Count)].CancelCommand);
                    return false;
                case < 30:
                    var i = _random.Next(2);
                    Log($"{(_isPlugged[i] ? "unplug" : "plug in")} pen {i}");
                    await (_isPlugged[i] ? UnplugAsync(i) : PlugAsync(i));
                    return false;
                case < 42:
                    LetWritesGoOn(fails: true);
                    return false;
                case < 46:
                    if (Main.Leaving.IsFree) return false; // it would only end here
                    Log("close the window");
                    return _ui.CloseWindow();
            }
            if (Overlay.Dialog is not { } dialog) ClickInThePanel();
            else if (_random.Next(4) == 0) LetWritesGoOn(fails: true); // the user is still thinking
            else await AnswerAsync(dialog);
            return false;
        }

        private void LetWritesGoOn(bool fails)
        {
            List<TaskCompletionSource> held;
            lock (_held)
            {
                held = [.. _held];
                _held.Clear();
            }
            if (held.Count > 0) Log("the pen goes on");
            foreach (var gate in held)
                if (fails && _random.Next(4) == 0) gate.TrySetException(new IOException("The device is not ready."));
                else gate.TrySetResult();
        }

        private async Task AnswerAsync(ConfirmDialogViewModel dialog)
        {
            var isLeaving = dialog.Title.StartsWith("Ukončit", StringComparison.Ordinal);
            var yes = !isLeaving && _random.Next(3) > 0;
            Log($"answer {(yes ? "yes" : "no")}");
            if (yes && dialog.Title.StartsWith("Zahodit", StringComparison.Ordinal)) _agreed.UnionWith(_asked());
            (yes ? dialog.ConfirmCommand : dialog.CancelCommand).Execute(null);
            for (var k = 0; k < 5; k++)
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(1);
            }
        }

        private void ClickInTheResults()
        {
            switch (_random.Next(5))
            {
                case 0: Click("try again", Transfers.RetryCommand); break;
                case 1:
                    if (Overlay.Dialog is not null) break;
                    var failed = _ui.Host.Failed.All.Select(j => IdOf(j.Sound?.LocalPath)).Where(id => id > 0).ToHashSet();
                    _asked = () => failed;
                    Click("close what failed", Transfers.DismissFailureCommand);
                    break;
                case 2: Click("undo", Transfers.UndoCommand); break;
                case 3: Click("close the result", Transfers.DismissMessageCommand); break;
                default:
                    Transfers.IsResultInUse = _random.Next(2) == 0;
                    Transfers.HideMessage();
                    break;
            }
        }

        private void ClickInThePanel()
        {
            switch (Overlay.Panel)
            {
                case SoundRecorderViewModel recorder: ClickInTheRecorder(recorder); break;
                case SoundEditorViewModel editor: ClickInTheEditor(editor); break;
                case SoundDetailViewModel detail:
                    switch (_random.Next(5))
                    {
                        case 0:
                            detail.Title = "T" + _random.Next(100);
                            Click("save the name", detail.SaveCommand);
                            break;
                        case 1: Click("close the detail", detail.CloseCommand); break;
                        case 2: Click("delete", detail.DeleteCommand); break;
                        case 3: Click("play", detail.Item.PlayCommand); break;
                        default: Click("replace", detail.ReplaceCommand); break;
                    }
                    break;
                case BackupsViewModel backups:
                    if (_random.Next(2) == 0 && backups.Items.Count > 0) Click("restore", backups.Items[_random.Next(backups.Items.Count)].RestoreCommand);
                    else Click("close the backups", backups.CloseCommand);
                    break;
                case null: ClickOnThePage(); break;
            }
        }

        private void ClickInTheRecorder(SoundRecorderViewModel recorder)
        {
            switch (_random.Next(6))
            {
                case 0:
                    _asked = () => Overlay.Panel is SoundEditorViewModel ended ? RecordingsOf(ended) : [];
                    Click("close the recorder", recorder.CancelCommand);
                    break;
                case 1 when recorder.IsRecording:
                    Log("it has recorded for half an hour");
                    _ui.Microphone.Length = SoundRecorderViewModel.Longest;
                    break;
                case 1:
                    var file = Path.GetFullPath(Path.Combine(_ui.Paths.Root, "..", "file.m4a"));
                    File.WriteAllText(file, _random.Next(4) == 0 ? FakeSoundTools.Unreadable : "a voice");
                    _ui.Shell.FilesToPick = [file];
                    Click("choose a file", recorder.PickCommand);
                    break;
                default:
                    // Behind a new one the user has ended only the last good one is kept.
                    if (recorder.IsRecording) _agreed.UnionWith(OlderBehind(recorder));
                    else _ui.Microphone.Length = NewLength();
                    Click(recorder.IsRecording ? "stop" : $"record {_lengths}", recorder.ToggleCommand);
                    break;
            }
        }

        private void ClickInTheEditor(SoundEditorViewModel editor)
        {
            // Nothing else can be done while a song is being made.
            switch (editor.IsSending && _random.Next(3) == 0 ? 0 : _random.Next(12))
            {
                case 0:
                    var shown = RecordingsOf(editor);
                    _asked = () => shown;
                    Click("close the editor", editor.CancelCommand);
                    _throwsAway = Overlay is { Dialog: { } question } && Overlay.Panel == editor ? (editor, question) : null;
                    break;
                case 1 or 2 when editor.IsRecording: Click("record again", editor.RecordAgainCommand); break;
                case 3:
                    var places = editor.Targets.Where(t => t.Number is not { } n || Numbers.Contains(n)).ToList();
                    if (!editor.CanEdit || places.Count == 0) break;
                    editor.Target = _random.Next(3) == 0 ? places[0] : places[_random.Next(places.Count)]; // the songs are the first
                    Log($"to {editor.Target.Number}");
                    break;
                case 4: editor.Title = "N" + _random.Next(100); break;
                case 5: Click("play", editor.PlayCommand); break;
                default:
                    if (editor.UploadCommand.CanExecute(null)) _sent = (editor, editor.Behind, RecordingsIn(editor.Behind));
                    _ui.SoundTools.Encoding = HoldAsync("a song");
                    Click($"upload to {editor.Target?.Number}", editor.UploadCommand);
                    break;
            }
        }

        private void ClickOnThePage()
        {
            var number = Numbers[_random.Next(Numbers.Length)];
            var sticker = Sounds.Stickers.First(s => s.Number == number);
            switch (_random.Next(8))
            {
                case 0: Click("add a sound", Sounds.AddCommand); break;
                case 1: Click("open the backups", _ui.Host.Pen.ShowBackupsCommand); break;
                case 2 when _ui.Host.Pen.Pens.Count > 1:
                    Log("the other pen");
                    _ui.Host.Pen.PickedPen = _ui.Host.Pen.Pens.First(p => p.Root != _ui.Host.Pen.SelectedPen?.Root);
                    break;
                case 3: Click($"delete {sticker.Number}", sticker.DeleteCommand); break;
                default: Click($"open {sticker.Number}", sticker.OpenCommand); break;
            }
        }

        private static HashSet<int> RecordingsOf(SoundEditorViewModel editor) => editor.IsRecording
            ? new[] { IdOf(editor.Source), IdOf(editor.Prepared?.File) }.Where(id => id > 0).ToHashSet() : [];

        private static HashSet<int> OlderBehind(SoundRecorderViewModel recorder)
        {
            var before = new List<SoundEditorViewModel>();
            for (object? panel = recorder.Behind; panel is SoundEditorViewModel editor; panel = editor.Behind) before.Add(editor);
            var last = before.Find(e => !e.HasWarning && !e.IsUnreadable);
            return last is null ? [] : before.Where(e => e != last).SelectMany(RecordingsOf).ToHashSet();
        }

        /// <summary>In the panel and in those behind it.</summary>
        private static HashSet<int> RecordingsIn(object? panel)
        {
            var found = new HashSet<int>();
            for (; panel is IRecordingPanel recording; panel = recording.Behind)
                if (panel is SoundEditorViewModel editor) found.UnionWith(RecordingsOf(editor));
            return found;
        }

        private HashSet<int> Present()
        {
            var folders = _pens.SelectMany(p => new[] { FolderOf(p), AwayOf(p) }).Append(_ui.Paths.SoundsDirectory).Append(_ui.Paths.BackupsDirectory);
            return folders.Where(Directory.Exists).SelectMany(f => Directory.GetFiles(f, "*", SearchOption.AllDirectories))
                .Select(IdOf).Where(id => id > 0).ToHashSet();
        }

        private async Task CheckAsync(string when)
        {
            if (_throwsAway is { } asked && Overlay.Dialog == asked.Question && Overlay.Panel != asked.Editor)
                Fail($"{when}: the recording went on although the user has not answered yet whether to throw it away");
            foreach (var id in RecordingsIn(Overlay.Panel)) _recordings.TryAdd(id, $"recorded before {when}");
            // Once it is on its way, the one behind it was not good enough. But "Cancel" may have led back to that one.
            if (_sent is { } sent && Overlay.Panel != sent.Editor)
            {
                if (Overlay.Panel is null || Overlay.Panel != sent.Behind) _agreed.UnionWith(sent.Recordings);
                _sent = null;
            }
            foreach (var job in _ui.Host.Failed.All)
                if (job.Sound is { } waits && !File.Exists(waits.LocalPath)) Fail($"{when}: the file of '{job.Title}', which waits for another attempt, is gone");

            HashSet<int> Missing() => _recordings.Keys.Except(Present()).Except(_agreed).ToHashSet();
            if (Missing().Count == 0) return;
            await _ui.SettleAsync(); // it may be just on its way
            if (Missing() is { Count: > 0 } lost) Fail($"{when}: lost {string.Join(", ", lost.Select(id => $"{id} ({_recordings[id]})"))}");
        }

        private async Task CheckTheEndAsync(bool isClosed)
        {
            _ui.Writer.Hold = null;
            LetWritesGoOn(fails: false);
            _ui.SoundTools.Encoding = Task.CompletedTask;
            await _ui.WaitUntil(() => _ui.Host.Pen.IsIdle, "idle");
            await _ui.SettleAsync();
            await CheckAsync("at the end");
            if (isClosed) return;

            var busy = Sounds.Stickers.Concat(Sounds.Music).Where(s => s.IsBusy).Select(s => s.FullTitle).ToList();
            if (busy.Count > 0) Fail("busy forever: " + string.Join(", ", busy));
            if (Transfers.HasActive || Transfers.HasQueue) Fail("a transfer is shown although none runs");
            if (_ui.Host.Pen.SelectedPen is not null)
                await _ui.WaitUntil(() => Sounds.CanReadPen && _ui.Host.Pen.RefreshCommand.CanExecute(null), "the pen can be used again");

            var files = Directory.Exists(_ui.Paths.SoundsDirectory) ? Directory.GetFiles(_ui.Paths.SoundsDirectory).Length : 0;
            var expected = _ui.Host.Failed.All.Count(j => j.Sound is not null);
            for (object? panel = Overlay.Panel; panel is IRecordingPanel recording; panel = recording.Behind)
                expected += panel switch
                {
                    SoundEditorViewModel editor => (editor.Prepared is null ? 0 : 1) + (editor.IsRecording && File.Exists(editor.Source) ? 1 : 0)
                        + (editor is { IsSending: true, Target.Number: null } ? 1 : 0), // the song waits until the open question is answered
                    SoundRecorderViewModel { IsRecording: true } => 1,
                    _ => 0,
                };
            if (files != expected) Fail($"{files} files in the working folder, but only {expected} belong to something");
        }

        private void Fail(string what)
        {
            foreach (var line in _log.TakeLast(50)) output.WriteLine(line);
            Assert.Fail(what);
        }
    }
}

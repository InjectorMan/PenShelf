using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using PenShelf.App.UiTests.Fakes;
using PenShelf.App.ViewModels;
using PenShelf.App.Views;
using PenShelf.Core.Backups;
using PenShelf.Core.Sounds;
using static PenShelf.App.UiTests.Fakes.TestCatalog;

namespace PenShelf.App.UiTests;

/// <summary>The page with the user's own sounds: stickers, songs, and the panels for a new and an existing sound.</summary>
public sealed class SoundsTests
{
    private static readonly byte[] Old = FakeSoundTools.Tone(TimeSpan.FromSeconds(65), 0.1);

    /// <summary>A pen with sounds on the stickers 301 and 302, one song and a book.</summary>
    private static FakePen PenWithSounds(UiSession ui)
    {
        var pen = ui.NewPen("pen").WithFile("neznama.bnl", Bytes("unknown", 1_234)).WithFile("pisnicka.mp3", Bytes("song", 5_000));
        Directory.CreateDirectory(pen.PathOf("Rec"));
        return pen.WithFile("Rec/Rec301.wav", Old).WithFile("Rec/Rec302.wav", FakeSoundTools.Tone(TimeSpan.FromSeconds(2), 0.1));
    }

    private static async Task<UiSession> StartAsync(string name, bool connect = true, string language = "cs")
    {
        var ui = await UiSession.StartAsync(name, language);
        if (connect) await ui.ConnectAsync(PenWithSounds(ui));
        ui.Show(AppPage.Sounds);
        if (connect) await ui.WaitUntil(() => Sounds(ui).CanReadPen, "sounds read");
        return ui;
    }

    private static SoundsViewModel Sounds(UiSession ui) => ui.Host.Sounds!;

    private static string Source(UiSession ui, string name, string content = "a voice")
    {
        var path = Path.Combine(ui.Paths.Root, "..", name);
        File.WriteAllText(path, content);
        return Path.GetFullPath(path);
    }

    private static ListBoxItem Row(UiSession ui, Func<SoundItemViewModel, bool> which) =>
        ui.PageOf<SoundsPanel>().GetVisualDescendants().OfType<ListBoxItem>()
            .Single(i => i.IsEffectivelyVisible && i.DataContext is SoundItemViewModel item && which(item));

    private static ListBoxItem Sticker(UiSession ui, int number) => Row(ui, i => i.Number == number);

    private static SoundItemViewModel Item(UiSession ui, int number) => Sounds(ui).Stickers.Single(s => s.Number == number);

    private static T Named<T>(UiSession ui, string name) where T : Control =>
        ui.Window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name && c.IsEffectivelyVisible);

    private static Button WithClass(Control row, string name) =>
        row.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains(name) && b.IsEffectivelyVisible);

    private static async Task<SoundEditorViewModel> EditorAsync(UiSession ui)
    {
        await ui.WaitUntil(() => ui.Host.MainViewModel.Overlay.Panel is SoundEditorViewModel { IsPreparing: false }, "sound prepared");
        return (SoundEditorViewModel)ui.Host.MainViewModel.Overlay.Panel!;
    }

    /// <summary>In the panel of a new sound takes a file instead of the microphone.</summary>
    private static async Task ChooseFileAsync(UiSession ui)
    {
        await RecorderAsync(ui);
        ui.Click(Named<Button>(ui, "PickButton"));
    }

    private static async Task RecorderAsync(UiSession ui) =>
        await ui.WaitUntil(() => ui.Visible<SoundRecorderView>().Any(), "recorder open");

    private static string[] WorkFiles(UiSession ui) =>
        Directory.Exists(ui.Paths.SoundsDirectory) ? Directory.GetFiles(ui.Paths.SoundsDirectory) : [];

    private static bool Contains(UiSession ui, string path, Func<byte[], bool> content) =>
        File.Exists(Path.Combine(ui.Host.Pen.SelectedPen!.Root, path)) && content(File.ReadAllBytes(Path.Combine(ui.Host.Pen.SelectedPen!.Root, path)));

    [AvaloniaFact]
    public async Task Sheet_ShowsWhichStickersAreFree_AndHowLongTheSoundsAre()
    {
        await using var ui = await StartAsync(nameof(Sheet_ShowsWhichStickersAreFree_AndHowLongTheSoundsAre));

        Assert.Equal(108, Sounds(ui).Stickers.Count);
        Assert.Equal([301, 302], Sounds(ui).Stickers.Where(s => s.HasSound).Select(s => s.Number!.Value));
        Assert.True(ui.ShowsText("1:05"));
        Assert.True(ui.ShowsText("Samolepky 2"));
        Assert.True(ui.ShowsText("MP3 1"));
        Assert.True(ui.ShowsTextStartingWith("Samolepky: 2 z 108 · MP3: 1 · "));
        Assert.Equal("REC301, Bez názvu, 1:05", ControlAutomationPeer.CreatePeerForElement(Sticker(ui, 301)).GetName());
        Assert.Equal("REC303, Volná", ControlAutomationPeer.CreatePeerForElement(Sticker(ui, 303)).GetName());
        ui.Screenshot("stickers");

        ui.Click(Named<RadioButton>(ui, "MusicTab"));
        await ui.WaitUntil(() => ui.ShowsText("pisnicka"), "songs shown");
        ui.Screenshot("songs");
    }

    [AvaloniaFact]
    public async Task ClickOnAFreeSticker_PicksAFile_AndPutsItThere()
    {
        await using var ui = await StartAsync(nameof(ClickOnAFreeSticker_PicksAFile_AndPutsItThere));
        ui.Shell.FilesToPick = [Source(ui, "Lednice.m4a")];

        ui.Click(Sticker(ui, 304));
        await ChooseFileAsync(ui);
        var editor = await EditorAsync(ui);
        Assert.Equal(("Lednice", 304), (editor.Title, editor.Target!.Number));
        Assert.StartsWith("0:04 · zesíleno o ", Named<TextBlock>(ui, "InfoText").Text);
        Assert.False(editor.HasNotice);
        ui.Screenshot("editor");
        ui.Type("Lednička"); // the suggested name is selected
        Assert.Equal("Lednička", editor.Title);

        ui.Click(Named<Button>(ui, "UploadButton"));
        await ui.WaitUntil(() => Item(ui, 304) is { HasSound: true, IsBusy: false }, "sound on the sticker");

        Assert.Equal(("Lednička", "0:04"), (Item(ui, 304).Title, Item(ui, 304).LengthText));
        var written = WavFile.TryReadInfo(Path.Combine(ui.Host.Pen.SelectedPen!.Root, "Rec", "Rec304.wav"))!;
        Assert.Equal(2, written.Channels);
        Assert.False(ui.Host.MainViewModel.Overlay.IsOpen);
        Assert.True(ui.ShowsText("Nahráno: REC304 · Lednička"));
        await ui.WaitUntil(() => WorkFiles(ui).Length == 0, "no files left behind");
    }

    [AvaloniaFact]
    public async Task AddButton_OffersTheFirstFreeSticker_AndGoesThroughAllFiles()
    {
        await using var ui = await StartAsync(nameof(AddButton_OffersTheFirstFreeSticker_AndGoesThroughAllFiles));
        ui.Shell.FilesToPick = [Source(ui, "Zrcadlo.m4a"), Source(ui, "Dveře.wav")];

        ui.Click(Named<Button>(ui, "AddSoundButton"));
        await ChooseFileAsync(ui);
        var first = await EditorAsync(ui);
        Assert.Equal(("Nový zvuk 1 z 2", 303), (first.Heading, first.Target!.Number));
        ui.Click(Named<Button>(ui, "UploadButton"));

        await ui.WaitUntil(() => ui.Host.MainViewModel.Overlay.Panel is SoundEditorViewModel e && e != first, "second file");
        var second = await EditorAsync(ui);
        // Not the one the first sound is just being written to.
        Assert.Equal(("Nový zvuk 2 z 2", "Dveře", 304), (second.Heading, second.Title, second.Target!.Number));
        ui.Click(Named<Button>(ui, "UploadButton"));

        await ui.WaitUntil(() => Item(ui, 303).HasSound && Item(ui, 304).HasSound, "both on the pen");
        Assert.Equal(["Zrcadlo", "Dveře"], new[] { 303, 304 }.Select(n => Item(ui, n).Title));
    }

    [AvaloniaFact]
    public async Task Recording_FromTheMicrophoneToTheSticker()
    {
        await using var ui = await StartAsync(nameof(Recording_FromTheMicrophoneToTheSticker));
        ui.Click(Sticker(ui, 304));
        await RecorderAsync(ui);
        Assert.False(ui.Microphone.IsOn, "the microphone waits for the button");
        Assert.True(ui.ShowsText("REC304"));
        ui.Screenshot("ready");

        ui.Click(Named<Button>(ui, "RecordButton"));
        await ui.WaitUntil(() => ui.Microphone.IsOn && Named<TextBlock>(ui, "TimeText").Text == "0:03", "records");
        Assert.True(ui.ShowsText("Nahrávám. Až domluvíte, klikněte znovu."));
        Assert.True(Named<ProgressBar>(ui, "LevelBar").Value > 10);
        Assert.False(Named<Button>(ui, "PickButton").IsEffectivelyEnabled);
        Assert.Equal("Hotovo", ControlAutomationPeer.CreatePeerForElement(Named<Button>(ui, "RecordButton")).GetName());
        ui.Screenshot("recording");

        ui.Click(Named<Button>(ui, "RecordButton"));
        var editor = await EditorAsync(ui);
        Assert.False(ui.Microphone.IsOn);
        Assert.Equal((304, "", true), (editor.Target!.Number, editor.Title, editor.IsRecording));
        ui.Type("Babička");
        ui.Screenshot("recorded");
        ui.PressKey(Key.Enter, PhysicalKey.Enter);

        await ui.WaitUntil(() => Item(ui, 304) is { Title: "Babička", IsBusy: false }, "on the sticker");
        await ui.WaitUntil(() => WorkFiles(ui).Length == 0, "nothing left behind");
    }

    /// <summary>Records what the microphone has to say, in the panel that is open.</summary>
    private static async Task<SoundEditorViewModel> SpeakAsync(UiSession ui)
    {
        await RecorderAsync(ui);
        ui.Click(Named<Button>(ui, "RecordButton"));
        await ui.WaitUntil(() => ui.Microphone.IsOn, "records");
        ui.Click(Named<Button>(ui, "RecordButton"));
        return await EditorAsync(ui);
    }

    /// <summary>Records a sound for the sticker, or among the songs, and sends it to the pen under the name.</summary>
    private static async Task RecordAsync(UiSession ui, int? sticker, string name)
    {
        ui.Click(sticker is { } n ? Sticker(ui, n) : Named<Button>(ui, "AddSoundButton"));
        await SpeakAsync(ui);
        ui.Type(name);
        ui.PressKey(Key.Enter, PhysicalKey.Enter);
        await ui.WaitUntil(() => !ui.Host.MainViewModel.Overlay.IsOpen, "sent");
    }

    [AvaloniaFact]
    public async Task ARecordingThatDidNotGetToThePen_IsKeptForTheNextAttempt()
    {
        await using var ui = await StartAsync(nameof(ARecordingThatDidNotGetToThePen_IsKeptForTheNextAttempt));
        var transfers = ui.Host.MainViewModel.Transfers;
        ui.Writer.Failing["Rec/Rec304.wav"] = new IOException("The device is not ready.");
        ui.Writer.Failing["Rec/Rec301.wav"] = new IOException("The device is not ready.");

        await RecordAsync(ui, 304, "Babička");
        await ui.WaitUntil(() => transfers.HasFailure, "failed");
        Assert.EndsWith(" Nahrávka počká, dokud tuhle zprávu nezavřete.", transfers.Failure);
        Assert.Single(WorkFiles(ui));
        Assert.True(Item(ui, 304).IsFree);
        ui.Screenshot("kept");

        ui.Writer.Failing.TryRemove("Rec/Rec304.wav", out _);
        ui.Click(ui.ButtonWithText("Zkusit znovu"));
        await ui.WaitUntil(() => Item(ui, 304) is { Title: "Babička", IsBusy: false }, "on the sticker");
        await ui.WaitUntil(() => WorkFiles(ui).Length == 0, "not needed any more");

        // One that replaces another: the old sound is back meanwhile, and closing the message throws the new one away.
        ui.Click(Sticker(ui, 301));
        await ui.WaitUntil(() => ui.Visible<SoundDetailView>().Any(), "detail open");
        ui.Click(Named<Button>(ui, "ReplaceButton"));
        await RecorderAsync(ui);
        ui.Click(Named<Button>(ui, "RecordButton"));
        await ui.WaitUntil(() => ui.Microphone.IsOn, "records");
        ui.Click(Named<Button>(ui, "RecordButton"));
        await EditorAsync(ui);
        ui.PressKey(Key.Enter, PhysicalKey.Enter);
        await ui.WaitUntil(() => transfers.HasFailure && WorkFiles(ui).Length == 1, "failed");
        ui.Click(Named<Button>(ui, "DismissFailureButton"));
        await ui.WaitUntil(() => ui.Dialog is not null, "asks first");
        Assert.True(ui.ShowsText("Zahodit nahrávku?"));
        ui.ConfirmDialog(confirm: false);
        await ui.WaitUntil(() => ui.Dialog is null, "answered");
        Assert.True(transfers.HasFailure);
        Assert.Single(WorkFiles(ui));
        ui.Click(Named<Button>(ui, "DismissFailureButton"));
        await ui.WaitUntil(() => ui.Dialog is not null, "asks again");
        ui.ConfirmDialog(confirm: true);
        await ui.WaitUntil(() => WorkFiles(ui).Length == 0, "thrown away");
        Assert.False(transfers.HasFailure);
    }

    [AvaloniaFact]
    public async Task ASoundFromAFile_IsLetGoWithoutAQuestion_BecauseTheFileStays()
    {
        await using var ui = await StartAsync(nameof(ASoundFromAFile_IsLetGoWithoutAQuestion_BecauseTheFileStays));
        var transfers = ui.Host.MainViewModel.Transfers;
        ui.Writer.Failing["Rec/Rec303.wav"] = new IOException("The device is not ready.");
        var source = Source(ui, "Lednice.m4a");
        Sounds(ui).Add([source]);
        await EditorAsync(ui);
        ui.Click(Named<Button>(ui, "UploadButton"));
        await ui.WaitUntil(() => transfers.HasFailure, "failed");
        Assert.DoesNotContain("Nahrávka počká", transfers.Failure);
        Assert.True(ui.Host.MainViewModel.Leaving.IsFree);

        ui.Click(Named<Button>(ui, "DismissFailureButton"));

        await ui.WaitUntil(() => !transfers.HasFailure && WorkFiles(ui).Length == 0, "let go");
        Assert.Null(ui.Dialog);
        Assert.True(File.Exists(source));
    }

    [AvaloniaTheory]
    [InlineData("Pohádka o Smolíčkovi", "Pohádka o Budulínkovi", "Pohadka_o.mp3", "Pohadka_o2.mp3")]
    [InlineData("", "", "sound.mp3", "sound2.mp3")]
    public async Task AWaitingSong_IsNotReplacedByOneWithASimilarName(string first, string second, string firstFile, string secondFile)
    {
        await using var ui = await StartAsync($"{nameof(AWaitingSong_IsNotReplacedByOneWithASimilarName)}-{second.Length}");
        var transfers = ui.Host.MainViewModel.Transfers;
        ui.Click(Named<RadioButton>(ui, "MusicTab"));
        ui.Writer.Failing[firstFile] = new IOException("The device is not ready.");
        await RecordAsync(ui, null, first);
        await ui.WaitUntil(() => transfers.HasFailure, "failed");

        await RecordAsync(ui, null, second);

        await ui.WaitUntil(() => Sounds(ui).Music.Any(m => m.Sound!.Path == secondFile), "the second one is there");
        await ui.WaitUntil(() => WorkFiles(ui).Length == 1, "only the first one waits");
        Assert.True(transfers.HasFailure);
        ui.Writer.Failing.Clear();
        ui.Click(ui.ButtonWithText("Zkusit znovu"));
        await ui.WaitUntil(() => Sounds(ui).Music.Any(m => m.Sound!.Path == firstFile), "both are there");
        await ui.WaitUntil(() => WorkFiles(ui).Length == 0, "nothing left behind");
    }

    [AvaloniaFact]
    public async Task SongsTriedAgain_KeepTheirOrder_BecauseThePenPlaysThemInIt()
    {
        await using var ui = await StartAsync(nameof(SongsTriedAgain_KeepTheirOrder_BecauseThePenPlaysThemInIt));
        var transfers = ui.Host.MainViewModel.Transfers;
        ui.Click(Named<RadioButton>(ui, "MusicTab"));
        var busy = new TaskCompletionSource();
        ui.Writer.Delayed["prvni.mp3"] = busy.Task;
        foreach (var name in new[] { "první", "druhá", "třetí" }) await RecordAsync(ui, null, name);
        await ui.WaitUntil(() => transfers.QueuedCount == 2, "two wait");
        ui.Click(ui.ButtonWithText("Zrušit vše"));
        await ui.WaitUntil(() => transfers is { HasFailure: true, HasActive: false }, "canceled");
        busy.SetResult();
        var order = new List<string>();
        ui.Writer.Writing += order.Add;

        ui.Click(ui.ButtonWithText("Zkusit znovu"));

        await ui.WaitUntil(() => Sounds(ui).Music.Count == 4, "all there");
        Assert.Equal(["prvni.mp3", "druha.mp3", "treti.mp3"], order);
    }

    [AvaloniaFact]
    public async Task AReplacedRecording_ComesBackFromTheBackups()
    {
        await using var ui = await StartAsync(nameof(AReplacedRecording_ComesBackFromTheBackups));
        ui.Click(Sticker(ui, 301));
        await ui.WaitUntil(() => ui.Visible<SoundDetailView>().Any(), "detail open");
        ui.Click(Named<Button>(ui, "ReplaceButton"));
        await SpeakAsync(ui);
        ui.Type("Nová");
        ui.Click(Named<Button>(ui, "UploadButton"));
        await ui.WaitUntil(() => Item(ui, 301) is { Title: "Nová", IsBusy: false }, "replaced");

        var panel = await ui.OpenBackupsAsync();
        await ui.WaitUntil(() => ui.BackupRows().Count == 1, "the old one is listed");
        ui.Click(ui.ButtonWithText("Obnovit", panel));

        await ui.WaitUntil(() => Contains(ui, "Rec/Rec301.wav", b => b.SequenceEqual(Old)), "the old one is back");
        ui.Hover(ui.ButtonWithText("×", panel)); // it comes to the top of the list, so not under the mouse
        await ui.WaitUntil(() => ui.BackupRows().Count == 2, "the new one has a backup");
        Assert.Contains("REC301 · Nová", ui.Host.Backups.List().Select(b => b.Title));
    }

    [AvaloniaFact]
    public async Task ARecordingCanceledWithTheWholeQueue_IsKeptToo()
    {
        await using var ui = await StartAsync(nameof(ARecordingCanceledWithTheWholeQueue_IsKeptToo));
        var transfers = ui.Host.MainViewModel.Transfers;
        var busy = new TaskCompletionSource();
        ui.Writer.Delayed["Rec/Rec304.wav"] = busy.Task;
        await RecordAsync(ui, 304, "Babička");
        await RecordAsync(ui, 305, "Děda");
        await ui.WaitUntil(() => transfers.QueuedCount == 1, "one waits for the other");

        ui.Click(ui.ButtonWithText("Zrušit vše"));

        await ui.WaitUntil(() => transfers.Failure is not null && !transfers.HasActive, "canceled");
        Assert.Equal("Zrušeno: REC304 · Babička (celkem nedokončených: 2). Nahrávka počká, dokud tuhle zprávu nezavřete.", transfers.Failure);
        Assert.Equal(2, WorkFiles(ui).Length);

        busy.SetResult();
        ui.Click(ui.ButtonWithText("Zkusit znovu"));
        await ui.WaitUntil(() => Item(ui, 304).Title == "Babička" && Item(ui, 305).Title == "Děda", "both on their stickers");
        await ui.WaitUntil(() => WorkFiles(ui).Length == 0, "nothing left behind");
    }

    [AvaloniaFact]
    public async Task ASecondRecording_ForAStickerWhoseFirstOneWasCanceled_GetsToThePen()
    {
        await using var ui = await StartAsync(nameof(ASecondRecording_ForAStickerWhoseFirstOneWasCanceled_GetsToThePen));
        var transfers = ui.Host.MainViewModel.Transfers;
        var busy = new TaskCompletionSource();
        ui.Writer.Delayed["Rec/Rec303.wav"] = busy.Task;
        await RecordAsync(ui, 303, "Zdržuje");
        await RecordAsync(ui, 304, "Napoprvé");
        await ui.WaitUntil(() => transfers.QueuedCount == 1, "one waits for the other");

        transfers.Queue.Single().CancelCommand.Execute(null);
        Assert.False(Item(ui, 304).IsBusy);
        await RecordAsync(ui, 304, "Podruhé");
        Assert.True(Item(ui, 304).IsBusy);
        busy.SetResult();

        await ui.WaitUntil(() => Item(ui, 304) is { Title: "Podruhé", IsBusy: false }, "the second one is there");
        Assert.StartsWith("Zrušeno: REC304 · Napoprvé. ", transfers.Failure); // only the user knows whether it is needed
        await ui.WaitUntil(() => WorkFiles(ui).Length == 1, "the first one waits");
        ui.Click(ui.ButtonWithText("Zkusit znovu"));
        await ui.WaitUntil(() => transfers.Failure?.StartsWith("Nepodařilo se nahrát REC304 · Napoprvé: v tužce už je", StringComparison.Ordinal) == true, "does not replace the other");
        Assert.Equal("Podruhé", Item(ui, 304).Title);
        Assert.Single(WorkFiles(ui));
    }

    [AvaloniaFact]
    public async Task RecordingAgain_KeepsTheFirstTake_UntilTheNextOneIsSent()
    {
        await using var ui = await StartAsync(nameof(RecordingAgain_KeepsTheFirstTake_UntilTheNextOneIsSent));
        ui.Click(Sticker(ui, 305));
        await RecorderAsync(ui);
        ui.PressKey(Key.Enter, PhysicalKey.Enter); // the keyboard does the same as the mouse
        await ui.WaitUntil(() => ui.Microphone.IsOn, "records");
        ui.PressKey(Key.Enter, PhysicalKey.Enter);
        var first = await EditorAsync(ui);
        ui.Type("Babička");
        var leaving = ui.Host.MainViewModel.Leaving;

        // Closed without a new recording, also in the middle of one.
        ui.Click(Named<Button>(ui, "AgainButton"));
        await RecorderAsync(ui);
        Assert.False(leaving.IsFree);
        ui.PressKey(Key.Escape, PhysicalKey.Escape);
        await ui.WaitUntil(() => ui.Host.MainViewModel.Overlay.Panel == first, "the first take is back");
        ui.Click(Named<Button>(ui, "AgainButton"));
        await RecorderAsync(ui);
        ui.Click(Named<Button>(ui, "RecordButton"));
        await ui.WaitUntil(() => ui.Microphone.IsOn, "records again");
        ui.PressKey(Key.Escape, PhysicalKey.Escape);
        await ui.WaitUntil(() => ui.Dialog is not null, "asks about the running one");
        ui.ConfirmDialog(confirm: true);
        await ui.WaitUntil(() => ui.Host.MainViewModel.Overlay.Panel == first, "the first take is back again");
        Assert.False(ui.Microphone.IsOn);
        await ui.WaitUntil(() => WorkFiles(ui).Length == 1, "with its file");
        Assert.Equal(("Babička", 305, true), (first.Title, first.Target!.Number, first.UploadCommand.CanExecute(null)));

        // A finished one takes its place, and its name. But it may be worse, so the first one is still there.
        ui.Click(Named<Button>(ui, "AgainButton"));
        var second = await SpeakAsync(ui);
        Assert.NotSame(first, second);
        Assert.Equal(("Babička", 305, 3), (second.Title, second.Target!.Number, ui.Microphone.Recordings));
        ui.PressKey(Key.Escape, PhysicalKey.Escape);
        await ui.WaitUntil(() => ui.Dialog is not null, "asks about the second one");
        Assert.Equal("Nepůjde vrátit. Předchozí nahrávka zůstane a vrátíte se k ní.", ui.Host.MainViewModel.Overlay.Dialog!.Text);
        ui.ConfirmDialog(confirm: true);
        await ui.WaitUntil(() => ui.Host.MainViewModel.Overlay.Panel == first, "back at the first one");
        await ui.WaitUntil(() => WorkFiles(ui).Length == 1, "with its file");

        ui.Click(Named<Button>(ui, "AgainButton"));
        await SpeakAsync(ui);
        ui.Click(Named<Button>(ui, "UploadButton"));
        await ui.WaitUntil(() => Item(ui, 305) is { Title: "Babička", IsBusy: false }, "on the sticker");
        await ui.WaitUntil(() => WorkFiles(ui).Length == 0, "nothing left behind");
        Assert.True(leaving.IsFree);
    }

    [AvaloniaFact]
    public async Task RecordingAgainAndAgain_KeepsOnlyTheLastGoodTakeBefore()
    {
        await using var ui = await StartAsync(nameof(RecordingAgainAndAgain_KeepsOnlyTheLastGoodTakeBefore));
        ui.Click(Sticker(ui, 305));
        await SpeakAsync(ui);
        ui.Click(Named<Button>(ui, "AgainButton"));
        var second = await SpeakAsync(ui);
        ui.Click(Named<Button>(ui, "AgainButton"));
        await RecorderAsync(ui);
        ui.Click(Named<Button>(ui, "RecordButton"));
        await ui.WaitUntil(() => ui.Microphone.IsOn, "records");
        ui.Microphone.IsStuck = true; // the third one ends by itself
        var third = await EditorAsync(ui);
        Assert.Same(second, third.Behind);
        Assert.Equal(3, WorkFiles(ui).Length); // nothing is thrown away because of it
        ui.Microphone.IsStuck = false;
        ui.Click(Named<Button>(ui, "AgainButton"));
        var fourth = await SpeakAsync(ui);

        await ui.WaitUntil(() => WorkFiles(ui).Length == 2, "only two are left");
        Assert.Same(second, fourth.Behind);
        foreach (var (panel, text) in new (object?, string)[]
            { (second, "Nepůjde vrátit. Předchozí nahrávka zůstane a vrátíte se k ní."), (null, "Ještě není v tužce a nepůjde vrátit.") })
        {
            ui.PressKey(Key.Escape, PhysicalKey.Escape);
            await ui.WaitUntil(() => ui.Dialog is not null, "asks");
            Assert.Equal(text, ui.Host.MainViewModel.Overlay.Dialog!.Text);
            ui.ConfirmDialog(confirm: true);
            await ui.WaitUntil(() => ui.Host.MainViewModel.Overlay.Panel == panel, "thrown away");
        }
        await ui.WaitUntil(() => WorkFiles(ui).Length == 0, "nothing left behind");
    }

    /// <summary>The user hears at once that the second take is worse; it may be ready for the panel before the question is answered, or not.</summary>
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ThrowingTheSecondTakeAway_ReturnsToTheFirst_HoweverQuickTheAnswerIs(bool waits)
    {
        await using var ui = await StartAsync($"{nameof(ThrowingTheSecondTakeAway_ReturnsToTheFirst_HoweverQuickTheAnswerIs)}-{waits}");
        ui.Click(Sticker(ui, 305));
        var first = await SpeakAsync(ui);
        ui.Click(Named<Button>(ui, "AgainButton"));
        await RecorderAsync(ui);
        ui.Click(Named<Button>(ui, "RecordButton"));
        await ui.WaitUntil(() => ui.Microphone.IsOn, "records");
        ui.Click(Named<Button>(ui, "RecordButton"));
        ui.PressKey(Key.Escape, PhysicalKey.Escape);
        Assert.NotNull(ui.Dialog);
        if (waits) await EditorAsync(ui);
        ui.ConfirmDialog(confirm: true);

        await ui.WaitUntil(() => ui.Host.MainViewModel.Overlay.Panel == first, "back at the first one");
        await ui.WaitUntil(() => WorkFiles(ui).Length == 1, "with its file");
        Assert.True(File.Exists(first.Prepared!.File));
    }

    [AvaloniaFact]
    public async Task RecordingAgain_OffersNoFile_WhichWouldTakeThePlaceOfTheFirstTake()
    {
        await using var ui = await StartAsync(nameof(RecordingAgain_OffersNoFile_WhichWouldTakeThePlaceOfTheFirstTake));
        ui.Shell.FilesToPick = [Source(ui, "Lednice.m4a")];
        ui.Click(Sticker(ui, 305));
        await RecorderAsync(ui);
        Assert.True(ui.HasButton("Vybrat soubor…"));
        var first = await SpeakAsync(ui);
        ui.Click(Named<Button>(ui, "AgainButton"));
        await RecorderAsync(ui);
        Assert.False(ui.HasButton("Vybrat soubor…"));

        ui.PressKey(Key.O, PhysicalKey.O, RawInputModifiers.Control);
        Sounds(ui).Add(ui.Shell.FilesToPick);
        await ui.SettleAsync();
        Assert.Equal(0, ui.Shell.Picks);
        Assert.IsType<SoundRecorderViewModel>(ui.Host.MainViewModel.Overlay.Panel);

        ui.PressKey(Key.Escape, PhysicalKey.Escape);
        await ui.WaitUntil(() => ui.Host.MainViewModel.Overlay.Panel == first, "the first take is back");
        Assert.True(File.Exists(first.Prepared!.File));
    }

    [AvaloniaTheory]
    [InlineData("the microphone was unplugged")]
    [InlineData("nobody has ended it")]
    [InlineData("it cannot be prepared")]
    public async Task ASecondTakeThatDidNotGoAsWanted_LeavesTheFirstOneWaiting(string what)
    {
        await using var ui = await StartAsync($"{nameof(ASecondTakeThatDidNotGoAsWanted_LeavesTheFirstOneWaiting)}-{what[..6].Trim()}");
        ui.Click(Sticker(ui, 305));
        var first = await SpeakAsync(ui);
        ui.Type("Babička");
        var file = first.Prepared!.File;

        ui.Click(Named<Button>(ui, "AgainButton"));
        await RecorderAsync(ui);
        ui.Microphone.WritesNonsense = what == "it cannot be prepared";
        ui.Click(Named<Button>(ui, "RecordButton"));
        await ui.WaitUntil(() => ui.Microphone.IsOn, "records");
        if (ui.Microphone.WritesNonsense) ui.Click(Named<Button>(ui, "RecordButton"));
        else if (what.StartsWith("nobody", StringComparison.Ordinal)) ui.Microphone.Length = SoundRecorderViewModel.Longest;
        else ui.Microphone.IsStuck = true;
        var second = await EditorAsync(ui);
        await ui.SettleAsync();

        Assert.NotSame(first, second);
        Assert.Equal("Předchozí nahrávka zůstala, vrátíte se k ní tlačítkem Zrušit.", Named<TextBlock>(ui, "KeptText").Text);
        Assert.True(File.Exists(file));
        ui.Screenshot("kept");

        ui.Click(Named<Button>(ui, "CancelButton"));
        await ui.WaitUntil(() => ui.Dialog is not null, "asks about the second one");
        ui.ConfirmDialog(confirm: true);
        await ui.WaitUntil(() => ui.Host.MainViewModel.Overlay.Panel == first, "back at the first one");
        await ui.WaitUntil(() => WorkFiles(ui).Length == 1, "the second one is gone");
        Assert.Equal(("Babička", 305), (first.Title, first.Target!.Number));
        ui.Click(Named<Button>(ui, "UploadButton"));
        await ui.WaitUntil(() => Item(ui, 305) is { Title: "Babička", IsBusy: false }, "on the sticker");
        await ui.WaitUntil(() => WorkFiles(ui).Length == 0, "nothing left behind");
    }

    [AvaloniaFact]
    public async Task ASecondTakeThatEndedByItself_ButIsGoodEnough_ReplacesTheFirstOneOnceItIsSent()
    {
        await using var ui = await StartAsync(nameof(ASecondTakeThatEndedByItself_ButIsGoodEnough_ReplacesTheFirstOneOnceItIsSent));
        ui.Click(Sticker(ui, 305));
        var first = await SpeakAsync(ui);
        ui.Click(Named<Button>(ui, "AgainButton"));
        await RecorderAsync(ui);
        ui.Click(Named<Button>(ui, "RecordButton"));
        await ui.WaitUntil(() => ui.Microphone.IsOn, "records");
        ui.Microphone.IsStuck = true;
        var second = await EditorAsync(ui);
        Assert.Same(first, second.Behind);

        ui.Click(Named<Button>(ui, "UploadButton"));

        await ui.WaitUntil(() => Item(ui, 305) is { HasSound: true, IsBusy: false }, "on the sticker");
        Assert.False(ui.Host.MainViewModel.Overlay.IsOpen);
        await ui.WaitUntil(() => WorkFiles(ui).Length == 0, "nothing left behind");
    }

    [AvaloniaFact]
    public async Task ARecordingThatEndsByItself_WhileItIsAskedAbout_IsTheOneThatIsThrownAway()
    {
        await using var ui = await StartAsync(nameof(ARecordingThatEndsByItself_WhileItIsAskedAbout_IsTheOneThatIsThrownAway));
        ui.Click(Sticker(ui, 305));
        var first = await SpeakAsync(ui);
        ui.Click(Named<Button>(ui, "AgainButton"));
        await RecorderAsync(ui);
        ui.Click(Named<Button>(ui, "RecordButton"));
        await ui.WaitUntil(() => ui.Microphone.IsOn, "records");
        ui.PressKey(Key.Escape, PhysicalKey.Escape);
        await ui.WaitUntil(() => ui.Dialog is not null, "asks");
        ui.Microphone.IsStuck = true;
        await ui.WaitUntil(() => ui.Host.MainViewModel.Overlay.Panel is SoundEditorViewModel, "ended by itself");

        ui.ConfirmDialog(confirm: true);

        await ui.WaitUntil(() => ui.Host.MainViewModel.Overlay.Panel == first, "back at the first one");
        await ui.WaitUntil(() => WorkFiles(ui).Length == 1, "only the first one is left");
        Assert.True(File.Exists(first.Prepared!.File));
        Assert.Null(ui.Dialog);
    }

    /// <summary>The song is ready before the user has answered whether to throw the recording away.</summary>
    [AvaloniaTheory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task CancelWhileASongIsBeingMade_WaitsForTheAnswer(bool throwsAway, bool hasFirstTake)
    {
        await using var ui = await StartAsync($"{nameof(CancelWhileASongIsBeingMade_WaitsForTheAnswer)}-{throwsAway}-{hasFirstTake}");
        var songs = Sounds(ui).Music.Count;
        ui.Click(Named<RadioButton>(ui, "MusicTab"));
        ui.Click(Named<Button>(ui, "AddSoundButton"));
        var first = await SpeakAsync(ui);
        ui.Type("Pohádka");
        var file = first.Prepared!.File;
        if (hasFirstTake)
        {
            ui.Click(Named<Button>(ui, "AgainButton"));
            await RecorderAsync(ui);
            ui.Click(Named<Button>(ui, "RecordButton"));
            await ui.WaitUntil(() => ui.Microphone.IsOn, "records");
            ui.Microphone.IsStuck = true;
            Assert.Same(first, (await EditorAsync(ui)).Behind);
        }
        var made = new TaskCompletionSource();
        ui.SoundTools.Encoding = made.Task;
        ui.Click(Named<Button>(ui, "UploadButton"));
        await ui.WaitUntil(() => ui.ShowsText("Připravuji zvuk…"), "makes the MP3");

        ui.Click(Named<Button>(ui, "CancelButton"));
        await ui.WaitUntil(() => ui.Dialog is not null, "asks");
        made.SetResult();
        await Task.Delay(200);
        await ui.SettleAsync();
        Assert.NotNull(ui.Dialog);
        Assert.True(ui.Host.Pen.IsIdle); // nothing is sent yet
        ui.ConfirmDialog(confirm: throwsAway);

        if (!throwsAway)
        {
            await ui.WaitUntil(() => Sounds(ui).Music.Any(m => m is { Title: "Pohádka", IsBusy: false }), "goes on");
            await ui.WaitUntil(() => WorkFiles(ui).Length == 0, "nothing left behind");
            return;
        }
        await ui.WaitUntil(() => ui.Host.MainViewModel.Overlay.Panel == (hasFirstTake ? first : null), "thrown away");
        await ui.WaitUntil(() => WorkFiles(ui).Length == (hasFirstTake ? 1 : 0), "only the first take is left");
        Assert.Equal(hasFirstTake, File.Exists(file));
        Assert.Equal(songs, Sounds(ui).Music.Count);
    }

    /// <summary>Another sound has got to the sticker, so the user has to choose a place, and records again before that.</summary>
    [AvaloniaFact]
    public async Task RecordingAgain_WithoutAPlace_DoesNotChooseTheSongs()
    {
        await using var ui = await StartAsync(nameof(RecordingAgain_WithoutAPlace_DoesNotChooseTheSongs));
        var transfers = ui.Host.MainViewModel.Transfers;
        ui.Writer.Failing["Rec/Rec304.wav"] = new IOException("The device is not ready.");
        ui.Click(Sticker(ui, 304));
        await SpeakAsync(ui);
        ui.Type("Napoprvé");
        ui.PressKey(Key.Enter, PhysicalKey.Enter);
        await ui.WaitUntil(() => transfers.HasFailure && !ui.Host.MainViewModel.Overlay.IsOpen, "failed");
        ui.Writer.Failing.Clear();
        Item(ui, 304).OpenCommand.Execute(null);
        var first = await SpeakAsync(ui);
        ui.Click(ui.ButtonWithText("Zkusit znovu"));
        await ui.WaitUntil(() => Item(ui, 304) is { Title: "Napoprvé", IsBusy: false } && first.Target is null, "the place is taken");

        ui.Click(Named<Button>(ui, "AgainButton"));
        var second = await SpeakAsync(ui);
        await ui.SettleAsync();

        Assert.NotSame(first, second);
        Assert.Null(second.Target);
        Assert.Equal("Vyberte, kam se má zvuk uložit.", second.Problem);
        Assert.False(Named<Button>(ui, "UploadButton").IsEffectivelyEnabled);
    }

    /// <summary>A sticker of another set is known only from the pen, and the cable has come loose.</summary>
    [AvaloniaFact]
    public async Task RecordingAgain_WithoutThePen_KeepsAStickerOfAnotherSet()
    {
        await using var ui = await StartAsync(nameof(RecordingAgain_WithoutThePen_KeepsAStickerOfAnotherSet), connect: false);
        var pen = PenWithSounds(ui).WithFile("Rec/Rec210.wav", Old);
        await ui.ConnectAsync(pen);
        ui.Show(AppPage.Sounds);
        await ui.WaitUntil(() => Sounds(ui).CanReadPen, "sounds read");
        Item(ui, 210).OpenCommand.Execute(null);
        await ui.WaitUntil(() => ui.Visible<SoundDetailView>().Any(), "detail open");
        ui.Click(Named<Button>(ui, "ReplaceButton"));
        Assert.Equal(210, (await SpeakAsync(ui)).Target?.Number);
        await ui.DisconnectAsync(pen);
        await ui.WaitUntil(() => !Sounds(ui).HasPen, "no pen");

        ui.Click(Named<Button>(ui, "AgainButton"));
        var second = await SpeakAsync(ui);
        Assert.Equal(210, second.Target?.Number);
        await ui.ConnectAsync(pen);
        await ui.WaitUntil(() => Sounds(ui).HasPen, "it is back");
        await ui.SettleAsync();
        Assert.Equal(210, second.Target?.Number);
    }

    [AvaloniaFact]
    public async Task WhileASongIsBeingMade_ItsNameAndPlaceCannotBeChanged()
    {
        await using var ui = await StartAsync(nameof(WhileASongIsBeingMade_ItsNameAndPlaceCannotBeChanged));
        ui.Click(Named<RadioButton>(ui, "MusicTab"));
        ui.Click(Named<Button>(ui, "AddSoundButton"));
        await SpeakAsync(ui);
        ui.Type("Skákal pes");
        var made = new TaskCompletionSource();
        ui.SoundTools.Encoding = made.Task;

        ui.PressKey(Key.Enter, PhysicalKey.Enter);
        await ui.WaitUntil(() => ui.ShowsText("Připravuji zvuk…"), "makes the MP3");
        Assert.False(Named<TextBox>(ui, "TitleBox").IsEffectivelyEnabled);
        Assert.False(Named<ComboBox>(ui, "TargetPicker").IsEffectivelyEnabled);
        Assert.False(Named<Button>(ui, "UploadButton").IsEffectivelyEnabled);
        ui.SoundTools.FailsToEncode = true;
        made.SetException(new Services.SoundException("full disk"));
        await ui.WaitUntil(() => Named<TextBox>(ui, "TitleBox").IsEffectivelyEnabled, "it was not possible");

        ui.SoundTools.FailsToEncode = false;
        ui.SoundTools.Encoding = Task.CompletedTask;
        ui.Click(Named<Button>(ui, "UploadButton"));
        await ui.WaitUntil(() => Sounds(ui).Music.Any(m => m.Title == "Skákal pes"), "among the songs");
    }

    [AvaloniaFact]
    public async Task ACableThatComesLoose_WhileASoundIsBeingSent_KeepsTheRecording()
    {
        await using var ui = await StartAsync(nameof(ACableThatComesLoose_WhileASoundIsBeingSent_KeepsTheRecording), connect: false);
        // Stickers of another set are known only as long as they have a sound.
        var pen = PenWithSounds(ui).WithFile("Rec/Rec210.wav", FakeSoundTools.Tone(TimeSpan.FromSeconds(2), 0.1));
        await ui.ConnectAsync(pen);
        await ui.WaitUntil(() => Sounds(ui).CanReadPen, "sounds read");
        Item(ui, 210).OpenCommand.Execute(null);
        await ui.WaitUntil(() => ui.Visible<SoundDetailView>().Any(), "detail open");
        ui.Click(Named<Button>(ui, "ReplaceButton"));
        var editor = await SpeakAsync(ui);
        ui.SoundTools.TimeToStop = TimeSpan.FromMilliseconds(400);
        ui.Click(Named<Button>(ui, "PlayButton"));
        await ui.WaitUntil(() => ui.SoundTools.Playing is not null, "plays");

        ui.Click(Named<Button>(ui, "UploadButton"));
        await ui.DisconnectAsync(pen);
        await ui.WaitUntil(() => !Sounds(ui).HasPen && ui.SoundTools.Playing is null, "no pen");
        await ui.SettleAsync();

        Assert.Same(editor, ui.Host.MainViewModel.Overlay.Panel);
        Assert.True(File.Exists(editor.Prepared!.File));
        Assert.StartsWith("Tužka se odpojila.", editor.Problem);

        await ui.ConnectAsync(pen);
        await ui.WaitUntil(() => editor is { Target.Number: 210, HasProblem: false }, "the same place again");
        ui.Click(Named<Button>(ui, "UploadButton"));
        await ui.WaitUntil(() => ui.Host.MainViewModel.Transfers.Message?.StartsWith("Nahráno: REC210", StringComparison.Ordinal) == true, "sent");
    }

    [AvaloniaFact]
    public async Task AStickerThatIsTakenMeanwhile_IsNotAPlaceAnyMore_AndThePanelSaysSo()
    {
        await using var ui = await StartAsync(nameof(AStickerThatIsTakenMeanwhile_IsNotAPlaceAnyMore_AndThePanelSaysSo));
        var transfers = ui.Host.MainViewModel.Transfers;
        ui.Writer.Failing["Rec/Rec304.wav"] = new IOException("The device is not ready.");
        await RecordAsync(ui, 304, "Napoprvé");
        await ui.WaitUntil(() => transfers.HasFailure, "failed");
        ui.Writer.Failing.Clear();
        ui.Click(Sticker(ui, 304));
        var editor = await SpeakAsync(ui);
        Assert.Equal(304, editor.Target!.Number);

        ui.Click(ui.ButtonWithText("Zkusit znovu"));
        await ui.WaitUntil(() => Item(ui, 304) is { Title: "Napoprvé", IsBusy: false }, "the first one is there");

        Assert.Null(editor.Target);
        Assert.Equal("Vyberte, kam se má zvuk uložit.", Named<TextBlock>(ui, "ProblemText").Text);
        Assert.False(Named<Button>(ui, "UploadButton").IsEffectivelyEnabled);
        editor.Target = editor.Targets.Single(t => t.Number == 304); // instead of the other one after all
        Assert.True(Named<Button>(ui, "UploadButton").IsEffectivelyEnabled);
    }

    [AvaloniaFact]
    public async Task ARecordingThatCannotBePrepared_IsNotLost()
    {
        await using var ui = await StartAsync(nameof(ARecordingThatCannotBePrepared_IsNotLost));
        ui.Microphone.WritesNonsense = true;
        ui.Click(Sticker(ui, 304));
        var editor = await SpeakAsync(ui);
        Assert.StartsWith("Nahrávku se nepodařilo zpracovat, ale neztratila se.", Named<TextBlock>(ui, "ProblemText").Text);
        Assert.False(Named<Button>(ui, "UploadButton").IsEffectivelyEnabled);
        ui.Screenshot("not-prepared");

        ui.Click(Named<Button>(ui, "PrepareAgainButton"));
        await ui.WaitUntil(() => editor is { IsPreparing: false, IsUnreadable: true }, "still not possible");
        File.WriteAllBytes(editor.Source, FakeSoundTools.Tone(TimeSpan.FromSeconds(3), 0.1)); // there is room on the disk now
        ui.Click(Named<Button>(ui, "PrepareAgainButton"));

        await ui.WaitUntil(() => editor.Prepared is not null, "prepared");
        Assert.False(editor.HasProblem);
        ui.Click(Named<Button>(ui, "UploadButton"));
        await ui.WaitUntil(() => Item(ui, 304) is { HasSound: true, IsBusy: false }, "on the sticker");
    }

    [AvaloniaFact]
    public async Task ASoundWithoutItsOwnPlace_GetsAFreeOne_WhenThePenIsBack()
    {
        await using var ui = await UiSession.StartAsync(nameof(ASoundWithoutItsOwnPlace_GetsAFreeOne_WhenThePenIsBack));
        var pen = PenWithSounds(ui);
        await ui.ConnectAsync(pen);
        ui.Show(AppPage.Sounds);
        await ui.WaitUntil(() => Sounds(ui).CanReadPen, "sounds read");
        ui.Click(Named<Button>(ui, "AddSoundButton"));
        await RecorderAsync(ui);

        await ui.DisconnectAsync(pen);
        await ui.WaitUntil(() => !Sounds(ui).HasPen, "no pen");
        var editor = await SpeakAsync(ui);
        Assert.Equal("REC301 · volná", Named<ComboBox>(ui, "TargetPicker").SelectedItem!.ToString()); // who knows
        ui.Host.MainViewModel.Language.Selected = Localization.Loc.Find("en")!;
        Assert.Equal("REC301 · free", Named<ComboBox>(ui, "TargetPicker").SelectedItem!.ToString());
        ui.Host.MainViewModel.Language.Selected = Localization.Loc.Find("cs")!;
        await ui.ConnectAsync(pen);

        await ui.WaitUntil(() => editor.Target?.Number == 303, "the first free one");
        Assert.False(editor.HasNotice);
    }

    [AvaloniaFact]
    public async Task WithoutThePen_AFileCanBeChosenToo()
    {
        await using var ui = await UiSession.StartAsync(nameof(WithoutThePen_AFileCanBeChosenToo));
        var pen = PenWithSounds(ui);
        await ui.ConnectAsync(pen);
        ui.Show(AppPage.Sounds);
        await ui.WaitUntil(() => Sounds(ui).CanReadPen, "sounds read");
        ui.Click(Sticker(ui, 304));
        await RecorderAsync(ui);
        await ui.DisconnectAsync(pen);
        await ui.WaitUntil(() => !Sounds(ui).HasPen, "no pen");
        ui.Shell.FilesToPick = [Source(ui, "Lednice.m4a")];

        ui.Click(Named<Button>(ui, "PickButton"));

        Assert.Equal(("Lednice", 304), ((await EditorAsync(ui)).Title, ((SoundEditorViewModel)ui.Host.MainViewModel.Overlay.Panel!).Target!.Number));
        Assert.StartsWith("Tužka se odpojila.", Named<TextBlock>(ui, "ProblemText").Text);
    }

    [AvaloniaFact]
    public async Task ThePageBehindAPanel_CannotReplaceIt()
    {
        await using var ui = await StartAsync(nameof(ThePageBehindAPanel_CannotReplaceIt));
        ui.Click(Sticker(ui, 304));
        var editor = await SpeakAsync(ui);
        ui.Shell.FilesToPick = [Source(ui, "Lednice.m4a")];

        // A screen reader can press a button that is under the panel.
        Sounds(ui).AddCommand.Execute(null);
        Sounds(ui).AddFileCommand.Execute(null);
        Item(ui, 303).OpenCommand.Execute(null);
        Item(ui, 301).OpenCommand.Execute(null);
        Sounds(ui).Add(ui.Shell.FilesToPick);
        await ui.SettleAsync();

        Assert.Same(editor, ui.Host.MainViewModel.Overlay.Panel);
        Assert.Single(WorkFiles(ui));
    }

    [AvaloniaFact]
    public async Task AWaitingSound_SaysSoInTheNewLanguage()
    {
        await using var ui = await StartAsync(nameof(AWaitingSound_SaysSoInTheNewLanguage));
        ui.Writer.Delayed["Rec/Rec304.wav"] = new TaskCompletionSource().Task;
        await RecordAsync(ui, 304, "Babička");
        await RecordAsync(ui, 305, "Děda");
        await ui.WaitUntil(() => Item(ui, 305).BusyText == "Ve frontě", "waits");

        ui.Host.MainViewModel.Language.Selected = Localization.Loc.Find("en")!;

        Assert.Equal("Queued", Item(ui, 305).BusyText);
        Assert.NotEqual("Queued", Item(ui, 304).BusyText);
    }

    [AvaloniaFact]
    public async Task ClosingTheRecorder_TurnsTheMicrophoneOff()
    {
        await using var ui = await StartAsync(nameof(ClosingTheRecorder_TurnsTheMicrophoneOff));
        ui.Click(Named<Button>(ui, "AddSoundButton"));
        await RecorderAsync(ui);
        ui.PressKey(Key.Escape, PhysicalKey.Escape); // nothing is recorded yet, so there is nothing to ask about
        Assert.False(ui.Host.MainViewModel.Overlay.IsOpen);

        ui.Click(Named<Button>(ui, "AddSoundButton"));
        await RecorderAsync(ui);
        ui.Click(Named<Button>(ui, "RecordButton"));
        await ui.WaitUntil(() => ui.Microphone.IsOn, "records");
        ui.PressKey(Key.Escape, PhysicalKey.Escape);
        await ui.WaitUntil(() => ui.Dialog is not null, "asks first");
        ui.ConfirmDialog(confirm: true);

        await ui.WaitUntil(() => !ui.Host.MainViewModel.Overlay.IsOpen, "closed");
        Assert.False(ui.Microphone.IsOn);
        Assert.Empty(WorkFiles(ui));
    }

    [AvaloniaFact]
    public async Task ARecording_IsNotThrownAwayByMistake()
    {
        await using var ui = await StartAsync(nameof(ARecording_IsNotThrownAwayByMistake));
        var overlay = ui.Host.MainViewModel.Overlay;
        ui.Click(Sticker(ui, 304));
        await RecorderAsync(ui);
        ui.Click(Named<Button>(ui, "RecordButton"));
        await ui.WaitUntil(() => ui.Microphone.IsOn, "records");

        // Esc while it is recording: still records after "Cancel".
        ui.PressKey(Key.Escape, PhysicalKey.Escape);
        await ui.WaitUntil(() => ui.Dialog is not null, "asks first");
        ui.Screenshot("asks");
        ui.PressKey(Key.Escape, PhysicalKey.Escape);
        await ui.WaitUntil(() => ui.Dialog is null, "stays");
        Assert.True(ui.Microphone.IsOn);

        // "About" of the menu bar must not take the place of the panel.
        ui.Host.MainViewModel.AboutCommand.Execute(null);
        Assert.IsType<SoundRecorderViewModel>(overlay.Panel);

        ui.Click(Named<Button>(ui, "RecordButton"));
        var editor = await EditorAsync(ui);
        ui.Click(Named<Button>(ui, "CancelButton"));
        await ui.WaitUntil(() => ui.Dialog is not null, "asks also when it is done");
        ui.ConfirmDialog(confirm: false);
        await ui.WaitUntil(() => ui.Dialog is null, "stays");
        Assert.Same(editor, overlay.Panel);
        Assert.Single(WorkFiles(ui));

        ui.PressKey(Key.Escape, PhysicalKey.Escape);
        await ui.WaitUntil(() => ui.Dialog is not null, "asks again");
        ui.ConfirmDialog(confirm: true);
        await ui.WaitUntil(() => !overlay.IsOpen && WorkFiles(ui).Length == 0, "thrown away");
    }

    [AvaloniaFact]
    public async Task ClosingTheWindow_WithARecording_AsksFirst()
    {
        await using var ui = await StartAsync(nameof(ClosingTheWindow_WithARecording_AsksFirst));
        ui.Writer.Failing["Rec/Rec303.wav"] = new IOException("The device is not ready.");
        await RecordAsync(ui, 303, "Babička");
        await ui.WaitUntil(() => ui.Host.MainViewModel.Transfers.HasFailure, "waits for another attempt");
        Assert.False(ui.CloseWindow());
        await ui.WaitUntil(() => ui.Dialog is not null, "asks");
        Assert.True(ui.ShowsText("Nová nahrávka ještě není v tužce a ztratí se."));
        ui.ConfirmDialog(confirm: false);
        ui.Click(Named<Button>(ui, "DismissFailureButton"));
        await ui.WaitUntil(() => ui.Dialog is not null, "asks about the recording");
        ui.ConfirmDialog(confirm: true);
        await ui.WaitUntil(() => ui.Host.MainViewModel.Leaving.IsFree, "thrown away");

        ui.Click(Sticker(ui, 304));
        await RecorderAsync(ui);
        ui.Click(Named<Button>(ui, "RecordButton"));
        await ui.WaitUntil(() => ui.Microphone.IsOn, "records");
        Assert.False(ui.CloseWindow());
        await ui.WaitUntil(() => ui.Dialog is not null, "asks");
        var closed = false;
        ui.Window.Closed += (_, _) => closed = true;
        ui.ConfirmDialog(confirm: true);
        await ui.WaitUntil(() => closed, "closed");
        Assert.False(ui.Microphone.IsOn);
    }

    [AvaloniaFact]
    public async Task ALooseCable_DoesNotEndARecording()
    {
        await using var ui = await UiSession.StartAsync(nameof(ALooseCable_DoesNotEndARecording));
        var pen = PenWithSounds(ui);
        await ui.ConnectAsync(pen);
        ui.Show(AppPage.Sounds);
        await ui.WaitUntil(() => Sounds(ui).CanReadPen, "sounds read");
        ui.Click(Sticker(ui, 304));
        await RecorderAsync(ui);
        ui.Click(Named<Button>(ui, "RecordButton"));
        await ui.WaitUntil(() => ui.Microphone.IsOn, "records");

        await ui.DisconnectAsync(pen);
        await ui.WaitUntil(() => !Sounds(ui).HasPen, "no pen");
        Assert.True(ui.Microphone.IsOn);
        ui.Click(Named<Button>(ui, "RecordButton"));
        var editor = await EditorAsync(ui);
        Assert.StartsWith("Tužka se odpojila.", Named<TextBlock>(ui, "ProblemText").Text);
        Assert.False(Named<Button>(ui, "UploadButton").IsEffectivelyEnabled);
        ui.Screenshot("waits");

        // Meanwhile somebody has recorded on that sticker with the pen itself.
        pen.WithFile("Rec/Rec304.wav", Old);
        await ui.ConnectAsync(pen);
        await ui.WaitUntil(() => editor.HasNotice, "says what it would replace");
        Assert.Equal((304, false), (editor.Target!.Number, editor.HasProblem));
        Assert.Equal("REC304 · teď Bez názvu", Named<ComboBox>(ui, "TargetPicker").SelectedItem!.ToString());
        ui.Type("Babička");
        ui.Click(Named<Button>(ui, "UploadButton"));

        await ui.WaitUntil(() => Item(ui, 304) is { Title: "Babička", IsBusy: false }, "on the sticker");
        Assert.Single(ui.Host.Backups.List());
    }

    [AvaloniaFact]
    public async Task AMicrophoneThatStops_IsNoticed_AndWhatItHeardIsKept()
    {
        await using var ui = await StartAsync(nameof(AMicrophoneThatStops_IsNoticed_AndWhatItHeardIsKept));
        ui.Click(Sticker(ui, 304));
        await RecorderAsync(ui);
        ui.Click(Named<Button>(ui, "RecordButton"));
        await ui.WaitUntil(() => ui.Microphone.IsOn, "records");

        ui.Microphone.IsStuck = true;

        Assert.StartsWith("Mikrofon přestal nahrávat.", (await EditorAsync(ui)).Warning);
        Assert.False(ui.Microphone.IsOn);
        Assert.True(Named<TextBlock>(ui, "WarningText").IsEffectivelyVisible);
        ui.Screenshot("interrupted");
    }

    [AvaloniaFact]
    public async Task ASticker_StaysBusyUntilThePenIsReadAgain()
    {
        await using var ui = await StartAsync(nameof(ASticker_StaysBusyUntilThePenIsReadAgain));
        var item = Item(ui, 303);
        var seen = new List<string>();
        item.PropertyChanged += (_, _) =>
        {
            var state = item.IsBusy ? "busy" : item.IsFree ? "free" : "sound";
            if (seen.LastOrDefault() != state) seen.Add(state);
        };

        await RecordAsync(ui, 303, "Babička");
        await ui.WaitUntil(() => item is { Title: "Babička", IsBusy: false }, "on the sticker");

        // It must not look free for a moment: the next sound would be offered the same place.
        Assert.Equal(["busy", "sound"], seen);
    }

    [AvaloniaFact]
    public async Task ASoundWaitingForAnotherAttempt_KeepsItsSticker()
    {
        await using var ui = await StartAsync(nameof(ASoundWaitingForAnotherAttempt_KeepsItsSticker));
        ui.Writer.Failing["Rec/Rec303.wav"] = new IOException("The device is not ready.");
        await RecordAsync(ui, 303, "Babička");
        await ui.WaitUntil(() => ui.Host.MainViewModel.Transfers.HasFailure, "failed");

        ui.Shell.FilesToPick = [Source(ui, "Lednice.m4a")];
        ui.Click(Named<Button>(ui, "AddSoundButton"));
        await ChooseFileAsync(ui);

        Assert.Equal(304, (await EditorAsync(ui)).Target!.Number);
    }

    [AvaloniaFact]
    public async Task ABrokenEncoder_DoesNotStandInTheWayOfTheStickers()
    {
        await using var ui = await StartAsync(nameof(ABrokenEncoder_DoesNotStandInTheWayOfTheStickers));
        ui.SoundTools.FailsToEncode = true;
        ui.Click(Named<RadioButton>(ui, "MusicTab"));
        ui.Click(Named<Button>(ui, "AddSoundButton"));
        await RecorderAsync(ui);
        ui.Click(Named<Button>(ui, "RecordButton"));
        await ui.WaitUntil(() => ui.Microphone.IsOn, "records");
        ui.Click(Named<Button>(ui, "RecordButton"));
        var editor = await EditorAsync(ui);

        ui.Click(Named<Button>(ui, "UploadButton"));
        await ui.WaitUntil(() => editor.HasProblem, "says so");
        Assert.StartsWith("Soubor pro tužku se nepodařilo připravit.", editor.Problem);
        ui.Click(Named<Button>(ui, "UploadButton")); // it may work the next time
        await ui.WaitUntil(() => editor is { HasProblem: true, IsFinishing: false }, "failed again");

        editor.Target = editor.Targets.First(t => t.Number == 305);
        await ui.WaitUntil(() => Named<Button>(ui, "UploadButton").IsEffectivelyEnabled, "a sticker is fine");
        Assert.False(editor.HasProblem);
        ui.Click(Named<Button>(ui, "UploadButton"));
        await ui.WaitUntil(() => Item(ui, 305) is { HasSound: true, IsBusy: false }, "on the sticker");
    }

    [AvaloniaFact]
    public async Task QuickClicks_PlayOnlyTheLastSound()
    {
        await using var ui = await StartAsync(nameof(QuickClicks_PlayOnlyTheLastSound));
        ui.Click(WithClass(Sticker(ui, 301), "play"));
        await ui.WaitUntil(() => ui.SoundTools.Playing is not null, "plays");
        var silence = new TaskCompletionSource();
        ui.SoundTools.Silence = silence.Task;

        var (first, second) = (WithClass(Sticker(ui, 302), "play"), WithClass(Sticker(ui, 301), "play"));
        ui.Click(first);
        ui.Click(second); // before the first sound is silent
        silence.SetResult();
        await ui.WaitUntil(() => ui.SoundTools.Played.Count == 2, "the last one plays");
        await ui.SettleAsync();

        Assert.Equal(["Rec301.wav", "Rec301.wav"], ui.SoundTools.Played.Select(Path.GetFileName));
        Assert.Equal((true, false), (Item(ui, 301).IsPlaying, Item(ui, 302).IsPlaying));
    }

    [AvaloniaFact]
    public async Task FilesOfAnotherPenShelf_AreLeftAlone()
    {
        await using var first = await StartAsync(nameof(FilesOfAnotherPenShelf_AreLeftAlone), connect: false);
        Directory.CreateDirectory(first.Paths.SoundsDirectory);
        var (old, current) = (Path.Combine(first.Paths.SoundsDirectory, "old.wav"), Path.Combine(first.Paths.SoundsDirectory, "current.wav"));
        File.WriteAllText(old, "");
        File.WriteAllText(current, "");
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-8));

        await using var ui = await first.RestartAsync();

        Assert.Equal([current], WorkFiles(ui));
    }

    [AvaloniaFact]
    public async Task RecorderProblems_AreExplained_AndTheNextTryWorks()
    {
        await using var ui = await StartAsync(nameof(RecorderProblems_AreExplained_AndTheNextTryWorks));
        ui.Click(Sticker(ui, 304));
        await RecorderAsync(ui);
        var button = Named<Button>(ui, "RecordButton");
        string Problem() => Named<TextBlock>(ui, "ProblemText").Text!;

        ui.Microphone.IsAllowed = false;
        ui.Click(button);
        await ui.WaitUntil(() => ui.ShowsTextStartingWith("Aplikace nemá povolený mikrofon."), "not allowed");
        ui.Screenshot("denied");
        ui.Click(Named<Button>(ui, "SettingsButton"));
        Assert.True(ui.Microphone.SettingsOpened);

        ui.Microphone.IsAllowed = true;
        ui.Microphone.IsPluggedIn = false;
        ui.Click(button);
        await ui.WaitUntil(() => Problem().StartsWith("Nahrávání se nepodařilo spustit.", StringComparison.Ordinal), "no microphone");

        ui.Microphone.IsPluggedIn = true;
        foreach (var (length, loudness, text) in new[] { (0.2, 0.1, "To bylo moc krátké."), (3, 0.0, "Mikrofon nic neslyšel.") })
        {
            (ui.Microphone.Length, ui.Microphone.Loudness) = (TimeSpan.FromSeconds(length), loudness);
            ui.Click(button);
            await ui.WaitUntil(() => ui.Microphone.IsOn, "records");
            ui.Click(button);
            await ui.WaitUntil(() => Problem().StartsWith(text, StringComparison.Ordinal), text);
        }
        Assert.Empty(WorkFiles(ui));

        ui.Microphone.Loudness = 0.1;
        ui.Click(button);
        await ui.WaitUntil(() => ui.Microphone.IsOn, "records");
        ui.Click(button);
        await EditorAsync(ui);
    }

    [AvaloniaFact]
    public async Task AForgottenRecording_EndsByItself()
    {
        await using var ui = await StartAsync(nameof(AForgottenRecording_EndsByItself));
        ui.Click(Sticker(ui, 304));
        await RecorderAsync(ui);
        ui.Click(Named<Button>(ui, "RecordButton"));
        await ui.WaitUntil(() => ui.Microphone.IsOn, "records");

        ui.Microphone.Length = SoundRecorderViewModel.Longest;

        await EditorAsync(ui);
        Assert.False(ui.Microphone.IsOn);
        Assert.StartsWith("Nahrávání po 30 minutách samo skončilo.", Named<TextBlock>(ui, "WarningText").Text);
    }

    [AvaloniaFact]
    public async Task WithoutAMicrophoneAtAll_AFileIsAskedForRightAway()
    {
        await using var ui = await UiSession.StartAsync(nameof(WithoutAMicrophoneAtAll_AFileIsAskedForRightAway), microphone: false);
        await ui.ConnectAsync(PenWithSounds(ui));
        ui.Show(AppPage.Sounds);
        await ui.WaitUntil(() => Sounds(ui).CanReadPen, "sounds read");
        ui.Shell.FilesToPick = [Source(ui, "Lednice.m4a")];

        ui.Click(Sticker(ui, 304));

        Assert.Equal("Lednice", (await EditorAsync(ui)).Title);
    }

    [AvaloniaFact]
    public async Task DroppedFile_LandsOnTheStickerUnderTheMouse()
    {
        await using var ui = await StartAsync(nameof(DroppedFile_LandsOnTheStickerUnderTheMouse));
        var file = await ui.Window.StorageProvider.TryGetFileFromPathAsync(Source(ui, "Lednice.m4a"));
        Assert.NotNull(file);
        var data = new DataTransfer();
        data.Add(DataTransferItem.CreateFile(file));
        var row = Sticker(ui, 305);
        var over = row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), ui.Window)!.Value;

        ui.Window.DragDrop(over, RawDragEventType.DragEnter, data, DragDropEffects.Copy);
        ui.Window.DragDrop(over, RawDragEventType.DragOver, data, DragDropEffects.Copy);
        Assert.Contains("drop", row.Classes);
        ui.Screenshot("drop");
        ui.Window.DragDrop(over, RawDragEventType.Drop, data, DragDropEffects.Copy);

        var editor = await EditorAsync(ui);
        Assert.Equal(("Lednice", 305), (editor.Title, editor.Target!.Number));
        Assert.DoesNotContain("drop", row.Classes);
    }

    [AvaloniaFact]
    public async Task UsedSticker_IsReplacedOnlyWithAWarning_AndUndoBringsTheOldSoundBack()
    {
        await using var ui = await StartAsync(nameof(UsedSticker_IsReplacedOnlyWithAWarning_AndUndoBringsTheOldSoundBack));
        ui.Click(Sticker(ui, 301));
        await ui.WaitUntil(() => ui.Visible<SoundDetailView>().Any(), "detail open");
        ui.ReplaceText(Named<TextBox>(ui, "TitleBox"), "Babička");
        ui.Screenshot("detail");
        ui.Click(Named<Button>(ui, "SaveButton"));
        await ui.WaitUntil(() => Item(ui, 301) is { Title: "Babička", IsBusy: false, Sound.Title: "Babička" }, "name on the pen");
        ui.Click(Sticker(ui, 301));
        await ui.WaitUntil(() => ui.Visible<SoundDetailView>().Any(), "detail open again");
        ui.Shell.FilesToPick = [Source(ui, "Děda.m4a")];

        ui.Click(Named<Button>(ui, "ReplaceButton"));
        await ChooseFileAsync(ui);
        var editor = await EditorAsync(ui);
        Assert.Equal(301, editor.Target!.Number);
        Assert.True(ui.ShowsTextStartingWith("Na REC301 už je „Babička“."));
        ui.Screenshot("replaces");
        ui.Click(Named<Button>(ui, "UploadButton"));

        await ui.WaitUntil(() => Item(ui, 301) is { Title: "Děda", IsBusy: false }, "replaced");
        var backup = Assert.Single(ui.Host.Backups.List());
        Assert.Equal(("REC301 · Babička", BackupReason.Replaced), (backup.Title, backup.Reason));

        ui.Click(ui.ButtonWithText("Vrátit zpět"));
        await ui.WaitUntil(() => Item(ui, 301) is { Title: "Babička", IsBusy: false }, "old sound with its name");
        Assert.True(Contains(ui, "Rec/Rec301.wav", b => b.AsSpan(8, Old.Length - 8).SequenceEqual(Old.AsSpan(8))), "the same sound");
    }

    [AvaloniaFact]
    public async Task Name_TravelsWithThePen_AndEndsWithTheRecording()
    {
        await using var ui = await StartAsync(nameof(Name_TravelsWithThePen_AndEndsWithTheRecording));
        ui.Click(Sticker(ui, 302));
        await ui.WaitUntil(() => ui.Visible<SoundDetailView>().Any(), "detail open");
        Assert.False(Named<Button>(ui, "SaveButton").IsEffectivelyEnabled, "nothing to save yet");
        ui.ReplaceText(Named<TextBox>(ui, "TitleBox"), "Zrcadlo");
        ui.PressKey(Key.Enter, PhysicalKey.Enter);

        await ui.WaitUntil(() => ui.ShowsText("Název uložen: REC302 · Zrcadlo"), "saved");
        await ui.WaitUntil(() => Item(ui, 302) is { Sound.Title: "Zrcadlo", IsBusy: false }, "on the pen");
        Assert.False(ui.Host.MainViewModel.Overlay.IsOpen);
        Assert.Empty(ui.Host.Backups.List());
        Assert.False(File.Exists(ui.Paths.SoundNotesFile), "nothing about it is kept on this computer");
        ui.Screenshot("named");

        // The pen records something new for the same sticker while it is away.
        var pen = ui.Host.Pen.SelectedPen!.Root;
        File.WriteAllBytes(Path.Combine(pen, "Rec/Rec302.wav"), FakeSoundTools.Tone(TimeSpan.FromSeconds(2), 0.1));
        ui.Host.Pen.RefreshCommand.Execute(null);
        await ui.WaitUntil(() => Item(ui, 302) is { Title: "Bez názvu", HasSound: true }, "the old name is gone");
    }

    [AvaloniaFact]
    public async Task ANameThatIsNotSaved_IsForgotten()
    {
        await using var ui = await StartAsync(nameof(ANameThatIsNotSaved_IsForgotten));
        ui.Click(Sticker(ui, 302));
        await ui.WaitUntil(() => ui.Visible<SoundDetailView>().Any(), "detail open");
        ui.ReplaceText(Named<TextBox>(ui, "TitleBox"), "Zrcadlo");
        ui.PressKey(Key.Escape, PhysicalKey.Escape);
        await ui.WaitUntil(() => !ui.Host.MainViewModel.Overlay.IsOpen, "closed");
        Assert.Equal("Bez názvu", Item(ui, 302).Title);
    }

    [AvaloniaFact]
    public async Task ANameWaitsForTheQueue_AndCancelingItBringsTheOldOneBack()
    {
        await using var ui = await StartAsync(nameof(ANameWaitsForTheQueue_AndCancelingItBringsTheOldOneBack));
        await ui.WaitUntil(() => ui.CatalogBadge(Doprava) == "Není v tužce", "pen matched");
        ui.Server.HoldBooks = true;
        ui.Click(ui.ButtonWithText("Nahrát", ui.CatalogRow(Doprava)));
        ui.Show(AppPage.Sounds);
        ui.Click(Sticker(ui, 302));
        await ui.WaitUntil(() => ui.Visible<SoundDetailView>().Any(), "detail open");
        ui.ReplaceText(Named<TextBox>(ui, "TitleBox"), "Zrcadlo");
        ui.Click(Named<Button>(ui, "SaveButton"));
        await ui.WaitUntil(() => Item(ui, 302) is { Title: "Zrcadlo", BusyText: "Ve frontě" }, "waits with the new name");

        ui.Host.MainViewModel.Transfers.Queue.Single().CancelCommand.Execute(null);

        await ui.WaitUntil(() => Item(ui, 302) is { Title: "Bez názvu", IsBusy: false }, "old name");
        ui.Host.MainViewModel.Transfers.CancelCurrentCommand.Execute(null);
        await ui.WaitUntil(() => !ui.Host.MainViewModel.Transfers.HasActive, "queue empty");
        Assert.Null(Item(ui, 302).Sound!.Title);
    }

    [AvaloniaFact]
    public async Task NameOfASong_StaysOnThisComputer()
    {
        await using var ui = await StartAsync(nameof(NameOfASong_StaysOnThisComputer));
        ui.Click(Named<RadioButton>(ui, "MusicTab"));
        ui.Click(Row(ui, i => i.Title == "pisnicka"));
        await ui.WaitUntil(() => ui.Visible<SoundDetailView>().Any(), "detail open");
        ui.ReplaceText(Named<TextBox>(ui, "TitleBox"), "Skákal pes");
        ui.Click(Named<Button>(ui, "SaveButton"));

        await ui.WaitUntil(() => Sounds(ui).Music.Single().Title == "Skákal pes", "renamed");
        Assert.True(Contains(ui, "pisnicka.mp3", b => b.SequenceEqual(Bytes("song", 5_000))), "the file is not touched");
        Assert.True(File.Exists(ui.Paths.SoundNotesFile));
    }

    [AvaloniaFact]
    public async Task Deleting_AsksFirst_AndTheStickerIsFreeAgain()
    {
        await using var ui = await StartAsync(nameof(Deleting_AsksFirst_AndTheStickerIsFreeAgain));

        ui.Click(Sticker(ui, 302));
        await ui.WaitUntil(() => ui.Visible<SoundDetailView>().Any(), "detail open");
        ui.Click(Named<Button>(ui, "DeleteButton"));
        await ui.WaitUntil(() => ui.Dialog is not null, "asks first");
        ui.ConfirmDialog(confirm: false);
        await ui.WaitUntil(() => ui.Dialog is null, "dialog closed");
        Assert.True(Item(ui, 302).HasSound);
        Assert.True(ui.Visible<SoundDetailView>().Any(), "back at the sound");

        ui.Click(Named<Button>(ui, "DeleteButton"));
        await ui.WaitUntil(() => ui.Dialog is not null, "asks again");
        ui.ConfirmDialog(confirm: true);

        await ui.WaitUntil(() => Item(ui, 302).IsFree, "sticker is free");
        Assert.False(ui.Host.MainViewModel.Overlay.IsOpen);
        Assert.Single(ui.Host.Backups.List());
        await ui.OpenBackupsAsync();
        await ui.WaitUntil(() => ui.BackupRows().Count == 1, "in the backups");
        Assert.True(((BackupItemViewModel)ui.BackupRows()[0].DataContext!).IsSound);
        ui.Screenshot("backup");
    }

    [AvaloniaFact]
    public async Task Playing_CanBeStopped_AndEndsByItself()
    {
        await using var ui = await StartAsync(nameof(Playing_CanBeStopped_AndEndsByItself));
        var file = Path.Combine(ui.Host.Pen.SelectedPen!.Root, "Rec/Rec301.wav");

        ui.Click(WithClass(Sticker(ui, 301), "play"));
        await ui.WaitUntil(() => ui.SoundTools.Playing == file, "plays");
        Assert.True(Item(ui, 301).IsPlaying);
        Assert.False(ui.Host.MainViewModel.Overlay.IsOpen, "the button does not open the sticker");
        ui.Click(WithClass(Sticker(ui, 301), "play"));
        await ui.WaitUntil(() => ui.SoundTools.Playing is null, "stopped");
        Assert.False(Item(ui, 301).IsPlaying);

        ui.Click(WithClass(Sticker(ui, 301), "play"));
        await ui.WaitUntil(() => ui.SoundTools.Playing is not null, "plays again");
        ui.Click(WithClass(Sticker(ui, 302), "play")); // another one takes over
        await ui.WaitUntil(() => ui.SoundTools.Playing?.EndsWith("Rec302.wav", StringComparison.Ordinal) == true, "the other plays");
        Assert.Equal((false, true), (Item(ui, 301).IsPlaying, Item(ui, 302).IsPlaying));
        ui.SoundTools.EndOfSound();
        await ui.WaitUntil(() => !Item(ui, 302).IsPlaying, "ended");
    }

    [AvaloniaFact]
    public async Task ATransfer_StopsPlayingFromThePen_WhichCannotDoBoth()
    {
        await using var ui = await StartAsync(nameof(ATransfer_StopsPlayingFromThePen_WhichCannotDoBoth));
        await ui.WaitUntil(() => ui.CatalogBadge(Doprava) == "Není v tužce", "pen matched");
        ui.Show(AppPage.Sounds);
        await ui.WaitUntil(() => Sounds(ui).CanReadPen, "pen idle");
        ui.Click(WithClass(Sticker(ui, 301), "play"));
        await ui.WaitUntil(() => ui.SoundTools.Playing is not null, "plays");
        ui.Server.HoldBooks = true;

        ui.Click(ui.ButtonWithText("Nahrát", ui.CatalogRow(Doprava)));

        await ui.WaitUntil(() => ui.SoundTools.Playing is null, "quiet");
        await ui.WaitUntil(() => !Item(ui, 301).PlayCommand.CanExecute(null), "waits for the transfer");
        ui.Show(AppPage.Sounds);
        Assert.True(ui.ShowsText("Tužka teď pracuje. Přehrát zvuky půjde, jakmile skončí."), "and says why");
        ui.Host.MainViewModel.Transfers.CancelCurrentCommand.Execute(null);
        await ui.WaitUntil(() => Item(ui, 301).PlayCommand.CanExecute(null), "can be played again");
        Assert.True(ui.ShowsTextStartingWith("Klikněte na samolepku"));
    }

    [AvaloniaFact]
    public async Task AllBackups_AreDeletedAtOnce_AfterAWarningAboutOwnSounds()
    {
        await using var ui = await StartAsync(nameof(AllBackups_AreDeletedAtOnce_AfterAWarningAboutOwnSounds));
        var root = ui.Host.Pen.SelectedPen!.Root;
        foreach (var file in new[] { "neznama.bnl", "Rec/Rec301.wav", "Rec/Rec302.wav" })
            await ui.Host.Backups.CreateAsync(root, file, new BackupInfo(file, "ALBI", BackupReason.Deleted), null, CancellationToken.None);
        await ui.OpenBackupsAsync();
        await ui.WaitUntil(() => ui.BackupRows().Count == 3, "backups listed");
        ui.Screenshot("backups");

        ui.Click(Named<Button>(ui, "DeleteAllButton"));
        await ui.WaitUntil(() => ui.Dialog is not null, "asks first");
        Assert.True(ui.ShowsTextStartingWith("Trvale se smažou všechny zálohy z tohoto počítače. Počet záloh: 3, celková velikost: "));
        Assert.Contains("vaše vlastní zvuky (2)", ((ConfirmDialogViewModel)ui.Dialog!.DataContext!).Text);
        ui.Screenshot("asks");
        ui.PressKey(Key.Enter, PhysicalKey.Enter); // Enter alone is the safe answer
        await ui.WaitUntil(() => ui.Dialog is null, "dialog closed");
        Assert.Equal(3, ui.Host.Backups.List().Count);

        ui.Click(Named<Button>(ui, "DeleteAllButton"));
        await ui.WaitUntil(() => ui.Dialog is not null, "asks again");
        // One that appears meanwhile was not in the question.
        var later = await ui.Host.Backups.CreateAsync(root, "neznama.bnl", new BackupInfo("later", "ALBI", BackupReason.Deleted), null, CancellationToken.None);
        ui.ConfirmDialog(confirm: true);
        await ui.WaitUntil(() => ui.BackupRows().Count == 1, "deleted");
        Assert.Equal(later, Assert.Single(ui.Host.Backups.List()));
        Assert.Single(Directory.GetFiles(ui.Paths.BackupsDirectory, "*.bnl"));
    }

    [AvaloniaFact]
    public async Task AllBackups_CannotBeDeleted_WhileATransferMayNeedThem()
    {
        await using var ui = await StartAsync(nameof(AllBackups_CannotBeDeleted_WhileATransferMayNeedThem));
        await ui.WaitUntil(() => ui.CatalogBadge(Doprava) == "Není v tužce", "pen matched");
        await ui.Host.Backups.CreateAsync(ui.Host.Pen.SelectedPen!.Root, "neznama.bnl", new BackupInfo("x", "ALBI", BackupReason.Deleted), null, CancellationToken.None);
        ui.Server.HoldBooks = true;
        ui.Click(ui.ButtonWithText("Nahrát", ui.CatalogRow(Doprava)));
        await ui.WaitUntil(() => ui.Host.MainViewModel.Transfers.HasActive, "transfer runs");

        await ui.OpenBackupsAsync();
        await ui.WaitUntil(() => ui.BackupRows().Count == 1, "backup listed");
        Assert.False(Named<Button>(ui, "DeleteAllButton").IsEffectivelyEnabled);

        // One that nothing waits for can go, but not when it is to be restored.
        var row = ui.BackupRows().Single();
        Assert.True(WithClass(row, "icon").IsEffectivelyEnabled);
        ui.Click(ui.ButtonWithText("Obnovit", row));
        await ui.WaitUntil(() => !WithClass(row, "icon").IsEffectivelyEnabled, "needed");
        Assert.Equal("Tuhle zálohu teď potřebuje přenos do tužky.", ToolTip.GetTip(WithClass(row, "icon")));

        ui.Host.MainViewModel.Transfers.CancelCurrentCommand.Execute(null);
        await ui.WaitUntil(() => Named<Button>(ui, "DeleteAllButton").IsEffectivelyEnabled, "possible again");
        Assert.True(WithClass(row, "icon").IsEffectivelyEnabled);
    }

    [AvaloniaFact]
    public async Task LongQueue_ScrollsWithoutCoveringItsButtons()
    {
        await using var ui = await UiSession.StartAsync(nameof(LongQueue_ScrollsWithoutCoveringItsButtons));
        var pen = PenWithSounds(ui);
        for (var i = 303; i < 311; i++) pen.WithFile($"Rec/Rec{i}.wav", FakeSoundTools.Tone(TimeSpan.FromSeconds(1), 0.1));
        await ui.ConnectAsync(pen);
        await ui.WaitUntil(() => ui.CatalogBadge(Doprava) == "Není v tužce", "pen matched");
        ui.Server.HoldBooks = true;
        ui.Click(ui.ButtonWithText("Nahrát", ui.CatalogRow(Doprava)));
        ui.Show(AppPage.Sounds);
        for (var i = 301; i < 311; i++)
        {
            Item(ui, i).DeleteCommand.Execute(null);
            await ui.WaitUntil(() => ui.Dialog is not null, "asks first");
            ui.ConfirmDialog(confirm: true);
            await ui.WaitUntil(() => ui.Dialog is null, "confirmed");
        }
        ui.Host.MainViewModel.Transfers.IsQueueOpen = true;
        await ui.SettleAsync();

        var list = Named<ScrollViewer>(ui, "QueueList");
        var bar = list.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ScrollBar>()
            .Single(b => b.Orientation == Avalonia.Layout.Orientation.Vertical);
        ui.Hover(bar); // it gets wider under the mouse
        await ui.SettleAsync();
        ui.Screenshot("queue");
        Rect Place(Control c) => new(c.TranslatePoint(default, ui.Window)!.Value, c.Bounds.Size);
        var buttons = list.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("cancel")).ToList();
        Assert.Equal(10, buttons.Count);
        Assert.True(bar.IsEffectivelyVisible);
        Assert.All(buttons, b => Assert.True(Place(b).Right <= Place(bar).Left, $"{Place(b)} under {Place(bar)}"));

        // It still scrolls, by dragging and by a click below the thumb.
        ui.Click(bar);
        list.Offset = new Vector(0, 1000);
        await ui.SettleAsync();
        Assert.True(list.Offset.Y > 0);
        ui.Host.MainViewModel.Transfers.CancelAllCommand.Execute(null);
        await ui.WaitUntil(() => !ui.Host.MainViewModel.Transfers.HasActive, "queue empty");
    }

    [AvaloniaFact]
    public async Task WithoutTheMediaFunctionsOfWindows_ItSaysWhatToInstall()
    {
        await using var ui = await StartAsync(nameof(WithoutTheMediaFunctionsOfWindows_ItSaysWhatToInstall));
        ui.SoundTools.HasMedia = ui.SoundTools.CanEncodeMp3 = false;
        ui.Shell.FilesToPick = [Source(ui, "Lednice.m4a")];
        Sounds(ui).AddFileCommand.Execute(null);
        var editor = await EditorAsync(ui);
        Assert.Contains("Media Feature Pack", editor.Problem);
        ui.SoundTools.HasMedia = true;
        Assert.DoesNotContain("Media Feature Pack", editor.Problem ?? "");

        // A recording can go on a sticker without them, but not among the songs; the other program would be of no use here.
        ui.SoundTools.HasMedia = false;
        ui.Host.MainViewModel.Overlay.ClosePanel();
        ui.Click(Sticker(ui, 304));
        editor = await SpeakAsync(ui);
        Assert.False(editor.HasProblem);
        editor.Target = editor.Targets[0];
        Assert.Contains("Media Feature Pack", editor.Problem);
    }

    [AvaloniaTheory]
    [InlineData("SaveButton")]
    [InlineData("DeleteButton")]
    public async Task ChangingASound_WaitsUntilItIsSilent(string button)
    {
        await using var ui = await StartAsync($"{nameof(ChangingASound_WaitsUntilItIsSilent)}-{button}");
        Sounds(ui).Stickers[0].OpenCommand.Execute(null);
        await ui.WaitUntil(() => ui.Visible<SoundDetailView>().Any(), "detail open");
        ui.SoundTools.TimeToStop = TimeSpan.FromMilliseconds(400); // it holds the file on the pen until then
        ui.Click(Named<Button>(ui, "PlayButton"));
        await ui.WaitUntil(() => ui.SoundTools.Playing is not null, "plays");
        var file = ui.SoundTools.Playing!;
        var before = File.Exists(file) ? File.ReadAllBytes(file) : null;
        ui.ReplaceText(Named<TextBox>(ui, "TitleBox"), "Nový název");

        ui.Click(Named<Button>(ui, button));
        if (button == "DeleteButton")
        {
            await ui.WaitUntil(() => ui.Dialog is not null, "asks first");
            ui.ConfirmDialog(confirm: true);
        }

        Assert.NotNull(before);
        await ui.WaitUntil(() =>
        {
            var playing = ui.SoundTools.Playing is not null; // asked first: it may end in the meantime
            var changed = !File.Exists(file) || !ui.Host.Pen.IsIdle || !File.ReadAllBytes(file).SequenceEqual(before);
            Assert.False(playing && changed, "changed while the sound still plays");
            return changed && ui.Host.Pen.IsIdle;
        }, "changed");
        Assert.True(ui.SoundTools.WasSilenced);
    }

    [AvaloniaFact]
    public async Task Ejecting_StopsTheSoundFirst()
    {
        var ejector = new FakeEjector();
        await using var ui = await UiSession.StartAsync(nameof(Ejecting_StopsTheSoundFirst), ejector: ejector);
        await ui.ConnectAsync(PenWithSounds(ui));
        ui.Show(AppPage.Sounds);
        await ui.WaitUntil(() => Sounds(ui).CanReadPen, "sounds read");
        ui.Click(WithClass(Sticker(ui, 301), "play"));
        await ui.WaitUntil(() => ui.SoundTools.Playing is not null, "plays");

        ui.Host.Pen.EjectCommand.Execute(null);

        await ui.WaitUntil(() => ui.SoundTools.Playing is null && !ui.Host.Pen.IsEjecting, "ejected quietly");
    }

    [AvaloniaFact]
    public async Task ClosingTheApp_WhileASoundPlays_IsQuickAndQuiet()
    {
        await using var ui = await StartAsync(nameof(ClosingTheApp_WhileASoundPlays_IsQuickAndQuiet));
        ui.Click(WithClass(Sticker(ui, 301), "play"));
        await ui.WaitUntil(() => ui.SoundTools.Playing is not null, "plays");

        Assert.True(ui.Host.Shutdown(TimeSpan.FromSeconds(5)), "nothing waits for the blocked UI thread");
        Assert.True(ui.SoundTools.WasSilenced);
    }

    [AvaloniaFact]
    public async Task Songs_KeepAnMp3AsItIs_AndConvertTheRest()
    {
        await using var ui = await StartAsync(nameof(Songs_KeepAnMp3AsItIs_AndConvertTheRest));
        ui.Click(Named<RadioButton>(ui, "MusicTab"));
        ui.Shell.FilesToPick = [Source(ui, "Skákal pes.mp3", "original mp3"), Source(ui, "Nahrávka.m4a")];

        ui.Click(Named<Button>(ui, "AddSoundButton"));
        await ChooseFileAsync(ui);
        var editor = await EditorAsync(ui);
        Assert.Equal((null, "MP3 v tužce", "0:04"), (editor.Target!.Number, editor.Target.Text, editor.Info));
        ui.Click(Named<Button>(ui, "UploadButton"));
        await ui.WaitUntil(() => ui.Host.MainViewModel.Overlay.Panel is SoundEditorViewModel e && e != editor, "second file");
        Assert.Contains("zesíleno", (await EditorAsync(ui)).Info);
        ui.Click(Named<Button>(ui, "UploadButton"));

        await ui.WaitUntil(() => Sounds(ui).Music.Count == 3, "both on the pen");
        Assert.True(Contains(ui, "Skakal_pes.mp3", b => b.SequenceEqual("original mp3"u8)));
        Assert.True(Contains(ui, "Nahravka.mp3", b => b.AsSpan().EndsWith(FakeSoundTools.EncodedMp3)));
        Assert.Equal(["Nahrávka", "Skákal pes", "pisnicka"], Sounds(ui).Music.Select(m => m.Title).Order(StringComparer.Ordinal));

        ui.Click(WithClass(Row(ui, i => i.Title == "Skákal pes"), "icon"));
        await ui.WaitUntil(() => ui.Dialog is not null, "asks first");
        ui.ConfirmDialog(confirm: true);
        await ui.WaitUntil(() => Sounds(ui).Music.Count == 2, "song deleted");
    }

    [AvaloniaFact]
    public async Task ASongIsHeardAsItIs_AndLosesOnlyItsTags()
    {
        await using var ui = await StartAsync(nameof(ASongIsHeardAsItIs_AndLosesOnlyItsTags));
        ui.Click(Named<RadioButton>(ui, "MusicTab"));
        byte[] sound = [0xFF, 0xFB, 1, 2, 3, 4, 5, 6, 7, 8, 9];
        var source = Source(ui, "Pes.mp3");
        File.WriteAllBytes(source, [.. "ID3"u8, 3, 0, 0, 0, 0, 0, 4, 9, 9, 9, 9, .. sound]);
        ui.Shell.FilesToPick = [source];
        ui.Click(Named<Button>(ui, "AddSoundButton"));
        await ChooseFileAsync(ui);
        var editor = await EditorAsync(ui);

        ui.Click(Named<Button>(ui, "PlayButton"));
        await ui.WaitUntil(() => ui.SoundTools.Playing == source, "the original plays");
        editor.Target = editor.Targets.First(t => t.Number == 305);
        ui.Click(Named<Button>(ui, "PlayButton"));
        await ui.WaitUntil(() => ui.SoundTools.Playing == editor.Prepared!.File, "for a sticker the louder one");
        editor.Target = editor.Targets[0];
        ui.Click(Named<Button>(ui, "UploadButton"));

        await ui.WaitUntil(() => Contains(ui, "Pes.mp3", b => b.SequenceEqual(sound)), "on the pen without the tag");
        Assert.True(File.Exists(source));
    }

    [AvaloniaFact]
    public async Task WithoutTheEncoder_ItSaysWhatStillWorks()
    {
        await using var ui = await StartAsync(nameof(WithoutTheEncoder_ItSaysWhatStillWorks));
        ui.SoundTools.CanEncodeMp3 = false;
        ui.Click(Named<RadioButton>(ui, "MusicTab"));
        ui.Shell.FilesToPick = [Source(ui, "Nahrávka.m4a")];

        ui.Click(Named<Button>(ui, "AddSoundButton"));
        await ChooseFileAsync(ui);
        var editor = await EditorAsync(ui);

        Assert.StartsWith("Na samolepku jde každý zvuk", Named<TextBlock>(ui, "ProblemText").Text);
        Assert.False(Named<Button>(ui, "UploadButton").IsEffectivelyEnabled);
        editor.Target = editor.Targets.First(t => t.Number == 303);
        await ui.WaitUntil(() => Named<Button>(ui, "UploadButton").IsEffectivelyEnabled, "a sticker is fine");
    }

    [AvaloniaFact]
    public async Task UnreadableFile_IsRefused_AndNothingStaysBehind()
    {
        await using var ui = await StartAsync(nameof(UnreadableFile_IsRefused_AndNothingStaysBehind));
        ui.Shell.FilesToPick = [Source(ui, "dopis.m4a", FakeSoundTools.Unreadable)];

        ui.Click(Sticker(ui, 303));
        await ChooseFileAsync(ui);
        await EditorAsync(ui);

        Assert.StartsWith("Tenhle soubor neumím přečíst.", Named<TextBlock>(ui, "ProblemText").Text);
        Assert.False(Named<Button>(ui, "UploadButton").IsEffectivelyEnabled);
        ui.PressKey(Key.Escape, PhysicalKey.Escape);
        await ui.WaitUntil(() => !ui.Host.MainViewModel.Overlay.IsOpen, "closed");
        Assert.Empty(WorkFiles(ui));
        Assert.True(Item(ui, 303).IsFree);
    }

    [AvaloniaFact]
    public async Task ClosingTheEditor_StopsThePreview_AndThrowsTheFileAway()
    {
        await using var ui = await StartAsync(nameof(ClosingTheEditor_StopsThePreview_AndThrowsTheFileAway));
        ui.Shell.FilesToPick = [Source(ui, "Lednice.m4a"), Source(ui, "Zrcadlo.m4a")];
        ui.Click(Named<Button>(ui, "AddSoundButton"));
        await ChooseFileAsync(ui);
        await EditorAsync(ui);
        ui.Click(Named<Button>(ui, "PlayButton"));
        await ui.WaitUntil(() => ui.SoundTools.Playing is not null && ui.ShowsText("Zastavit") | ui.HasButton("Zastavit"), "preview plays");

        ui.Click(Named<Button>(ui, "CancelButton"));

        await ui.WaitUntil(() => ui.SoundTools.Playing is null && WorkFiles(ui).Length == 0, "cleaned up");
        Assert.False(ui.Host.MainViewModel.Overlay.IsOpen, "the second file is not offered any more");
    }

    [AvaloniaFact]
    public async Task Keyboard_OpensAndDeletes()
    {
        await using var ui = await StartAsync(nameof(Keyboard_OpensAndDeletes));
        ui.FocusRow(Sticker(ui, 301));
        ui.PressKey(Key.Right, PhysicalKey.ArrowRight);
        await ui.WaitUntil(() => Sounds(ui).Selected?.Number == 302, "moved to the next sticker");

        ui.PressKey(Key.Enter, PhysicalKey.Enter);
        await ui.WaitUntil(() => ui.Visible<SoundDetailView>().Any(), "detail open");
        ui.PressKey(Key.Escape, PhysicalKey.Escape);
        await ui.WaitUntil(() => !ui.Host.MainViewModel.Overlay.IsOpen, "detail closed");
        Assert.Equal(Sticker(ui, 302), ui.Focused);

        ui.PressKey(Key.Delete, PhysicalKey.Delete);
        await ui.WaitUntil(() => ui.Dialog is not null, "asks first");
        ui.ConfirmDialog(confirm: true);
        await ui.WaitUntil(() => Item(ui, 302).IsFree, "deleted");
    }

    [AvaloniaTheory]
    [InlineData("cs")]
    [InlineData("en")]
    [InlineData("pl")]
    public async Task EveryControl_HasAName(string language)
    {
        await using var ui = await StartAsync($"{nameof(EveryControl_HasAName)}-{language}", language: language);
        AssertNamed(ui);
        ui.Click(Sticker(ui, 301));
        await ui.WaitUntil(() => ui.Visible<SoundDetailView>().Any(), "detail open");
        AssertNamed(ui);
        ui.Shell.FilesToPick = [Source(ui, "a.m4a")];
        ui.Click(Named<Button>(ui, "ReplaceButton"));
        await RecorderAsync(ui);
        AssertNamed(ui);
        ui.Screenshot("recorder");
        await ChooseFileAsync(ui);
        await EditorAsync(ui);
        AssertNamed(ui);
        ui.Screenshot("editor");

        static void AssertNamed(UiSession ui) => Assert.All(
            ui.Window.GetVisualDescendants().OfType<Control>().Where(c => c.IsEffectivelyVisible && c.TemplatedParent is null
                && c is Button or TextBox or ComboBox or ListBox or ListBoxItem or ProgressBar),
            c => Assert.True(ControlAutomationPeer.CreatePeerForElement(c).GetName() is { Length: > 1 } name
                && !name.StartsWith("PenShelf.", StringComparison.Ordinal), $"{c.GetType().Name} {c.Name} has no name"));
    }

    [AvaloniaFact]
    public async Task WithoutAPen_ItAsksForOne()
    {
        await using var ui = await StartAsync(nameof(WithoutAPen_ItAsksForOne), connect: false);
        Assert.True(ui.PanelShowsText<SoundsPanel>("Připojte Albi tužku k počítači"));
        Assert.False(Named<Button>(ui, "AddSoundButton").IsEffectivelyEnabled);

        var pen = PenWithSounds(ui);
        await ui.ConnectAsync(pen);
        await ui.WaitUntil(() => ui.ShowsText("Samolepky 2"), "sounds shown");
        ui.Click(Sticker(ui, 301));
        await ui.WaitUntil(() => ui.Visible<SoundDetailView>().Any(), "detail open");

        await ui.DisconnectAsync(pen);
        await ui.WaitUntil(() => !ui.Host.MainViewModel.Overlay.IsOpen, "the panel of its sound is gone");
        Assert.True(ui.PanelShowsText<SoundsPanel>("Připojte Albi tužku k počítači"));
    }

    [AvaloniaFact]
    public async Task WithoutTheTools_ThereIsNoSuchPage()
    {
        await using var ui = await UiSession.StartAsync(nameof(WithoutTheTools_ThereIsNoSuchPage), sounds: false);
        Assert.Null(ui.Host.Sounds);
        Assert.False(ui.Window.GetVisualDescendants().OfType<RadioButton>().Single(b => b.Name == "SoundsNav").IsVisible);
        Assert.False(ui.Host.MainViewModel.ShowSoundsCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public async Task AtDoubleSize_ThePanelsFit()
    {
        await using var ui = await StartAsync(nameof(AtDoubleSize_ThePanelsFit));
        ui.Host.MainViewModel.Zoom = 2.0;
        ui.Window.Height = ui.Window.MinHeight;
        await ui.SettleAsync();
        ui.Shell.FilesToPick = [Source(ui, "a.m4a")];

        // Whatever does not fit can be scrolled to.
        void AssertReachable(params string[] names)
        {
            foreach (var name in names)
            {
                var button = Named<Button>(ui, name);
                button.BringIntoView();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                var place = new Rect(button.Bounds.Size).TransformToAABB(button.TransformToVisual(ui.Window)!.Value);
                Assert.True(new Rect(ui.Window.ClientSize).Contains(place), $"{name} at {place}");
            }
        }

        Sounds(ui).Stickers[0].OpenCommand.Execute(null);
        await ui.WaitUntil(() => ui.Visible<SoundDetailView>().Any(), "detail open");
        await ui.SettleAsync();
        AssertReachable("DeleteButton", "ReplaceButton", "SaveButton");
        Named<Button>(ui, "DeleteButton").Command!.Execute(null);
        await ui.WaitUntil(() => ui.Dialog is not null, "asks first");
        await ui.SettleAsync();
        ui.Screenshot("zoom-question");
        AssertReachable("ConfirmButton", "CancelButton");
        ui.ConfirmDialog(confirm: false);
        await ui.WaitUntil(() => ui.Dialog is null, "answered");

        Named<Button>(ui, "ReplaceButton").Command!.Execute(null);
        await RecorderAsync(ui);
        await ui.SettleAsync();
        AssertReachable("PickButton", "RecordButton");
        Named<Button>(ui, "PickButton").Command!.Execute(null);
        await EditorAsync(ui);
        await ui.SettleAsync();
        ui.Screenshot("zoom");
        AssertReachable("UploadButton", "CancelButton", "PlayButton");
    }
}

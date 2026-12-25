using PenShelf.App.Diagnostics;
using Serilog.Events;
using Serilog.Formatting.Display;
using Serilog.Parsing;

namespace PenShelf.App.UnitTests;

public sealed class PrivateNamesTests
{
    [Theory]
    [InlineData("Could not find file '/Volumes/ALBI/Moje pisnicka.mp3'.", "Could not find file '(hidden).mp3'.")]
    [InlineData("A different file named 'Pro babicku.mp3' already exists on the pen.", "A different file named '(hidden).mp3' already exists on the pen.")]
    [InlineData("Babicka.mp3 was not written", "(hidden).mp3 was not written")]
    [InlineData("""Access to the path 'D:\Rodina\Anežka zpívá\první.M4A' is denied.""", "Access to the path '(hidden).M4A' is denied.")]
    [InlineData("No space left on device : '/Volumes/ALBI/Babicka.mp3.part'", "No space left on device : '(hidden).mp3.part'")]
    [InlineData("Pen '/Volumes/Anežka malá/' was disconnected.", "Pen '/Volumes/(hidden)/' was disconnected.")]
    [InlineData("Upload of Atlas on '/Volumes/Anezka' done", "Upload of Atlas on '/Volumes/(hidden)' done")]
    [InlineData("Upload of Atlas on '/Volumes/ALBI ANEZKA' failed (PenGone)", "Upload of Atlas on '/Volumes/(hidden)' failed (PenGone)")]
    [InlineData("Upload of Atlas on '/Volumes/ALBIna/' done", "Upload of Atlas on '/Volumes/(hidden)/' done")]
    [InlineData("Pens changed: '/Volumes/Anezka's pen 1' (renamed), '/Volumes/ALBI'", "Pens changed: '/Volumes/(hidden)' (renamed), '/Volumes/ALBI'")]
    [InlineData("Pens changed: '/run/media/jana/ANEZKA'", "Pens changed: '/run/media/(hidden)/(hidden)'")]
    [InlineData("Pens changed: '/media/jana/ALBI'", "Pens changed: '/media/(hidden)/ALBI'")]
    [InlineData("Could not find file '/Volumes/ALBI/Don't worry.mp3'.", "Could not find file '(hidden).mp3'.")]
    [InlineData("A different file named 'Rock 'n' Roll.mp3' already exists on the pen.", "A different file named '(hidden).mp3' already exists on the pen.")]
    [InlineData("Error: couldn't open /Users/jana/Don't worry.m4a (-43)", "Error: couldn't open (hidden).m4a (-43)")]
    [InlineData("""Could not find file 'D:\Rodina\Anežka zpívá\REC001.MP3'.""", "Could not find file '(hidden).MP3'.")]
    [InlineData("Could not find file '/Volumes/DIKTAFON/Anežka/Rec/REC001.wav'.", "Could not find file '(hidden).wav'.")]
    [InlineData("Could not find file '/Volumes/ANEZKA/Rec/Rec306.wav'.", "Could not find file '/Volumes/(hidden)/Rec/Rec306.wav'.")]
    public void NamesOfThePeople_AreHidden(string text, string expected) => Assert.Equal(expected, PrivateNames.Hide(text));

    [Theory]
    [InlineData("Could not find file '/Volumes/ALBI/Rec/Rec306.wav'.")]
    [InlineData("""Could not find file 'E:\Rec/Rec306.wav'.""")]
    [InlineData("Sound of Rec/Rec306.wav on '/Volumes/ALBI 1' done")]
    [InlineData("Sound of Rec/Rec306.wav on '/Volumes/ALBI 1/' failed (PenGone)")]
    [InlineData("Pens changed: '/Volumes/ALBI', '/Volumes/ALBI 1'")]
    [InlineData("Pens changed: 'E:\\' (renamed)")]
    [InlineData("Ejecting '/Volumes/ALBI' failed: Volume (pen) on disk4s1 failed to unmount: dissented by PID 312 (/usr/sbin/spindump)")]
    [InlineData("'/data/sounds/0123456789abcdef0123456789abcdef.wav' (/data/sounds/play-0123456789abcdef0123456789abcdef.wav)")]
    [InlineData("Downloaded atlas_sveta_1978.bnl (81234567 B) from https://www.albi.cz/atlas_sveta_1978.bnl")]
    [InlineData("   at PenShelf.Core.Sounds.WavFile.SetTitle(String path, String title)")]
    public void TheRest_StaysAsItIs(string text) => Assert.Equal(text, PrivateNames.Hide(text));

    /// <summary>The report is made of a log in which they are hidden already.</summary>
    [Theory]
    [InlineData("Could not find file '/Volumes/Anezka/Moje pisnicka.mp3'.")]
    [InlineData("Sound of babicka.mp3 on '/run/media/jana/ANEZKA' done")]
    public void HidingAgain_ChangesNothing(string text) => Assert.Equal(PrivateNames.Hide(text), PrivateNames.Hide(PrivateNames.Hide(text)));

    [Fact]
    public void TheLog_HidesThemInErrorsToo()
    {
        var error = new IOException("Access to '/Users/jana/Library/PenShelf/backups' is denied", new FileNotFoundException("Could not find file '/Users/jana/Anežka/pes.m4a'."));
        var entry = new LogEvent(DateTimeOffset.Now, LogEventLevel.Warning, error, new MessageTemplateParser().Parse("A sound could not be made"), []);
        using var log = new StringWriter();

        new PrivateNames.Formatter(new MessageTemplateTextFormatter(AppLog.OutputTemplate), "/Users/jana").Format(entry, log);

        Assert.Contains("A sound could not be made", log.ToString());
        Assert.Contains("FileNotFoundException: Could not find file '(hidden).m4a'.", log.ToString());
        Assert.Contains("Access to '%USERPROFILE%/Library/PenShelf/backups' is denied", log.ToString());
        Assert.DoesNotContain("Anežka", log.ToString());
        Assert.DoesNotContain("jana", log.ToString());
    }

    [Fact]
    public void TheReport_HidesThemInTheErrorOfACrash() =>
        Assert.DoesNotContain("babicka", ProblemReport.Build(new IOException("'/Volumes/ALBI/babicka.mp3' is gone"), [], DateTimeOffset.Now, "/Users/jana"));
}

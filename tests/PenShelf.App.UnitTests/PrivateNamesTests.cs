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
    [InlineData("Upload of Atlas on /Volumes/Anezka/ done", "Upload of Atlas on /Volumes/(hidden)/ done")]
    [InlineData("Pens changed: /run/media/jana/ANEZKA", "Pens changed: /run/media/(hidden)/(hidden)")]
    [InlineData("Pens changed: /media/jana/ALBI", "Pens changed: /media/(hidden)/ALBI")]
    public void NamesOfThePeople_AreHidden(string text, string expected) => Assert.Equal(expected, PrivateNames.Hide(text));

    [Theory]
    [InlineData("Could not find file '/Volumes/ALBI/Rec/Rec306.wav'.")]
    [InlineData("Sound of Rec/Rec306.wav on /Volumes/ALBI 1/ done")]
    [InlineData("Pens changed: /Volumes/ALBI, /Volumes/ALBI 1")]
    [InlineData("'/data/sounds/0123456789abcdef0123456789abcdef.wav' (/data/sounds/play-0123456789abcdef0123456789abcdef.wav)")]
    [InlineData("Downloaded atlas_sveta_1978.bnl (81234567 B) from https://www.albi.cz/atlas_sveta_1978.bnl")]
    [InlineData("   at PenShelf.Core.Sounds.WavFile.SetTitle(String path, String title)")]
    public void TheRest_StaysAsItIs(string text) => Assert.Equal(text, PrivateNames.Hide(text));

    [Fact]
    public void TheLog_HidesThemInErrorsToo()
    {
        var error = new IOException("Copy failed", new FileNotFoundException("Could not find file '/Users/jana/Anežka/pes.m4a'."));
        var entry = new LogEvent(DateTimeOffset.Now, LogEventLevel.Warning, error, new MessageTemplateParser().Parse("A sound could not be made"), []);
        using var log = new StringWriter();

        new PrivateNames.Formatter(new MessageTemplateTextFormatter(AppLog.OutputTemplate)).Format(entry, log);

        Assert.Contains("A sound could not be made", log.ToString());
        Assert.Contains("FileNotFoundException: Could not find file '(hidden).m4a'.", log.ToString());
        Assert.DoesNotContain("Anežka", log.ToString());
    }

    [Fact]
    public void TheReport_HidesThemInTheErrorOfACrash() =>
        Assert.DoesNotContain("babicka", ProblemReport.Build(new IOException("'/Volumes/ALBI/babicka.mp3' is gone"), [], DateTimeOffset.Now, "/Users/jana"));
}

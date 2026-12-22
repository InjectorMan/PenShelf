using PenShelf.App.Services;

namespace PenShelf.App.UiTests.Fakes;

/// <summary>A microphone that "hears" what the test says.</summary>
public sealed class FakeSoundRecorder : ISoundRecorder
{
    public bool IsAllowed { get; set; } = true;
    public bool IsPluggedIn { get; set; } = true;
    /// <summary>Length and loudness the next recording is going to have.</summary>
    public TimeSpan Length { get; set; } = TimeSpan.FromSeconds(3);
    public double Loudness { get; set; } = 0.1;

    /// <summary>The microphone is on.</summary>
    public bool IsOn { get; private set; }
    public int Recordings { get; private set; }
    public bool SettingsOpened { get; private set; }

    public Task<bool> RequestAccessAsync(CancellationToken ct) => Task.FromResult(IsAllowed);

    public IRecording Start(string wav)
    {
        if (!IsPluggedIn) throw new SoundException("no microphone");
        File.WriteAllBytes(wav, FakeSoundTools.Tone(Length, Loudness));
        IsOn = true;
        Recordings++;
        return new Recording(this);
    }

    public void OpenSettings() => SettingsOpened = true;

    private sealed class Recording(FakeSoundRecorder microphone) : IRecording
    {
        public TimeSpan Length => microphone.Length;
        public double Level => microphone.Loudness;
        public double Peak => microphone.Loudness;
        public void Stop() => microphone.IsOn = false;
    }
}

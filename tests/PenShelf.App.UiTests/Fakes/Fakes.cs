using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using PenShelf.App.Services;
using PenShelf.Core.Pen;
using PenShelf.Core.Transfers;

namespace PenShelf.App.UiTests.Fakes;

/// <summary>Serves the test catalogs, covers and book files; anything else is 404. No real network is used.</summary>
public sealed class FakeServer(params TestCatalog[] catalogs) : HttpMessageHandler
{
    public ConcurrentQueue<string> Requests { get; } = new();

    /// <summary>When set, book downloads never answer until they are cancelled, e.g. an upload running at exit.</summary>
    public bool HoldBooks { get; set; }

    /// <summary>Addresses that cannot be reached, as without the internet.</summary>
    public ConcurrentDictionary<string, bool> Unreachable { get; } = new();

    /// <summary>Addresses that answer only once their task completes, e.g. a slow catalog download.</summary>
    public ConcurrentDictionary<string, Task> Delayed { get; } = new();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var url = request.RequestUri!.ToString();
        Requests.Enqueue(url);
        if (HoldBooks && url.EndsWith(".bnl", StringComparison.Ordinal))
            await Task.Delay(Timeout.Infinite, ct);

        if (Delayed.TryGetValue(url, out var ready)) await ready.WaitAsync(ct);
        if (Unreachable.ContainsKey(url)) throw new HttpRequestException("No network");

        HttpResponseMessage response;
        if (catalogs.FirstOrDefault(c => c.Address == url) is { } catalog)
        {
            response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(catalog.Json, Encoding.UTF8, "application/json"),
            };
        }
        else if (catalogs.FirstOrDefault(c => c.Resources.ContainsKey(url)) is { } owner)
        {
            var resource = owner.Resources[url];
            var content = new ByteArrayContent(resource.Data);
            content.Headers.ContentType = new MediaTypeHeaderValue(resource.ContentType);
            content.Headers.ContentLength = resource.Data.Length;
            response = new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }
        else
        {
            response = new HttpResponseMessage(HttpStatusCode.NotFound);
        }
        response.RequestMessage = request;
        return response;
    }
}

/// <summary>A pen simulated by a folder; the drive list decides whether it is "connected".</summary>
public sealed class FakePen
{
    public FakePen(string root)
    {
        Directory.CreateDirectory(root);
        Root = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
    }

    public string Root { get; }
    public string DisplayName => $"{PenDetector.PenLabel} ({Root})";

    public FakePen WithFile(string name, byte[] data)
    {
        File.WriteAllBytes(Path.Combine(Root, name), data);
        return this;
    }

    public string PathOf(string name) => Path.Combine(Root, name);
}

/// <summary>Writes to the folder of a <see cref="FakePen"/>, and as slowly as the test wants.</summary>
public sealed class FakePenWriter : IPenFileWriter
{
    private readonly PenWriter _inner = new();

    /// <summary>Files that are written only once their task completes, by their name.</summary>
    public ConcurrentDictionary<string, Task> Delayed { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Files that cannot be written.</summary>
    public ConcurrentDictionary<string, Exception> Failing { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The pen does not answer until this completes, whatever the app does.</summary>
    public Task? Stuck { get; set; }
    public bool IsStuck { get; private set; }

    /// <summary>Asked before every write; it waits for the answer and fails with it.</summary>
    public Func<string, Task>? Hold { get; set; }

    /// <summary>A file is going to be written.</summary>
    public event Action<string>? Writing;

    /// <summary>The pen is unplugged in the moment when the old version has gone and the new one has no name yet.</summary>
    public bool LosesOld { get; set; }

    public async Task<WriteOutcome> WriteAsync(string penRoot, string sourcePath, string fileName, IProgress<long>? progress,
        Action? onVerifying, CancellationToken ct, Func<Task>? makeWay = null, long? reserve = PenWriter.SpaceReserve)
    {
        Writing?.Invoke(fileName);
        if (Stuck is { } answer)
        {
            IsStuck = true;
            await answer;
        }
        if (Hold is { } hold) await hold(fileName).WaitAsync(ct);
        if (LosesOld && reserve is null) throw new PenUnavailableException("unplugged");
        if (LosesOld && makeWay is { } way)
            makeWay = async () =>
            {
                await way();
                throw new PenUnavailableException("unplugged");
            };
        if (Delayed.TryGetValue(fileName, out var ready)) await ready.WaitAsync(ct);
        if (Failing.TryGetValue(fileName, out var error)) throw error;
        return await _inner.WriteAsync(penRoot, sourcePath, fileName, progress, onVerifying, ct, makeWay, reserve);
    }

    public Task NameSoundAsync(string penRoot, string path, string name, CancellationToken ct) => _inner.NameSoundAsync(penRoot, path, name, ct);
    public Task DeleteAsync(string penRoot, string fileName, CancellationToken ct) => _inner.DeleteAsync(penRoot, fileName, ct);
    public long? FreeSpace(string penRoot) => _inner.FreeSpace(penRoot);
}

/// <summary>Drive list the tests control: connecting and disconnecting pens without hardware.</summary>
public sealed class FakeDriveProvider : IDriveProvider
{
    private readonly List<FakePen> _pens = [];
    private readonly Lock _lock = new();

    /// <summary>Changes with every book, on every pen at once.</summary>
    public long FreeBytes { get; set; } = 16L << 30;

    public void Connect(FakePen pen)
    {
        lock (_lock) _pens.Add(pen);
    }

    public void Disconnect(FakePen pen)
    {
        lock (_lock) _pens.Remove(pen);
    }

    public IReadOnlyList<DriveSnapshot> GetDrives()
    {
        lock (_lock)
        {
            return _pens
                .Select(p => new DriveSnapshot(p.Root, PenDetector.PenLabel, DriveType.Removable, IsReady: true,
                    TotalBytes: 32L << 30, FreeBytes))
                .ToList();
        }
    }
}

/// <summary>Records the pages the app asked to open instead of starting a browser.</summary>
public sealed class RecordingUrlLauncher : IUrlLauncher
{
    public List<string> Opened { get; } = [];

    public Task<bool> OpenAsync(string url)
    {
        Opened.Add(url);
        return Task.FromResult(true);
    }
}

/// <summary>Records what was copied and which folders were opened instead of using the desktop.</summary>
public sealed class RecordingShell : IDesktopShell
{
    public List<string> Copied { get; } = [];
    public List<string> Folders { get; } = [];

    public Task CopyAsync(string text)
    {
        Copied.Add(text);
        return Task.CompletedTask;
    }

    public Task OpenFolderAsync(string path)
    {
        Folders.Add(path);
        return Task.CompletedTask;
    }

    /// <summary>What the user is going to choose in the file picker.</summary>
    public IReadOnlyList<string> FilesToPick { get; set; } = [];
    public int Picks { get; private set; }

    public Task<IReadOnlyList<string>> PickFilesAsync(string typeName, IReadOnlyList<string> extensions, bool several)
    {
        Picks++;
        return OpenPicker?.Task ?? Task.FromResult(FilesToPick);
    }

    /// <summary>The picker stays open until this gets an answer.</summary>
    public TaskCompletionSource<IReadOnlyList<string>>? OpenPicker { get; set; }
}

/// <summary>Offers a new version of the app without any network or installer.</summary>
public sealed class FakeUpdater : IAppUpdater
{
    public bool IsSupported { get; set; } = true;
    /// <summary>The version on offer; null when the app is up to date.</summary>
    public string? NewVersion { get; set; }
    public Exception? CheckError { get; set; }
    public bool IsInstalled { get; set; } = true;
    /// <summary>A check finishes only once this completes.</summary>
    public Task CheckReady { get; set; } = Task.CompletedTask;
    public int Checks { get; private set; }
    public Exception? DownloadError { get; set; }
    /// <summary>The download reports 40 % and finishes only once this completes.</summary>
    public Task DownloadReady { get; set; } = Task.CompletedTask;
    public bool IsOtherInstanceRunning { get; set; }
    public int Downloads { get; private set; }
    public int Installs { get; private set; }

    public async Task<string?> CheckAsync(CancellationToken ct)
    {
        Checks++;
        await CheckReady.WaitAsync(ct);
        return CheckError is { } error ? throw error : NewVersion;
    }

    public async Task DownloadAsync(IProgress<int> progress, CancellationToken ct)
    {
        Downloads++;
        progress.Report(40);
        await DownloadReady.WaitAsync(ct);
        if (DownloadError is { } error) throw error;
    }

    public void InstallAfterExit() => Installs++;
}

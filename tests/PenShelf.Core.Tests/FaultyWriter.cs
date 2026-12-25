using PenShelf.Core.Pen;

namespace PenShelf.Core.Tests;

/// <summary>The real writer, with something that may happen at every step.</summary>
internal sealed class FaultyWriter(PenWriter inner, Action<string> point) : IPenFileWriter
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

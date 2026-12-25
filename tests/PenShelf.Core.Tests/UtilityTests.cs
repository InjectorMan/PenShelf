using System.Net;
using PenShelf.Core;
using PenShelf.Core.Images;

namespace PenShelf.Core.Tests;

public class UtilityTests
{
    [Fact]
    public void LruCache_EvictsLeastRecentlyUsed()
    {
        var cache = new LruCache<string, int>(2);
        cache.Set("a", 1);
        cache.Set("b", 2);
        Assert.True(cache.TryGet("a", out _)); // "a" becomes most recent
        cache.Set("c", 3);                     // evicts "b"

        Assert.False(cache.TryGet("b", out _));
        Assert.True(cache.TryGet("a", out var a));
        Assert.Equal(1, a);
        Assert.True(cache.TryGet("c", out _));
        Assert.Equal(2, cache.Count);
    }

    [Fact]
    public void LruCache_ReplacesExistingKeyWithoutEvicting()
    {
        var cache = new LruCache<string, int>(2);
        cache.Set("a", 1);
        cache.Set("b", 2);
        cache.Set("a", 10);

        Assert.Equal(2, cache.Count);
        Assert.True(cache.TryGet("a", out var a));
        Assert.Equal(10, a);
        Assert.True(cache.TryGet("b", out _));
    }

    [Fact]
    public void LruCache_RejectsZeroCapacity() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new LruCache<string, int>(0));

    private sealed class CoverServer : HttpMessageHandler
    {
        public bool IsDown { get; set; }
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests++;
            if (IsDown) throw new HttpRequestException("No network");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) });
        }
    }

    [Fact]
    public async Task Cover_ThatCouldNotBeDownloaded_IsTriedAgain_AndOneThatCouldIsKept()
    {
        var folder = Directory.CreateTempSubdirectory("penshelf-covers-");
        try
        {
            var server = new CoverServer { IsDown = true };
            var covers = new CoverCache(new HttpClient(server), new AppPaths(folder.FullName));
            Assert.Null(await covers.GetAsync("https://covers.test/a.png"));

            server.IsDown = false;
            var path = await covers.GetAsync("https://covers.test/a.png");
            Assert.Equal([1, 2, 3], File.ReadAllBytes(path!));

            Assert.Equal(path, await covers.GetAsync("https://covers.test/a.png"));
            Assert.Equal(2, server.Requests);

            // It turned out not to be a picture: downloaded once more, but not again and again.
            for (var i = 0; i < 3; i++)
            {
                covers.Reject("https://covers.test/a.png");
                Assert.NotNull(await covers.GetAsync("https://covers.test/a.png"));
            }
            Assert.Equal(3, server.Requests);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("https://www.kouzelnecteni.cz/velka-kniha-her", true)]
    [InlineData("http://www.kouzelnecteni.cz/velka-kniha-her", false)]
    [InlineData("file:///C:/Windows/System32/calc.exe", false)]
    [InlineData("ms-settings:", false)]
    [InlineData("velka-kniha-her", false)]
    [InlineData(null, false)]
    public void UrlPolicy_AllowsOnlyHttps(string? url, bool allowed) => Assert.Equal(allowed, UrlPolicy.IsAllowed(url));
}

using System.Net;
using System.Net.Http.Headers;
using System.Text;
using PenShelf.Core;
using PenShelf.Core.Catalog;

namespace PenShelf.Core.Tests;

public sealed class CatalogClientTests : IDisposable
{
    private static readonly CatalogSource Czech = new("cz", new Uri("https://example.test/cz.json"), "cs-CZ");
    private static readonly CatalogSource Polish = new("pl", new Uri("https://example.test/pl.json"), "pl-PL");
    private static readonly string SampleJson =
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "catalog.sample.json"));

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "penshelf-tests-" + Guid.NewGuid().ToString("N"));
    private readonly AppPaths _paths;

    public CatalogClientTests() => _paths = new AppPaths(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private CatalogClient Client(StubHandler handler, CatalogSource? source = null) =>
        new(new HttpClient(handler), _paths, source ?? Czech);

    [Fact]
    public async Task Updated_SavesCatalogAndEtag()
    {
        var handler = new StubHandler(_ => Ok(SampleJson, "\"v1\""));
        var result = await Client(handler).RefreshAsync();

        Assert.Equal(RefreshStatus.Updated, result.Status);
        Assert.Equal(2, result.Catalog!.Books.Count);
        Assert.True(File.Exists(_paths.CatalogFile("cz")));
        Assert.Equal("\"v1\"", File.ReadAllText(_paths.CatalogEtagFile("cz")));
    }

    [Fact]
    public async Task NotModified_ReturnsCacheAndSendsEtag()
    {
        await Client(new StubHandler(_ => Ok(SampleJson, "\"v1\""))).RefreshAsync();

        HttpRequestMessage? seen = null;
        var result = await Client(new StubHandler(r =>
        {
            seen = r;
            return new HttpResponseMessage(HttpStatusCode.NotModified);
        })).RefreshAsync();

        Assert.Equal(RefreshStatus.NotModified, result.Status);
        Assert.Equal(2, result.Catalog!.Books.Count);
        Assert.Contains(seen!.Headers.IfNoneMatch, t => t.Tag == "\"v1\"");
    }

    [Fact]
    public async Task NetworkError_WithCache_IsOffline()
    {
        await Client(new StubHandler(_ => Ok(SampleJson, null))).RefreshAsync();

        var result = await Client(new StubHandler(_ => throw new HttpRequestException("no network"))).RefreshAsync();

        Assert.Equal(RefreshStatus.Offline, result.Status);
        Assert.NotNull(result.Catalog);
        Assert.Equal("no network", result.Error);
    }

    [Fact]
    public async Task NetworkError_WithoutCache_Fails()
    {
        var result = await Client(new StubHandler(_ => throw new HttpRequestException("no network"))).RefreshAsync();

        Assert.Equal(RefreshStatus.Failed, result.Status);
        Assert.Null(result.Catalog);
    }

    [Fact]
    public async Task InvalidDownload_KeepsPreviousCache()
    {
        await Client(new StubHandler(_ => Ok(SampleJson, null))).RefreshAsync();

        var result = await Client(new StubHandler(_ => Ok("""{"schemaVersion":2,"books":[]}""", null))).RefreshAsync();

        Assert.Equal(RefreshStatus.Offline, result.Status);
        Assert.Equal(2, result.Catalog!.Books.Count);
        Assert.Equal(2, BookCatalog.Parse(File.ReadAllText(_paths.CatalogFile("cz"))).Books.Count);
    }

    [Fact]
    public async Task EachCatalog_HasItsOwnCopyAndEtag()
    {
        await Client(new StubHandler(_ => Ok(SampleJson, "\"cz1\""))).RefreshAsync();

        HttpRequestMessage? seen = null;
        var polish = Client(new StubHandler(r =>
        {
            seen = r;
            return Ok(SampleJson, "\"pl1\"");
        }), Polish);
        Assert.Null(await polish.LoadCachedAsync());
        Assert.Equal(RefreshStatus.Updated, (await polish.RefreshAsync()).Status);

        Assert.Equal(Polish.Url, seen!.RequestUri);
        Assert.Empty(seen.Headers.IfNoneMatch);
        Assert.Equal("\"cz1\"", File.ReadAllText(_paths.CatalogEtagFile("cz")));
        Assert.Equal("\"pl1\"", File.ReadAllText(_paths.CatalogEtagFile("pl")));
    }

    [Fact]
    public async Task MoveLegacyCache_KeepsTheSavedCatalogAsTheCzechOne()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(_paths.LegacyCatalogFile, SampleJson);
        File.WriteAllText(_paths.LegacyCatalogEtagFile, "\"old\"");

        CatalogClient.MoveLegacyCache(_paths);

        Assert.Empty(Directory.GetFiles(_dir));
        var offline = new StubHandler(_ => throw new HttpRequestException("no network"));
        Assert.Equal(2, (await Client(offline).LoadCachedAsync())!.Books.Count);
        Assert.Null(await Client(offline, Polish).LoadCachedAsync());
        CatalogClient.MoveLegacyCache(_paths); // nothing left to move
        Assert.True(File.Exists(_paths.CatalogFile("cz")));
    }

    [Theory]
    [InlineData("pl", "pl")]
    [InlineData("EU", "eu")]
    [InlineData(null, "cz")]
    [InlineData("gone", "cz")]
    public void FindOrDefault_FallsBackToTheCzechCatalog(string? saved, string expected) =>
        Assert.Equal(expected, CatalogSource.FindOrDefault(CatalogSource.Published, saved).Id);

    [Fact]
    public void Parse_LeavesOutBooksThatCannotBeUsed()
    {
        const string file = """{ "fileName": "a.bnl", "url": "https://example.test/a.bnl", "size": 5, "sha256": "ab" }""";
        const string unverifiable = """{ "fileName": "a.bnl", "url": "https://example.test/a.bnl", "size": 5 }""";
        const string empty = """{ "fileName": "a.bnl", "url": "https://example.test/a.bnl", "size": 0, "sha256": "ab" }""";
        string Book(string title, string files, string number = "null") =>
            $$"""{ "id": "x", "title": {{title}}, "number": {{number}}, "pageUrl": "https://example.test/x", "files": {{files}} }""";
        string Catalog(params string[] books) => $$"""{ "schemaVersion": 1, "books": [{{string.Join(',', books)}}] }""";

        var catalog = BookCatalog.Parse(Catalog(Book("null", $"[{file}]"), Book("\"No files\"", "[]"), Book("\"Null files\"", "null"),
            Book("\"First\"", $"[{file}]"), "null", "{}", "5", "[]", """{ "id": "x", "title": "Without a page" }""",
            Book("\"Number of another type\"", $"[{file}]", "1978"), Book("\"Size of another type\"", """[{ "size": {} }]"""),
            Book("\"No hash\"", $"[{unverifiable}]"), Book("\"Empty\"", $"[{empty}]"), Book("\"Last\"", $"[{file}]", "\"1978\"")));

        Assert.Equal(["First", "Last"], catalog.Books.Select(b => b.Title));
        Assert.Throws<InvalidDataException>(() => BookCatalog.Parse(Catalog(Book("\"No files\"", "[]"))));
        Assert.Throws<InvalidDataException>(() => BookCatalog.Parse("""{ "schemaVersion": 1, "books": null }"""));
        Assert.Throws<InvalidDataException>(() => BookCatalog.Parse("""{ "schemaVersion": 1, "books": {} }"""));
    }

    [Fact]
    public void Parse_ReadsRealCatalogFields()
    {
        var catalog = BookCatalog.Parse(SampleJson);
        var book = catalog.Books.Single(b => b.Id == "velka-kniha-her");

        Assert.Equal("Velká kniha her", book.Title);
        Assert.Equal("3810", book.Number);
        Assert.Equal(100233728, book.TotalSize);
        Assert.StartsWith("6bc10950", book.Files[0].Sha256);
        Assert.Matches("^[0-9a-f]{64}$", book.Files[0].PrefixSha256);
        Assert.NotNull(book.CoverUrl);
        Assert.Null(catalog.Books.Single(b => b.Id == "doprava").Number);
    }

    private static HttpResponseMessage Ok(string json, string? etag)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        if (etag is not null) response.Headers.ETag = EntityTagHeaderValue.Parse(etag);
        return response;
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(respond(request));
    }
}

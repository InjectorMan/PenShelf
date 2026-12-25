using System.Security.Cryptography;
using PenShelf.Core.Catalog;
using PenShelf.Core.Matching;
using PenShelf.Core.Pen;

namespace PenShelf.Core.Tests;

public sealed class MatchingTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "penshelf-match-" + Guid.NewGuid().ToString("N"));

    public MatchingTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    // --- file name keys ----------------------------------------------------------------------

    [Theory]
    [InlineData("Atlas_sveta.bnl", "Atlas světa")]
    [InlineData("Zverolekar.bnl.bnl", "zverolekar")]
    [InlineData("anglictina-pro-samouky_3328-20220222-123801.bnl", "Angličtina pro samouky")]
    [InlineData("Puzzle_Svet .bnl", "Puzzle - Svět")]
    [InlineData("Zpivanky_1_2. vydani.bnl", "Zpívánky 1 - 2. vydání")]
    [InlineData("velka-kniha-her_3810.bnl", "Velká kniha her")]
    [InlineData("1784196189-4088_globus-junior.bnl", "Globus junior")]
    [InlineData("4014_mitologia_grecka-20250514-143308.bnl", "Mitologia grecka")]
    [InlineData("1763633859-moj-pierwszy-elementarz_2495-2025-11-20.bnl", "Mój pierwszy elementarz")]
    [InlineData("morskie-opowiesci_3495-1.bnl", "Morskie opowieści")]
    public void Key_MatchesTitle(string fileName, string title) =>
        Assert.Equal(FileNameKey.Key(title), FileNameKey.Key(fileName));

    [Fact]
    public void Key_KeepsThePartsOfASeriesApart() =>
        Assert.NotEqual(FileNameKey.Key("1758793423-4029_szumodzwieki_cz-2.bnl"), FileNameKey.Key("4028_szumodzwieki_cz.1.bnl"));

    [Theory]
    [InlineData("Angli_tina pro samouky 2_3571.bnl", "3571")]
    [InlineData("Globus_2.0_3235.bnl", "3235")]
    [InlineData("anglictina-pro-samouky_3328-20220222-123801.bnl", "3328")]
    [InlineData("Zpivanky_1_2. vydani.bnl", null)]
    [InlineData("Doprava.bnl", null)]
    [InlineData("3823_bajki.bnl", "3823")]
    [InlineData("1784196189-4088_globus-junior.bnl", "4088")]
    [InlineData("1763633859-moj-pierwszy-elementarz_2495-2025-11-20.bnl", "2495")]
    [InlineData("zpivanky-1_3-vydani_3273-.bnl", "3273")]
    [InlineData("kolory_i_ksztalty_3282-1-1.bnl", "3282")]
    [InlineData("moje-pierwsze-literki_1-20241007-104811.bnl", null)]
    [InlineData("365 pohadek.bnl", null)]
    public void Number(string fileName, string? expected) => Assert.Equal(expected, FileNameKey.Number(fileName));

    [Theory]
    [InlineData("Ka_párkova hudebka_3283.bnl", "Kašpárkova hudebka")]
    [InlineData("Starověké _ecko_3085.bnl", "Starověké Řecko")]
    [InlineData("Zví_átka Samolepková kní_ka_3082.bnl", "Zvířátka samolepková knížka")]
    [InlineData("Dinousari_ Samolepkova_knizka_3035.bnl", "Dinousaři - samolepková knížka")]
    [InlineData("Atlas_sveta.bnl", "Atlas světa")]
    [InlineData("Hra _ do auta.bnl", "Hra do auta")]
    public void LostLetterPattern_MatchesTitle(string fileName, string title) =>
        Assert.Matches(FileNameKey.LostLetterPattern(fileName)!, FileNameKey.Key(title));

    [Theory]
    [InlineData("Hra_do_auta.bnl", "Hra do autobusu")]
    [InlineData("Ka_párkova hudebka.bnl", "Kašpárkova hudebka 2")]
    [InlineData("Kni_ha_ha.bnl", "Kniha")]
    public void LostLetterPattern_DoesNotMatchOtherTitles(string fileName, string title) =>
        Assert.DoesNotMatch(FileNameKey.LostLetterPattern(fileName)!, FileNameKey.Key(title));

    [Fact]
    public void LostLetterPattern_NullWithoutUnderscore()
    {
        Assert.Null(FileNameKey.LostLetterPattern("Doprava.bnl"));
        Assert.Null(FileNameKey.LostLetterPattern("velka-kniha-her_3810.bnl"));
    }

    // --- matcher -----------------------------------------------------------------------------

    /// <summary>Fake pen: file name -> content; the reader hashes the requested prefix and counts reads.</summary>
    private sealed class FakeReader(Dictionary<string, byte[]> files) : IPrefixReader
    {
        public List<(string Name, int Length)> Reads { get; } = [];

        public Task<string> HashPrefixAsync(string path, int length, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var name = Path.GetFileName(path);
            Reads.Add((name, length));
            if (!files.TryGetValue(name, out var data)) throw new PenUnavailableException("gone");
            return Task.FromResult(Sha(data.AsSpan(0, Math.Min(length, data.Length))));
        }
    }

    private static string Sha(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(SHA256.HashData(data));

    private static byte[] Data(int seed, int length)
    {
        var d = new byte[length];
        new Random(seed).NextBytes(d);
        return d;
    }

    private static BookFile CatalogFile(string name, byte[] data, bool withPrefix = true) => new()
    {
        FileName = name,
        Url = "https://example.test/" + name,
        Size = data.Length,
        Sha256 = Sha(data),
        HeadSha256 = Sha(data.AsSpan(0, Math.Min(data.Length, PenCatalogMatcher.HeadSize))),
        PrefixSha256 = withPrefix ? Sha(data.AsSpan(0, Math.Min(data.Length, PenCatalogMatcher.PrefixSize))) : null,
    };

    private static Book CatalogBook(string id, string title, string? number, params BookFile[] files) => new()
    {
        Id = id, Title = title, Number = number, PageUrl = "https://example.test/" + id, Files = [.. files],
    };

    private static PenContent Pen(Dictionary<string, byte[]> files) => new(
        files.Select(f => new PenFile(f.Key, f.Value.Length, DateTimeOffset.UnixEpoch)).ToList(), 0, 0, false);

    private static readonly byte[] Velka = Data(1, 200_000);
    private static readonly byte[] Farm = Data(2, 150_000);
    private static readonly byte[] AtlasNew = Data(3, 120_000);
    private static readonly byte[] Pohadky = Data(4, 90_000);

    private static BookCatalog Catalog(bool withPrefix = true) => new()
    {
        SchemaVersion = 1,
        Books =
        [
            CatalogBook("velka-kniha-her", "Velká kniha her", "3810", CatalogFile("velka-kniha-her_3810.bnl", Velka, withPrefix)),
            CatalogBook("tele-a-prase", "Tele a prase - rozšíření Na farmě", null, CatalogFile("na_farme_2.bnl", Farm, withPrefix)),
            CatalogBook("beran-a-slepice", "Beran a slepice - rozšíření Na farmě", null, CatalogFile("na_farme_2.bnl", Farm, withPrefix)),
            CatalogBook("atlas-sveta", "Atlas světa", "1978", CatalogFile("atlas_sveta_1978.bnl", AtlasNew, withPrefix)),
            CatalogBook("pohadkove-uceni", "Pohádkové učení", "2951", CatalogFile("pohadkove-uceni_2951.bnl", Pohadky, withPrefix)),
            CatalogBook("albi-tuzka-pohadkove-uceni", "Albi tužka 2.0 a Pohádkové učení", "2952", CatalogFile("pohadkove_uceni.bnl", Data(5, 80_000), withPrefix)),
            CatalogBook("anglictina", "Angličtina pro samouky 2", "3571", CatalogFile("anglictina-pro-samouky-2_3571.bnl", Data(6, 70_000), withPrefix)),
        ],
    };

    private static async Task<(IReadOnlyList<PenFileMatch> Matches, FakeReader Reader)> Run(
        Dictionary<string, byte[]> pen, BookCatalog? catalog = null)
    {
        var reader = new FakeReader(pen);
        var matches = await PenCatalogMatcher.MatchAsync("X:/", Pen(pen), [catalog ?? Catalog()], reader);
        return (matches, reader);
    }

    [Fact]
    public async Task ExactMatch_IsCurrent()
    {
        var (m, reader) = await Run(new() { ["velka-kniha-her_3810.bnl"] = Velka });
        Assert.Equal(MatchKind.Current, m[0].Kind);
        Assert.Equal("velka-kniha-her", Assert.Single(m[0].Books).Id);
        Assert.Equal([("velka-kniha-her_3810.bnl", PenCatalogMatcher.PrefixSize)], reader.Reads);
    }

    [Fact]
    public async Task RenamedExactCopy_IsStillCurrent()
    {
        var (m, _) = await Run(new() { ["Velka kniha.bnl"] = Velka });
        Assert.Equal(MatchKind.Current, m[0].Kind);
    }

    [Fact]
    public async Task SameSizeDifferentContent_IsNotCurrent()
    {
        var other = Data(99, Velka.Length);
        var (m, _) = await Run(new() { ["velka-kniha-her_3810.bnl"] = other });
        Assert.Equal(MatchKind.Older, m[0].Kind); // the name still points to the book
    }

    [Fact]
    public async Task SharedContent_ListsAllBooks()
    {
        var (m, _) = await Run(new() { ["na_farme_2.bnl"] = Farm });
        Assert.Equal(MatchKind.Current, m[0].Kind);
        Assert.Equal(["beran-a-slepice", "tele-a-prase"], m[0].Books.Select(b => b.Id).Order());
    }

    [Fact]
    public async Task OlderVersion_ByName_ByNumber_Ambiguous_Unknown()
    {
        var (m, reader) = await Run(new()
        {
            ["Atlas_sveta.bnl"] = Data(10, 111_111),
            ["Angli_tina pro samouky 2_3571.bnl"] = Data(11, 55_555),
            ["Pohadkove uceni.bnl"] = Data(12, 44_444),
            ["Kdyz_roboti_brebenti_dvojstrana_1.bnl"] = Data(13, 33_333),
        });
        var byName = m.ToDictionary(x => x.File.Name);

        Assert.Equal("atlas-sveta", Assert.Single(byName["Atlas_sveta.bnl"].Books).Id);
        Assert.Equal(MatchKind.Older, byName["Atlas_sveta.bnl"].Kind);
        Assert.Equal("anglictina", Assert.Single(byName["Angli_tina pro samouky 2_3571.bnl"].Books).Id);
        Assert.Equal(2, byName["Pohadkove uceni.bnl"].Books.Count);
        Assert.Equal(MatchKind.Unknown, byName["Kdyz_roboti_brebenti_dvojstrana_1.bnl"].Kind);
        Assert.Empty(reader.Reads); // no size matches a catalog file, so nothing is read from the pen
    }

    [Fact]
    public async Task NumberFromCatalogFileName_AndLostLetters_PointToBook()
    {
        var catalog = Catalog();
        catalog = catalog with
        {
            Books =
            [
                .. catalog.Books,
                CatalogBook("kasparkova-hudebka", "Kašpárkova hudebka", null,
                    CatalogFile("kasparkova-hudebka_3283-20220628-121215.bnl", Data(7, 60_000))),
            ],
        };
        var (m, _) = await Run(new()
        {
            ["Hudebka_3283.bnl"] = Data(14, 22_222),
            ["Ka_párkova hudebka.bnl"] = Data(15, 11_111),
        }, catalog);

        Assert.All(m, x =>
        {
            Assert.Equal(MatchKind.Older, x.Kind);
            Assert.Equal("kasparkova-hudebka", Assert.Single(x.Books).Id);
        });
    }

    // --- several catalogs: real collisions between the Czech and the Polish one -------------------

    private static readonly byte[] Shared = Data(30, 80_000);
    private static readonly byte[] Betlem = Data(31, 90_000);

    private static readonly BookCatalog Czech = new()
    {
        SchemaVersion = 1,
        Books =
        [
            CatalogBook("betlem", "Betlém", "2597", CatalogFile("betlem_2597.bnl", Betlem)),
            CatalogBook("globus-junior", "Globus Junior", "4043", CatalogFile("globus-junior_4043.bnl", Data(32, 70_000))),
            CatalogBook("zviratka", "Zvířátka", "2000", CatalogFile("zviratka_2000.bnl", Shared)),
        ],
    };

    private static readonly BookCatalog Polish = new()
    {
        SchemaVersion = 1,
        Books =
        [
            CatalogBook("pl/betlejem", "Betlejem", "2597", CatalogFile("2597_betlejem.bnl", Data(33, 95_000))),
            CatalogBook("pl/globus-junior", "Globus Junior", "4088", CatalogFile("4088_globus-junior.bnl", Data(34, 75_000))),
            CatalogBook("pl/zwierzatka", "Zwierzątka", "2000", CatalogFile("zwierzatka_2000.bnl", Shared)),
            CatalogBook("pl/cialo", "Ciało człowieka", null, CatalogFile("cialo.bnl", Data(35, 65_000))),
        ],
    };

    private static async Task<(PenFileMatch Match, FakeReader Reader)> RunOne(string name, byte[] data,
        params BookCatalog[] catalogs)
    {
        var pen = new Dictionary<string, byte[]> { [name] = data };
        var reader = new FakeReader(pen);
        return (Assert.Single(await PenCatalogMatcher.MatchAsync("X:/", Pen(pen), catalogs, reader)), reader);
    }

    [Fact]
    public async Task FileOfAnotherCatalog_IsCurrent()
    {
        var (match, _) = await RunOne("betlem_2597.bnl", Betlem, Polish, Czech);
        Assert.Equal(MatchKind.Current, match.Kind);
        Assert.Equal("betlem", Assert.Single(match.Books).Id);
    }

    [Theory]
    [InlineData("betlem_2597.bnl", "betlem")]               // the number is in both, the name only in the Czech one
    [InlineData("Betl_m_2597.bnl", "betlem")]               // the same with a lost letter
    [InlineData("globus-junior_4043.bnl", "globus-junior")] // the name is in both, the number only in the Czech one
    public async Task OlderFile_BelongsToTheCatalogThatMatchesBest(string name, string expected)
    {
        foreach (var catalogs in new[] { new[] { Polish, Czech }, [Czech, Polish] })
        {
            var (match, _) = await RunOne(name, Data(40, 1_000), catalogs);
            Assert.Equal(MatchKind.Older, match.Kind);
            Assert.Equal(expected, Assert.Single(match.Books).Id);
            // An update may replace the file only with the right book, never with the foreign one.
            Assert.Equal([match.Books[0].Key], PenCatalogMatcher.ReplaceableOlderFiles([match]).Keys);
        }
    }

    [Fact]
    public async Task ANumberAlone_MeansABookOnlyInTheEditionOfThePen()
    {
        var pen = new Dictionary<string, byte[]>
        {
            ["zviratka_2000.bnl"] = Data(50, 1_000), ["Globus junior_4043.bnl"] = Data(51, 1_000), // certainly Czech
            ["hvezda_2597.bnl"] = Data(52, 1_000), // Betlém in one, Betlejem in the other
            ["neco_4088.bnl"] = Data(53, 1_000), // only in the Polish one
        };
        foreach (var catalogs in new[] { new[] { Polish, Czech }, [Czech, Polish] })
        {
            var matches = (await PenCatalogMatcher.MatchAsync("X:/", Pen(pen), catalogs, new FakeReader(pen))).ToDictionary(m => m.File.Name);
            Assert.Equal(("betlem", true), (Assert.Single(matches["hvezda_2597.bnl"].Books).Id, matches["hvezda_2597.bnl"].IsReplaceable));
            Assert.Equal(("pl/globus-junior", false), (Assert.Single(matches["neco_4088.bnl"].Books).Id, matches["neco_4088.bnl"].IsReplaceable));
        }

        // Alone on the pen it could be either of them.
        foreach (var catalogs in new[] { new[] { Polish, Czech }, [Czech, Polish] })
        {
            var (match, _) = await RunOne("hvezda_2597.bnl", Data(52, 1_000), catalogs);
            Assert.Equal((MatchKind.Older, true), (match.Kind, match.IsDoubtful));
            Assert.Empty(PenCatalogMatcher.ReplaceableOlderFiles([match]));
        }
        Assert.True((await RunOne("neco_4043.bnl", Data(54, 1_000), Czech, Polish)).Match.IsReplaceable); // nobody else has it
        Assert.False((await RunOne("neco_4043.bnl", Data(54, 1_000), Polish, Czech)).Match.IsReplaceable); // not in the picked one
    }

    [Theory]
    [InlineData("globus-junior_9999.bnl", false)] // the books of that name have other numbers
    [InlineData("cialo_1234.bnl", true)] // the catalog does not know any number of that book
    [InlineData("Globus junior.bnl", true)]
    public async Task ADifferentNumber_IsAReasonToDoubt(string name, bool isReplaceable) =>
        Assert.Equal(isReplaceable, (await RunOne(name, Data(55, 1_000), Polish, Czech)).Match.IsReplaceable);

    [Fact]
    public async Task EqualMatch_GoesToThePickedCatalog_AndThePenIsReadOnce()
    {
        var (polish, reader) = await RunOne("x.bnl", Shared, Polish, Czech);
        Assert.Equal("pl/zwierzatka", Assert.Single(polish.Books).Id);
        Assert.Single(reader.Reads);

        Assert.Equal("zviratka", Assert.Single((await RunOne("x.bnl", Shared, Czech, Polish)).Match.Books).Id);
        Assert.Equal("pl/globus-junior",
            Assert.Single((await RunOne("Globus junior.bnl", Data(41, 1_000), Polish, Czech)).Match.Books).Id);

        // Same size, other content: both catalogs are compared with the one hash read.
        var (other, otherReader) = await RunOne("y.bnl", Data(42, Shared.Length), Polish, Czech);
        Assert.Equal(MatchKind.Unknown, other.Kind);
        Assert.Single(otherReader.Reads);
    }

    [Fact]
    public async Task PolishTitle_MatchesAFileNameWithoutDiacritics() =>
        Assert.Equal("pl/cialo", Assert.Single((await RunOne("cialo czlowieka.bnl", Data(43, 1_000), Polish)).Match.Books).Id);

    [Fact]
    public async Task SecondCopyOfSameContent_IsDuplicate()
    {
        var (m, _) = await Run(new() { ["a_copy.bnl"] = Velka, ["velka-kniha-her_3810.bnl"] = Velka });
        Assert.False(m.Single(x => x.File.Name == "a_copy.bnl").Duplicate);
        Assert.True(m.Single(x => x.File.Name == "velka-kniha-her_3810.bnl").Duplicate);
        Assert.All(m, x => Assert.Equal(MatchKind.Current, x.Kind));
    }

    [Fact]
    public async Task CatalogWithoutPrefix_FallsBackToOneMegabyteHash()
    {
        var (m, reader) = await Run(new() { ["velka-kniha-her_3810.bnl"] = Velka }, Catalog(withPrefix: false));
        Assert.Equal(MatchKind.Current, m[0].Kind);
        Assert.Equal(PenCatalogMatcher.HeadSize, Assert.Single(reader.Reads).Length);
    }

    [Fact]
    public async Task Progress_And_Cancellation()
    {
        var reports = new List<MatchProgress>();
        var pen = new Dictionary<string, byte[]> { ["velka-kniha-her_3810.bnl"] = Velka, ["x.bnl"] = Data(20, 10) };
        await PenCatalogMatcher.MatchAsync("X:/", Pen(pen), [Catalog()], new FakeReader(pen),
            new SyncProgress(reports.Add));
        Assert.Equal([new MatchProgress(0, 1), new MatchProgress(1, 1)], reports);

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            PenCatalogMatcher.MatchAsync("X:/", Pen(pen), [Catalog()], new FakeReader(pen), null, cts.Token));
    }

    private sealed class SyncProgress(Action<MatchProgress> report) : IProgress<MatchProgress>
    {
        public void Report(MatchProgress value) => report(value);
    }

    // --- real prefix reader ------------------------------------------------------------------

    [Fact]
    public async Task FilePrefixReader_HashesPrefix_ShortFile_AndMissingFile()
    {
        var big = Data(30, 100_000);
        var small = Data(31, 1_000);
        File.WriteAllBytes(Path.Combine(_dir, "big.bnl"), big);
        File.WriteAllBytes(Path.Combine(_dir, "small.bnl"), small);
        var reader = new FilePrefixReader();

        Assert.Equal(Sha(big.AsSpan(0, 65_536)),
            await reader.HashPrefixAsync(Path.Combine(_dir, "big.bnl"), 65_536, CancellationToken.None));
        Assert.Equal(Sha(small),
            await reader.HashPrefixAsync(Path.Combine(_dir, "small.bnl"), 65_536, CancellationToken.None));
        await Assert.ThrowsAsync<IOException>(() =>
            reader.HashPrefixAsync(Path.Combine(_dir, "missing.bnl"), 65_536, CancellationToken.None));
        await Assert.ThrowsAsync<PenUnavailableException>(() =>
            reader.HashPrefixAsync(Path.Combine(_dir, "unplugged", "big.bnl"), 65_536, CancellationToken.None));
    }

    [Fact]
    public async Task PrefixCache_ReadsAFileAgainOnlyWhenItChanged()
    {
        var path = Path.Combine(_dir, "a.bnl");
        File.WriteAllBytes(path, Data(1, 1_000));
        var files = new Dictionary<string, byte[]> { ["a.bnl"] = Data(1, 1_000) };
        var reader = new FakeReader(files);
        var cache = new PrefixCache(reader);
        Task<string> Hash(int length = 65_536) => cache.HashPrefixAsync(path, length, CancellationToken.None);

        var hash = await Hash();
        Assert.Equal((hash, 1), (await Hash(), reader.Reads.Count));
        await Hash(100);
        Assert.Equal(2, reader.Reads.Count);

        files["a.bnl"] = Data(2, 1_000);
        File.SetLastWriteTimeUtc(path, new DateTime(2026, 12, 25, 10, 0, 0, DateTimeKind.Utc));
        Assert.NotEqual(hash, await Hash());

        cache.Clear();
        await Hash();
        Assert.Equal(4, reader.Reads.Count);
    }

    [Fact]
    public async Task AFileThatCannotBeRead_DoesNotSpoilTheOthers()
    {
        var files = new Dictionary<string, byte[]> { ["a.bnl"] = Velka, ["velka-kniha-her_3810.bnl"] = Velka, ["z.bnl"] = Farm };
        var reader = new BadSectorReader(new FakeReader(files), "velka-kniha-her_3810.bnl");
        var done = new List<MatchProgress>();

        var matches = await PenCatalogMatcher.MatchAsync(_dir, Pen(files), [Catalog()], reader, new SyncProgress(done.Add));

        Assert.Equal([MatchKind.Current, MatchKind.Unknown, MatchKind.Current], matches.Select(m => m.Kind));
        Assert.Equal([false, true, false], matches.Select(m => m.IsUnreadable));
        Assert.Empty(PenCatalogMatcher.ReplaceableOlderFiles(matches));
        Assert.Equal(new MatchProgress(3, 3), done[^1]);
    }

    private sealed class BadSectorReader(IPrefixReader reader, string bad) : IPrefixReader
    {
        public Task<string> HashPrefixAsync(string path, int length, CancellationToken ct) =>
            Path.GetFileName(path) == bad ? throw new IOException("I/O error") : reader.HashPrefixAsync(path, length, ct);
    }
}

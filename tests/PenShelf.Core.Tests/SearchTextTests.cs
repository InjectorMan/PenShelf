using PenShelf.Core;

namespace PenShelf.Core.Tests;

public class SearchTextTests
{
    [Theory]
    [InlineData("Velká kniha her", "velka", true)]
    [InlineData("Velká kniha her", "KNIHA velká", true)]
    [InlineData("Velká kniha her", "velka 3810", false)]
    [InlineData("Velká kniha her 3810 velka-kniha-her_3810.bnl", "3810", true)]
    [InlineData("Příroda", "priroda", true)]
    [InlineData("Příroda", "", true)]
    [InlineData("Żółw i CIAŁO", "zolw cialo", true)]
    public void Matches(string haystack, string query, bool expected) =>
        Assert.Equal(expected, SearchText.Matches(SearchText.Normalize(haystack), query));

    [Fact]
    public void ResourceFiles_HaveSameKeys()
    {
        // UI strings live in the App project; make sure every language has exactly the Czech keys.
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "PenShelf.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);

        var res = Path.Combine(dir!.FullName, "src", "PenShelf.App", "Resources");
        static string[] Keys(string file) => System.Xml.Linq.XDocument.Load(file).Root!
            .Elements("data").Select(e => (string)e.Attribute("name")!).Order().ToArray();

        var neutral = Keys(Path.Combine(res, "Strings.resx"));
        var translations = Directory.GetFiles(res, "Strings.*.resx");
        Assert.NotEmpty(translations);
        Assert.All(translations, file => Assert.Equal(neutral, Keys(file)));
    }
}

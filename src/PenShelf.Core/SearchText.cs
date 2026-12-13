using System.Globalization;
using System.Text;

namespace PenShelf.Core;

public static class SearchText
{
    /// <summary>Lowercases and strips diacritics so that "velka" matches "Velká" and "zolw" matches "Żółw".</summary>
    public static string Normalize(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                // Unicode does not decompose the Polish l with stroke into a letter and a mark.
                sb.Append(c is 'ł' or 'Ł' ? 'l' : char.ToLowerInvariant(c));
        }
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    /// <summary>True when every whitespace-separated term of the query occurs in the normalized haystack.</summary>
    public static bool Matches(string normalizedHaystack, string? query)
    {
        var terms = Normalize(query).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return terms.All(t => normalizedHaystack.Contains(t, StringComparison.Ordinal));
    }
}

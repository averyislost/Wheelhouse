using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Wheelhouse.Presentation.ArtistPhotos;

/// <summary>Comparing artist names and album titles for a photo look-up.</summary>
public static partial class ArtistNames
{
    [GeneratedRegex(@"\s*[\(\[][^\(\)\[\]]*[\)\]]\s*$")] private static partial Regex Ending();

    /// <summary>What an artist's tile and photo are kept under.</summary>
    public static string KeyOf(string artist) => artist.Trim().ToLowerInvariant();

    /// <summary>A title without "(Deluxe Edition)", "[Disc 2]" and the like at its end.</summary>
    public static string WithoutEnding(string title)
    {
        for (var text = title.Trim(); ; )
        {
            var shorter = Ending().Replace(text, "").Trim();
            if (shorter.Length == 0 || shorter == text) return text;
            text = shorter;
        }
    }

    /// <summary>Lower case, letters and digits only, no accents. A name without letters or digits is left as it is.</summary>
    public static string Plain(string text)
    {
        var plain = new StringBuilder(text.Length);
        foreach (var c in text.Normalize(NormalizationForm.FormD))
            if (char.IsLetterOrDigit(c) && CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) plain.Append(char.ToLowerInvariant(c));
        return plain.Length > 0 ? plain.ToString() : text.Trim().ToLowerInvariant();
    }

    public static bool SameTitle(string a, string b) => Plain(WithoutEnding(a)) == Plain(WithoutEnding(b));

    /// <summary>The album titles worth asking about: up to 3 real ones.</summary>
    public static IReadOnlyList<string> Titles(IEnumerable<string> albums) =>
        albums.Where(a => !string.IsNullOrWhiteSpace(a) && a != "Unknown Album").Select(WithoutEnding).Distinct(StringComparer.OrdinalIgnoreCase).Take(3).ToList();

    public static bool CanLookUp(string artist, IEnumerable<string> albums) =>
        IsOne(artist) && Titles(albums).Count > 0;

    /// <summary>A name, and not one that stands for several artists or none.</summary>
    public static bool IsOne(string artist) => !string.IsNullOrWhiteSpace(artist) && Plain(artist) is not ("variousartists" or "unknownartist" or "various");
}

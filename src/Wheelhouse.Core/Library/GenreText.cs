namespace Wheelhouse.Core.Library;

/// <summary>A song can list several genres ("Hip hop; Reggae; Rock"). The library keeps them all; the iPod's Genres
/// menu and Wheelhouse's Genres page use only the first.</summary>
public static class GenreText
{
    public static string First(string? genre)
    {
        var text = genre ?? "";
        var cut = text.IndexOf("; ", StringComparison.Ordinal);
        return (cut < 0 ? text : text[..cut]).Trim();
    }
}

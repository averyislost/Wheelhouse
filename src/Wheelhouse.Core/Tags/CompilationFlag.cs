namespace Wheelhouse.Core.Tags;

/// <summary>
/// Reads and writes the "part of a compilation" flag. Each tag format stores it differently
/// (ID3 TCMP frame, MP4 cpil atom, Vorbis COMPILATION field), so this uses the per-format APIs.
/// </summary>
internal static class CompilationFlag
{
    public static bool Read(TagLib.File file)
    {
        if (file.GetTag(TagLib.TagTypes.Apple, false) is TagLib.Mpeg4.AppleTag apple && apple.IsCompilation) return true;

        if (file.GetTag(TagLib.TagTypes.Id3v2, false) is TagLib.Id3v2.Tag id3)
        {
            var frame = TagLib.Id3v2.TextInformationFrame.Get(id3, "TCMP", false);
            if (frame is not null && frame.Text.Length > 0 && frame.Text[0].Trim() == "1") return true;
        }

        if (file.GetTag(TagLib.TagTypes.Xiph, false) is TagLib.Ogg.XiphComment xiph)
        {
            var value = xiph.GetFirstField("COMPILATION");
            if (value is not null && (value.Trim() == "1" || value.Trim().Equals("true", StringComparison.OrdinalIgnoreCase))) return true;
        }

        return false;
    }

    public static void Write(TagLib.File file, bool value)
    {
        if (file.GetTag(TagLib.TagTypes.Apple, false) is TagLib.Mpeg4.AppleTag apple)
            apple.IsCompilation = value;

        if (file.GetTag(TagLib.TagTypes.Id3v2, false) is TagLib.Id3v2.Tag id3)
        {
            if (value)
            {
                var frame = TagLib.Id3v2.TextInformationFrame.Get(id3, "TCMP", true);
                frame.Text = new[] { "1" };
            }
            else
            {
                id3.RemoveFrames("TCMP");
            }
        }

        if (file.GetTag(TagLib.TagTypes.Xiph, false) is TagLib.Ogg.XiphComment xiph)
        {
            if (value) xiph.SetField("COMPILATION", "1");
            else xiph.RemoveField("COMPILATION");
        }
    }
}

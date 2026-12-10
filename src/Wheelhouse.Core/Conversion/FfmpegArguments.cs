using Wheelhouse.Core.Formats;
using Wheelhouse.Core.Models;

namespace Wheelhouse.Core.Conversion;

/// <summary>The exact ffmpeg arguments for one conversion (pure, so they can be checked without ffmpeg).</summary>
public static class FfmpegArguments
{
    /// <param name="withCover">Copy the source's embedded picture into the new file (retried without it if that fails).</param>
    public static IReadOnlyList<string> For(Track t, IpodPlan p, string input, string output, bool withCover = true)
    {
        var a = new List<string> { "-hide_banner", "-nostdin", "-loglevel", "error", "-y", "-i", input, "-map", "0:a:0" };
        var rewrap = p.Action == IpodAction.Rewrap;
        if (withCover && !rewrap) a.AddRange(["-map", "0:v:0?", "-c:v", "copy", "-disposition:v:0", "attached_pic"]);
        a.AddRange(["-map_metadata", "0"]);
        // Ogg and Opus keep their tags on the audio stream, not the file: copy those into the new file's tags too.
        if (t.Format is AudioFormat.Ogg or AudioFormat.Opus) a.AddRange(["-map_metadata", "0:s:a:0"]);
        var rate = FormatInfo.DownsampleTarget(t.SampleRate);
        if (t.Channels > 2 && !rewrap) a.AddRange(["-ac", "2"]);
        switch (p.Action)
        {
            case IpodAction.Rewrap:
                a.AddRange(["-c:a", "copy"]);
                if (t.Format == AudioFormat.Aac) a.AddRange(["-bsf:a", "aac_adtstoasc"]);
                a.AddRange(["-movie_timescale", (t.SampleRate > 0 ? t.SampleRate : 44100).ToString(), "-f", "mp4"]);
                break;
            case IpodAction.ToAlac:
                a.AddRange(["-c:a", "alac", "-sample_fmt", "s16p", "-ar", rate.ToString(), "-movie_timescale", rate.ToString(), "-f", "mp4"]);
                break;
            case IpodAction.ToAlacDownsampled:
                a.AddRange(["-c:a", "alac", "-af", $"aresample=out_sample_rate={rate}:out_sample_fmt=s16p:dither_method=triangular",
                    "-ar", rate.ToString(), "-movie_timescale", rate.ToString(), "-f", "mp4"]);
                break;
            case IpodAction.ToAac:
                a.AddRange(["-c:a", "aac", "-b:a", $"{p.TargetBitrate}k", "-ar", rate.ToString(), "-movie_timescale", rate.ToString(), "-f", "mp4"]);
                break;
            case IpodAction.ToMp3:
                a.AddRange(["-c:a", "libmp3lame", "-b:a", $"{p.TargetBitrate}k", "-ar", rate.ToString(), "-id3v2_version", "3", "-write_xing", "1", "-f", "mp3"]);
                break;
            default:
                throw new ArgumentException($"Nothing to convert for {p.Action}.");
        }
        a.Add(output);
        return a;
    }
}

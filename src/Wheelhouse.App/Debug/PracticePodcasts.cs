#if DEBUG
using System.IO;
using Wheelhouse.Core.Podcasts;
using Wheelhouse.Presentation.Podcasts;

namespace Wheelhouse.App.Practice;

/// <summary>Debug builds only (WHEELHOUSE_DEBUG_OPEN=podcasts and the other practice modes): made-up shows with drawn covers
/// and silent episodes. No request of any kind.</summary>
public sealed class PracticePodcasts(System.Windows.Threading.Dispatcher dispatcher) : IPodcastClient
{
    private static readonly string[] Names = ["Harbour Radio", "The Long Watch", "Knots and Splices"];

    public static string Feed(int show) => $"https://practice.invalid/{show}.xml";

    public async Task<IReadOnlyList<PodcastFound>> SearchAsync(string words, CancellationToken ct)
    {
        await Task.Delay(500, ct);
        return Names.Select((name, i) => new PodcastFound(Feed(i), name, "Made-up Studio", "Society & Culture", 20 + i, $"https://practice.invalid/{i}.jpg")).ToList();
    }

    public async Task<PodcastShow> ReadFeedAsync(string feed, CancellationToken ct)
    {
        await Task.Delay(300, ct);
        var i = Math.Clamp(feed[^5] - '0', 0, Names.Length - 1);
        var now = DateTime.UtcNow.Date;
        return new PodcastShow
        {
            Feed = feed, Title = Names[i], Author = "Made-up Studio", ImageUrl = $"https://practice.invalid/{i}.jpg",
            Description = "Conversations about ships, harbours and the people who keep them running. A new episode every week.",
            Episodes = Enumerable.Range(0, 20 + i).Select(n => new PodcastEpisode
            {
                Guid = $"{i}-{n}", Title = $"Episode {20 + i - n}: a made-up story", Description = "What the show says about this episode, which can be a long text and then ends with dots on this line of the list.",
                PublishedUtc = now.AddDays(-7 * n), AudioUrl = $"https://practice.invalid/{i}-{n}.wav", AudioType = "audio/wav", DurationMs = 60_000 * (18 + n * 7 % 60), Number = 20 + i - n,
            }).ToList(),
        };
    }

    public async Task<byte[]?> PictureAsync(string url, CancellationToken ct) =>
        await dispatcher.InvokeAsync(() => DrawnPhotos.Draw(Names[Math.Clamp(url[^5] - '0', 0, Names.Length - 1)], 600, 600, url[^5] * 7));

    public async Task DownloadAsync(string url, string path, Action<long, long>? progress, CancellationToken ct)
    {
        const int seconds = 90, rate = 8000;
        for (var i = 1; i <= 20; i++)
        {
            await Task.Delay(100, ct);
            progress?.Invoke(i, 20);
        }
        await using var file = File.Create(path);
        await using var w = new BinaryWriter(file);
        w.Write("RIFF"u8); w.Write(36 + seconds * rate * 2); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1);
        w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(seconds * rate * 2);
        w.Write(new byte[seconds * rate * 2]);
    }
}
#endif

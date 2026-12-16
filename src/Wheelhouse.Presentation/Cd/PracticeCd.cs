using System.Buffers.Binary;
using System.IO.Compression;
using Wheelhouse.Cd;
using Wheelhouse.Core.Library;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.Presentation.Cd;

/// <summary>
/// A made-up CD of five generated tones, for the App's practice mode (Debug builds, WHEELHOUSE_DEBUG_OPEN=cd) and the
/// self-test's media check. Nothing here opens a drive or uses the network: the names, the cover and the AccurateRip
/// answer are made up too. The answer is made so that the songs' results differ: two Accurate, one Fixed, one with a
/// sector that can't be read, and one AccurateRip doesn't know.
/// </summary>
/// <param name="blockDelay">How long one read takes (so that an import can be watched).</param>
/// <param name="lookupDelay">How long each look-up takes.</param>
/// <param name="cdText">The CD carries its own names (CD-Text), as some do.</param>
public sealed class PracticeCd(TimeSpan blockDelay, TimeSpan lookupDelay, bool cdText = false)
{
    public const string Root = "X:\\";
    /// <summary>The practice drive's read offset: an import finds it from the first two songs.</summary>
    public const int DriveOffset = 48;
    public const int FixedSong = 3, DeadSong = 4, UnknownSong = 5;

    private static readonly int[] SongSectors = [1500, 1650, 1425, 1800, 1350];   // 18 to 24 seconds
    private static readonly double[] Notes = [261.63, 329.63, 392.00, 440.00, 523.25];
    private const int WrongOnce = 1500 + 1650 + 700;             // a sector in the middle of song 3
    private const int Dead = 1500 + 1650 + 1425 + 900;           // … and of song 4

    public static CdToc Toc { get; } = new(
        SongSectors.Select((_, i) => new CdTrack(i + 1, SongSectors.Take(i).Sum(), true)).ToList(), SongSectors.Sum());

    private readonly Lazy<uint[]> _samples = new(MakeSamples);
    private readonly PracticeWatcher _watcher = new();

    /// <summary>Shows the practice CD until it is ejected.</summary>
    public ICdWatcher Watcher => _watcher;

    /// <summary>The page's services over this CD. The import settings start from their defaults and the songs go to
    /// <paramref name="folder"/>; Change… does nothing, so a real music folder can't be chosen.</summary>
    /// <param name="temp">Where the importer keeps its work files.</param>
    /// <param name="playback">The one the player opens CD songs from.</param>
    public CdImportServices Services(MusicLibrary library, IIpodAccess? ipods, IRipEncoder? encoder, AppSettings settings, Action saveSettings,
        IUiServices ui, string folder, string temp, Action<string, Exception>? onError = null, CdPlaybackDrives? playback = null)
    {
        (settings.RipFolder, settings.RipFormat, settings.RipBitrate, settings.RipAccuracy) = (folder, null, null, null);
        (settings.RipFolderLayout, settings.RipEjectWhenDone, settings.RipAddToIpod) = (null, null, null);
        return new CdImportServices
        {
            Releases = new Names(lookupDelay),
            Covers = new CoverArt(lookupDelay),
            CoverSearch = new CoverChoices(lookupDelay),
            Ripper = new CdRipper(library, new Checksums(_samples, lookupDelay), encoder, ipods, temp),
            OpenDrive = _ => new Drive(this),
            Settings = settings,
            SaveSettings = saveSettings,
            WatchFolders = () => [],
            Ui = ui,
            PickFolder = _ => null,
            OnError = onError,
            Playback = playback ?? new(),
        };
    }

    // ---------- The disc ----------

    /// <summary>One note per song, slowly swelling and fading, with a quieter fifth that differs between left and right.</summary>
    private static uint[] MakeSamples()
    {
        var samples = new uint[Toc.LeadOutLba * CdAudio.SamplesPerSector];
        for (var song = 0; song < SongSectors.Length; song++)
        {
            var start = Toc.Tracks[song].StartLba * CdAudio.SamplesPerSector;
            var length = SongSectors[song] * CdAudio.SamplesPerSector;
            var step = 2 * Math.PI * Notes[song] / 44100;
            for (var i = 0; i < length; i++)
            {
                var level = 5000 * Math.Sin(Math.PI * i / length) * (0.75 + 0.25 * Math.Sin(2 * Math.PI * i / 44100 / 1.7));
                var note = Math.Sin(step * i);
                var left = (short)(level * (note + 0.3 * Math.Sin(step * 1.5 * i)));
                var right = (short)(level * (note + 0.3 * Math.Sin(step * 1.5 * i + 1)));
                samples[start + i] = (ushort)left | (uint)(ushort)right << 16;
            }
        }
        return samples;
    }

    private static ReadOnlySpan<byte> Song(uint[] samples, int index) => System.Runtime.InteropServices.MemoryMarshal.AsBytes(
        samples.AsSpan(Toc.Tracks[index].StartLba * CdAudio.SamplesPerSector, SongSectors[index] * CdAudio.SamplesPerSector));

    private sealed class Drive(PracticeCd cd) : ICdDrive
    {
        private bool _readWrongOnce;

        public DriveIdentity Identity { get; } = new("PRACTICE", "CD DRIVE", "1.0");
        public CdToc ReadToc() => Toc;
        /// <summary>The first release's names.</summary>
        public CdText? ReadCdText() => cd._cdText
            ? new CdText(Releases[0].Album, Releases[0].AlbumArtist, Releases[0].Tracks.ToDictionary(t => t.Number, t => new CdTextTrack(t.Title, "")))
            : null;
        public void Eject() => cd._watcher.TakeOut();

        public void ReadSectors(int lba, int count, Span<byte> into)
        {
            if (count > 1 && cd._blockDelay > TimeSpan.Zero) Thread.Sleep(cd._blockDelay);
            if (Dead >= lba && Dead < lba + count) throw new CdReadException(Dead, "The practice CD has a scratch here");
            var samples = cd._samples.Value;
            for (var i = 0; i < count * CdAudio.SamplesPerSector; i++)
            {
                var k = lba * CdAudio.SamplesPerSector + i - DriveOffset;
                BinaryPrimitives.WriteUInt32LittleEndian(into[(i * CdAudio.BytesPerSample)..], k >= 0 && k < samples.Length ? samples[k] : 0);
            }
            if (_readWrongOnce || WrongOnce < lba || WrongOnce >= lba + count) return;
            _readWrongOnce = true;
            into[(WrongOnce - lba) * CdAudio.SectorBytes + 100] ^= 0x5A;
        }
    }

    private readonly TimeSpan _blockDelay = blockDelay;
    private readonly bool _cdText = cdText;

    private sealed class PracticeWatcher : ICdWatcher
    {
        public IReadOnlyList<CdSeen> Current { get; private set; } = [new CdSeen(Root, Toc)];
        public event EventHandler? Changed;
        public void Start() { }
        public void LookAgainSoon() { }
        public void TakeOut()
        {
            Current = [];
            Changed?.Invoke(this, EventArgs.Empty);
        }
        public void Dispose() { }
    }

    // ---------- The look-ups ----------

    private sealed class Names(TimeSpan delay) : IReleaseLookup
    {
        public async Task<ReleaseLookupResult> LookupAsync(CdToc toc, CancellationToken ct)
        {
            await Task.Delay(delay, ct).ConfigureAwait(false);
            return new ReleaseLookupResult(Releases, false);
        }
    }

    /// <summary>Three made-up releases of the same CD: the first, a later one with other titles, and a compilation.</summary>
    public static IReadOnlyList<ReleaseChoice> Releases { get; } =
    [
        Release(1, "Five Quiet Tones", "The Sine Waves", 1998, "Electronic", "US", null, false,
            [("Morning C", null), ("E, Slowly", null), ("The Long Way Round to G", null), ("Tuning Up", null), ("High C Goodnight", null)]),
        Release(2, "Five Quiet Tones", "The Sine Waves", 2009, "Electronic", "GB", "remastered", false,
            [("Morning C (Remastered)", null), ("E, Slowly (Remastered)", null), ("The Long Way Round to G (Remastered)", null), ("Tuning Up (Remastered)", null), ("High C Goodnight (Remastered)", null)]),
        Release(3, "Tones for Every Room", "Various Artists", 2001, "Ambient", "DE", null, true,
            [("Morning C", "The Sine Waves"), ("E, Slowly", "Low Pass"), ("The Long Way Round to G", "Square & Sons"), ("Tuning Up", "The Sine Waves"), ("High C Goodnight", "Nora Overtone")]),
    ];

    private static ReleaseChoice Release(int n, string album, string artist, int year, string genre, string country, string? about, bool compilation,
        (string Title, string? Artist)[] songs) =>
        new($"00000000-0000-4000-8000-00000000000{n}", album, artist, year, genre, 1, 1,
            songs.Select((s, i) => new ReleaseTrack(i + 1, s.Title, s.Artist ?? artist)).ToList(), compilation, Country: country, Disambiguation: about);

    private sealed class CoverArt(TimeSpan delay) : ICoverLookup
    {
        public async Task<byte[]?> FrontCoverAsync(string releaseId, CancellationToken ct, string? releaseGroupId = null)
        {
            await Task.Delay(delay, ct).ConfigureAwait(false);
            return Cover(releaseId[^1] - '0');
        }
    }

    /// <summary>Every made-up release's cover, whatever is asked for.</summary>
    /// <summary>Made-up covers for "Look Up Album Art…" in the practice mode.</summary>
    public static ICoverSearch MadeUpCovers(TimeSpan delay) => new CoverChoices(delay);

    private sealed class CoverChoices(TimeSpan delay) : ICoverSearch
    {
        public async Task<bool> SearchAsync(CoverQuestion question, Action<CoverFound> found, CancellationToken ct)
        {
            for (var i = 0; i < Releases.Count; i++)
            {
                await Task.Delay(delay, ct).ConfigureAwait(false);
                found(new CoverFound(Cover(i + 1), Releases[i].Description));
            }
            return true;
        }
    }

    private sealed class Checksums(Lazy<uint[]> samples, TimeSpan delay) : IAccurateRipLookup
    {
        public async Task<ArLookupResult> LookupAsync(CdToc toc, CancellationToken ct)
        {
            await Task.Delay(delay, ct).ConfigureAwait(false);
            var tracks = SongSectors.Select((_, i) => i + 1 is FixedSong or UnknownSong
                ? new DbarTrack(0, 0, 0)
                : new DbarTrack(12 + 7 * i, AccurateRip.Crc(Song(samples.Value, i), i, SongSectors.Length).V1, 0)).ToList();   // v1: the offset finder needs it
            return new ArLookupResult(ArLookupStatus.Found, new DbarResponse([new DbarPressing(1, 2, 3, tracks)]));
        }
    }

    // ---------- The cover ----------

    private const int CoverSize = 600;

    /// <summary>A PNG: rings like a sound wave's, in one colour per release.</summary>
    internal static byte[] Cover(int release)
    {
        var (r, g, b) = release switch { 1 => (38, 94, 120), 2 => (122, 62, 84), _ => (72, 104, 66) };
        using var raw = new MemoryStream();
        using (var z = new ZLibStream(raw, CompressionLevel.Optimal, leaveOpen: true))
        {
            var row = new byte[1 + CoverSize * 3];
            for (var y = 0; y < CoverSize; y++)
            {
                for (var x = 0; x < CoverSize; x++)
                {
                    var far = Math.Sqrt(Math.Pow(x - CoverSize * 0.5, 2) + Math.Pow(y - CoverSize * 0.62, 2));
                    var light = 0.75 + 0.45 * Math.Cos(far / 14) * Math.Exp(-far / 260);
                    row[1 + x * 3] = (byte)Math.Clamp(r * light + 20, 0, 255);
                    row[2 + x * 3] = (byte)Math.Clamp(g * light + 20, 0, 255);
                    row[3 + x * 3] = (byte)Math.Clamp(b * light + 20, 0, 255);
                }
                z.Write(row);
            }
        }
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, CoverSize);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), CoverSize);
        (header[8], header[9]) = (8, 2);   // 8 bits per colour, RGB
        using var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        Chunk(png, "IHDR"u8, header);
        Chunk(png, "IDAT"u8, raw.ToArray());
        Chunk(png, "IEND"u8, []);
        return png.ToArray();
    }

    private static void Chunk(Stream png, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        png.Write(number);
        png.Write(type);
        png.Write(data);
        BinaryPrimitives.WriteUInt32BigEndian(number, ~Crc32(Crc32(uint.MaxValue, type), data));
        png.Write(number);
    }

    private static uint Crc32(uint crc, ReadOnlySpan<byte> bytes)
    {
        foreach (var x in bytes)
        {
            crc ^= x;
            for (var bit = 0; bit < 8; bit++) crc = (crc & 1) != 0 ? crc >> 1 ^ 0xEDB88320 : crc >> 1;
        }
        return crc;
    }
}

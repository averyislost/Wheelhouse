using System.Collections.Concurrent;
using Wheelhouse.Cd;
using Wheelhouse.Core.Conversion;
using Wheelhouse.Core.Library;
using Wheelhouse.Core.Tags;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.Presentation.Cd;

/// <summary>What is happening to a song (<see cref="RipUpdate.Step"/>).</summary>
public static class RipSteps
{
    public const string Reading = "Reading";
    public const string Converting = "Converting";
    /// <summary>Read, and waiting until the drive's read offset is known.</summary>
    public const string Waiting = "Waiting";
    public const string Done = "Done";
}

/// <summary>
/// Imports songs from a CD: reads each ticked song, corrects the drive's read offset, checks it against the CUETools Database,
/// converts and tags it, puts it in the music folder and adds it to the library.
/// <para><b>Pipeline.</b> One task reads the disc while this run's thread converts the songs already read. Reading stays
/// at most <see cref="SongsAhead"/> songs ahead of writing them to temp files, which keeps memory to a few songs' samples
/// (careful reading compares two copies of a song, and finishing a song that waited loads it once more).</para>
/// <para><b>Drive offset.</b> When it isn't known and the CUETools Database knows the disc, it is looked for in the songs as they
/// are read. Until two songs agree on it, the samples wait in temp files; then they are cut at the offset and finished
/// without reading the disc again. If it can't be found, they are saved as the drive read them, "Not checked". A saved
/// offset is in doubt until a song matches at it: songs that don't match wait in the same way. If two of them agree on
/// another offset first, that one is used instead; if a song matches at the saved one after all, or the disc ends, the
/// waiting songs are finished at the saved offset. Every song read goes on voting, and only at the end is an offset
/// handed over: when it is the only one that fits and no song matched at the saved one. Whether it is saved for the
/// drive is decided by <see cref="RipSettings.OffsetFound"/>.</para>
/// <para><b>Stop</b> (and a disc or drive that goes away) discards the song being read or converted and those read
/// ahead. Songs that were only waiting for the offset are finished, as if the disc had ended: reading them was the slow
/// part. An offset already certain is still handed over.</para>
/// <para>One import per drive at a time; the caller sees to that.</para>
/// </summary>
public sealed class CdRipper(MusicLibrary library, ICtdbLookup ctdb, IRipEncoder? encoder,
    IIpodAccess? ipods = null, string? tempRoot = null)
{
    public const string ConverterMissing = "The converter (ffmpeg) isn't included in this copy of Wheelhouse, so CDs can't be imported.";
    public const string DiscRemoved = "The CD was taken out, so the import stopped. Finished songs are kept.";
    public const string DriveUnplugged = "The CD drive was disconnected, so the import stopped. Finished songs are kept.";
    public const string OtherDisc = "The CD in the drive has changed. Nothing was imported.";
    public const string CouldNotEject = "The songs were imported, but the CD couldn't be ejected.";

    /// <summary>False: ffmpeg isn't there, and every import is refused with <see cref="ConverterMissing"/>.</summary>
    public bool CanConvert => encoder is not null;

    public const string KeptExisting = "it couldn't be read cleanly, so the existing file was kept";
    public const string CouldNotReplace = "the existing file couldn't be replaced (it may be playing or open)";
    public const string NothingReadable = "nothing of it could be read from the CD";

    /// <summary>Songs being read, or read but not yet written to a temp file.</summary>
    private const int SongsAhead = 2;

    private const string WorkPrefix = "wheelhouse-rip-";
    /// <summary>A file in the work folder, held open while its import runs (<see cref="DeleteAbandoned"/>).</summary>
    private const string InUse = "in-use";

    /// <summary>An existing file was replaced (its path; on a background thread, before the library hears of it): whatever
    /// is remembered about the old one, such as its cover, is out of date.</summary>
    public Action<string>? FileReplaced { get; init; }

    /// <summary>Whether a file or folder has this name (the tests change it to take a name at the last moment).</summary>
    internal Func<string, bool> FileExists { get; set; } = Path.Exists;

    /// <summary>Runs the import on background threads. Cancelling <paramref name="ct"/> is Stop: the result then has
    /// <see cref="RipResult.Stopped"/> and nothing is thrown. <paramref name="progress"/> is called on those threads, one
    /// call at a time. Only something unforeseen throws, after the reading has ended and the temp files are gone.</summary>
    public Task<RipResult> RunAsync(RipRequest request, IProgress<RipUpdate>? progress, CancellationToken ct) =>
        Task.Run(() => Run(request, progress, ct), CancellationToken.None);

    private RipResult Run(RipRequest request, IProgress<RipUpdate>? progress, CancellationToken ct)
    {
        if (encoder is null) return RipResult.Refuse(ConverterMissing);
        if (ct.IsCancellationRequested) return new RipResult([], true, null);
        var songs = request.Songs.DistinctBy(s => s.Number).OrderBy(s => s.Number).ToList();
        if (songs.Count == 0) return RipResult.Refuse("No songs are ticked.");
        if (songs.FirstOrDefault(s => !request.Toc.AudioTracks.Any(a => a.Number == s.Number)) is { } notAudio)
            return RipResult.Refuse($"Track {notAudio.Number} isn't a song on this CD.");
        if (WhyFolderUnusable(request, songs) is { } folderProblem) return RipResult.Refuse(folderProblem);
        if (WhyDiscUnusable(request) is { } discProblem) return RipResult.Refuse(discProblem);

        var temp = tempRoot ?? Path.GetTempPath();
        DeleteAbandoned(temp);
        var work = Path.Combine(temp, WorkPrefix + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            FileStream inUse;
            try
            {
                Directory.CreateDirectory(work);
                inUse = new FileStream(Path.Combine(work, InUse), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return RipResult.Refuse("The temporary folder can't be used: " + Reason(e) + "."); }
            using (inUse) return new Import(this, encoder, request, songs, work, progress, ct).Run();
        }
        finally { DeleteFolder(work); }
    }

    /// <summary>Deletes the work folders that imports left behind when Wheelhouse or the PC crashed (they can hold a whole
    /// CD). Only folders with exactly our kind of name, and only when their import has surely ended: nobody has its
    /// <see cref="InUse"/> file open, or that file isn't there and the folder is over a day old (an import makes the
    /// file right after the folder). What can't be deleted stays for next time.</summary>
    private static void DeleteAbandoned(string temp)
    {
        try
        {
            foreach (var folder in new DirectoryInfo(temp).GetDirectories(WorkPrefix + "*"))
            {
                var id = folder.Name[WorkPrefix.Length..];
                if (id.Length != 8 || !id.All(char.IsAsciiHexDigit) || folder.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                if (Abandoned(folder)) DeleteFolder(folder.FullName);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }

        static bool Abandoned(DirectoryInfo folder)
        {
            var marker = Path.Combine(folder.FullName, InUse);
            if (!File.Exists(marker)) return folder.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1);
            try
            {
                using (new FileStream(marker, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }
    }

    private static string? WhyFolderUnusable(RipRequest request, List<RipSong> songs)
    {
        if (string.IsNullOrWhiteSpace(request.Folder) || !Path.IsPathFullyQualified(request.Folder)) return "Choose a folder to import into.";
        try
        {
            foreach (var song in songs) RipNaming.PathFor(request.Folder, Names.For(request, song).FileInfo, request.Format, request.Layout);
            Directory.CreateDirectory(request.Folder);
            var probe = PartName(request.Folder);
            File.WriteAllBytes(probe, [0]);
            File.Delete(probe);
            return null;
        }
        catch (PathTooLongException) { return $"The folder \"{request.Folder}\" is too deep to save songs in. Choose another folder."; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return $"Songs can't be saved in \"{request.Folder}\". Choose another folder.";
        }
    }

    /// <summary>The names come from the disc the page looked up: another one in the drive must not get them.</summary>
    private static string? WhyDiscUnusable(RipRequest request)
    {
        try
        {
            return request.Drive.ReadToc().IsSameDisc(request.Toc) ? null : OtherDisc;
        }
        catch (CdReadException e)
        {
            return e.Kind switch
            {
                CdReadErrorKind.NoDisc => "There isn't a CD in the drive, or it was changed.",
                CdReadErrorKind.DriveGone => "The CD drive isn't connected.",
                _ => "The CD couldn't be read.",
            };
        }
    }

    /// <summary>
    /// A song's result from how it was read and what the CUETools Database says. A match is Accurate, even with sectors that were
    /// hard to read or couldn't be read for certain: the checksum confirms the audio. It says nothing about the start of
    /// the disc's first song and the end of its last one (<see cref="Ctdb.CountedRange"/>), so a bad sector there
    /// still counts. A song that only matches some samples earlier or later is Accurate too: the database counts shifted
    /// pressings of a disc in one entry, so that is the same audio. Without a match, bad sectors count first. Where nothing could confirm the copy, "Fixed" is shown
    /// rather than "Not in CUETools Database" or "Not checked", because it is about this song. Only sectors that the song's
    /// own samples come from count, not the others read around it.
    /// </summary>
    /// <param name="pcm">The song cut at <paramref name="offset"/> (at 0 when it isn't known).</param>
    /// <param name="noOffset">Why there is no offset, for <see cref="RipStatus.NotChecked"/>.</param>
    internal static RipStatus StatusOf(TrackAudio audio, ReadOnlySpan<byte> pcm, TrackPlace place, RipAccuracy accuracy,
        CtdbLookupResult lookup, int? offset, string noOffset)
    {
        static RipStatus Bad(int sectors) => RipStatus.CouldNotReadCleanly(sectors == 1 ? "1 bad sector" : $"{sectors} bad sectors");
        var cut = offset ?? 0;
        RipStatus unconfirmed;
        if (!accuracy.IsChecked()) unconfirmed = RipStatus.NotChecked(RipStatus.FastOnly);
        else if (lookup.Status == CtdbLookupStatus.Unavailable) unconfirmed = RipStatus.NotChecked(RipStatus.Offline);
        else if (lookup is not { Status: CtdbLookupStatus.Found, Response: { } known } || !known.Knows(place.Index))
            unconfirmed = RipStatus.NotInDatabase;
        else if (offset is null) unconfirmed = RipStatus.NotChecked(noOffset);
        else if (Confirm(audio, pcm, place, known, cut) is { } match)
        {
            var (from, to) = Ctdb.CountedRange(audio.TrackSamples, place);   // 1-based, both counted
            var unseen = audio.FlawsIn(cut, 0, from - 1 + match.Shift).Concat(audio.FlawsIn(cut, Math.Max(0, to + match.Shift))).Where(f => f.IsBad).Distinct().Count();
            return unseen == 0 ? RipStatus.Accurate(match.Confidence) : Bad(unseen);
        }
        // One copy that differs says nothing about which of the two is damaged.
        else if (!known.IsSureOf(place.Index)) unconfirmed = RipStatus.NotChecked(RipStatus.TooFewCopies);
        else unconfirmed = RipStatus.CouldNotReadCleanly("it doesn't match the CUETools Database");

        var flaws = audio.FlawsIn(cut);
        if (flaws.Count(f => f.IsBad) is > 0 and var bad) return Bad(bad);
        return flaws.Count > 0 && unconfirmed.Kind != RipStatusKind.CouldNotReadCleanly ? RipStatus.Fixed : unconfirmed;
    }

    /// <summary>How many copies in the database are the same as this one, and how many samples later than
    /// <paramref name="cut"/> they match: 0 if they can, else where most of them do. Null when they match nowhere.</summary>
    private static (int Confidence, int Shift)? Confirm(TrackAudio audio, ReadOnlySpan<byte> pcm, TrackPlace place, CtdbResponse known, int cut)
    {
        if (Ctdb.Match(Ctdb.Crc(pcm, place), known, place.Index) is { } confidence) return (confidence, 0);
        return OffsetFinder.Search(audio, place, known).GroupBy(c => c.Offset)
            .Select(g => ((int Confidence, int Shift)?)(g.Sum(c => c.Confidence), g.Key - cut))
            .OrderByDescending(m => m!.Value.Confidence).ThenBy(m => Math.Abs(m!.Value.Shift)).FirstOrDefault();
    }

    /// <summary>A file name the library scanner ignores (its ending isn't a music file's).</summary>
    private static string PartName(string folder) => Path.Combine(folder, "~" + Guid.NewGuid().ToString("N")[..8] + ".part");

    /// <summary>A short reason for the Status column, without paths.</summary>
    private static string Reason(Exception e) => e switch
    {
        RipEncodeException => e.Message,
        PathTooLongException => "the folder is too deep",
        UnauthorizedAccessException => "Windows didn't allow writing there",
        IOException when (e.HResult & 0xFFFF) is 112 or 39 => "the disk is full",   // ERROR_DISK_FULL, ERROR_HANDLE_DISK_FULL
        IOException => "the file couldn't be written",
        _ => "something went wrong",
    };

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static void DeleteFolder(string path)
    {
        try { Directory.Delete(path, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>A song's names with the blank ones filled in, the same for its tags and its file.</summary>
    private sealed record Names(string Title, string Artist, string AlbumArtist, string Album, RipTrackInfo FileInfo)
    {
        public static Names For(RipRequest r, RipSong song) => For(song, r.AlbumArtist, r.Album, r.Year, r.Compilation, r.DiscNumber, r.DiscCount);

        public static Names For(RipSong song, string ofAlbum, string onAlbum, int year, bool compilation, int discNumber, int discCount)
        {
            static string Or(string? text, string fallback) => string.IsNullOrWhiteSpace(text) ? fallback : text.Trim();
            var title = Or(song.Title, $"Track {song.Number:00}");
            var artist = Or(song.Artist, Or(ofAlbum, "Unknown Artist"));
            var albumArtist = Or(ofAlbum, compilation ? "Various Artists" : artist);
            var album = Or(onAlbum, "Unknown Album");
            return new Names(title, artist, albumArtist, album,
                new RipTrackInfo(albumArtist, album, title, song.Number, discNumber, discCount, compilation, year));
        }
    }

    /// <summary>What a song's file is named after, as an import would do it (for the page's example).</summary>
    internal static RipTrackInfo FileInfoFor(RipSong song, string albumArtist, string album, int year, bool compilation, int discNumber, int discCount) =>
        Names.For(song, albumArtist, album, year, compilation, discNumber, discCount).FileInfo;

    /// <summary>Progress over the whole import: reading is 80% of it, converting 20%, by the songs' lengths. Calls the
    /// page one at a time, with a fraction that never goes back, and at most about 100 times a song while reading.</summary>
    private sealed class Meter(RipRequest request, List<RipSong> songs, IProgress<RipUpdate>? progress)
    {
        private const double ReadShare = 0.8;
        private readonly object _lock = new();
        private readonly Dictionary<int, double> _read = songs.ToDictionary(s => s.Number, _ => 0.0);
        private readonly HashSet<int> _finished = [];
        private readonly double _total = songs.Sum(s => (double)request.Toc.LengthSectors(s.Number));
        private double _fraction;

        /// <summary>The page's callback threw: that isn't the song's fault, so it ends the import.</summary>
        public bool Broken { get; private set; }

        public void Read(int song, double fraction)
        {
            lock (_lock)
            {
                if (fraction > 0 && fraction < 1 && fraction - _read[song] < 0.01) return;
                _read[song] = Math.Max(_read[song], fraction);
                Send(song, RipSteps.Reading, _read[song], null);
            }
        }

        public void Step(int song, string step) { lock (_lock) Send(song, step, 0, null); }

        public void Waiting(RipTrackResult result) { lock (_lock) Send(result.Number, RipSteps.Waiting, 0, result); }

        public void Finished(RipTrackResult result)
        {
            lock (_lock)
            {
                _read[result.Number] = 1;
                _finished.Add(result.Number);
                Send(result.Number, RipSteps.Done, 1, result);
            }
        }

        public void End() { lock (_lock) { _fraction = 1; Send(songs[^1].Number, RipSteps.Done, 1, null); } }

        private void Send(int song, string step, double songFraction, RipTrackResult? finished)
        {
            var done = songs.Sum(s => request.Toc.LengthSectors(s.Number) * (ReadShare * _read[s.Number] + (_finished.Contains(s.Number) ? 1 - ReadShare : 0)));
            _fraction = Math.Max(_fraction, Math.Min(done / _total, 1));
            try { progress?.Report(new RipUpdate(song, step, _fraction, finished, songFraction)); }
            catch { Broken = true; throw; }
        }
    }

    private sealed class SongProgress(Meter meter, int song) : IProgress<double>
    {
        public void Report(double value) => meter.Read(song, value);
    }

    /// <summary>A song that was read. <see cref="Take"/> gives up its samples, so the memory is freed once they are in a file.</summary>
    private sealed class ReadSong(RipSong song, TrackAudio audio)
    {
        private TrackAudio? _audio = audio;
        public RipSong Song => song;
        public TrackAudio Take() => Interlocked.Exchange(ref _audio, null) ?? throw new InvalidOperationException("The samples were already taken.");
    }

    /// <summary>A song waiting for the offset: its samples with their margins are in <see cref="File"/>.</summary>
    private sealed record HeldSong(RipSong Song, string File, int MarginSectors, IReadOnlyList<FlawedSector> Flaws);

    /// <summary>One run.</summary>
    private sealed class Import
    {
        private readonly CdRipper _ripper;
        private readonly IRipEncoder _encoder;
        private readonly RipRequest _request;
        private readonly List<RipSong> _songs;
        private readonly string _work;
        private readonly Meter _meter;
        private readonly CancellationTokenSource _stop;      // Stop, the disc going away, or a problem on either side
        private readonly IReadOnlyList<CdTrack> _audioTracks;
        private readonly SemaphoreSlim _memory = new(SongsAhead);
        private readonly BlockingCollection<ReadSong> _queue = new();
        private readonly List<RipTrackResult> _results = [];
        private readonly List<HeldSong> _held = [];
        private readonly OffsetVotes _votes = new();
        private CtdbLookupResult? _lookup;
        private readonly int? _saved;                        // the offset saved for the drive
        private int? _offset;                                // the one in use
        private bool _savedFits;                             // a song of this disc matched at _saved
        private bool _voting;                                // this disc can show the offset (CanFindOffset)
        private string? _message;                            // written by the reader before it ends
        private Exception? _readerProblem;

        public Import(CdRipper ripper, IRipEncoder encoder, RipRequest request, List<RipSong> songs, string work, IProgress<RipUpdate>? progress, CancellationToken ct)
        {
            (_ripper, _encoder, _request, _songs, _work) = (ripper, encoder, request, songs, work);
            _meter = new Meter(request, songs, progress);
            _stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _audioTracks = request.Toc.AudioTracks;
            _offset = _saved = request.KnownOffset is { } o && RipSettings.IsUsable(o) ? o : null;
        }

        /// <summary>The offset isn't known, or the saved one hasn't matched a song yet: songs wait.</summary>
        private bool InDoubt => _voting && !_savedFits && _offset == _saved;

        public RipResult Run()
        {
            var lookup = _request.Accuracy.IsChecked() ? LookUpAsync() : Task.FromResult(new CtdbLookupResult(CtdbLookupStatus.Unavailable));
            var reader = Task.Run(ReadAll, CancellationToken.None);
            try
            {
                foreach (var read in _queue.GetConsumingEnumerable()) Process(read, lookup);
                FinishHeld(_stop.IsCancellationRequested ? RipStatus.OffsetNotKnownYet : RipStatus.OffsetNotFound);
            }
            catch
            {
                _stop.Cancel();
                throw;
            }
            finally
            {
                reader.Wait();   // it never throws; it ends at the next block once stopped
            }
            if (_readerProblem is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(_readerProblem);

            var foundOffset = HandOverOffset();
            var results = _results.OrderBy(r => r.Number).ToList();
            if (_stop.IsCancellationRequested) return new RipResult(results, true, _message, foundOffset, SavedOffsetFits: _savedFits);
            var updated = 0;
            var ejected = false;
            if (results.Any(r => r.LibraryId is not null))
            {
                if (_request.AddToIpod) updated = AddToIpods(results);
                if (_request.EjectWhenDone) ejected = Eject();
            }
            _meter.End();
            return new RipResult(results, false, _message, foundOffset, false, updated, ejected, _savedFits);
        }

        /// <summary>Gives the page the offset to save, once every song has voted. Not while there is any doubt: a wrong
        /// one would spoil the next discs, and another disc can still show it.</summary>
        private int? HandOverOffset()
        {
            if (_savedFits || _votes.Certain is not { } offset) return null;
            try { _request.OnOffsetFound?.Invoke(_request.Drive.Identity.Key, offset); }
            catch (Exception) { }   // couldn't be saved: it is found again next time
            return offset;
        }

        private async Task<CtdbLookupResult> LookUpAsync()
        {
            try { return await _ripper.Database.LookupAsync(_request.Toc, _stop.Token).ConfigureAwait(false); }
            catch (Exception) { return new CtdbLookupResult(CtdbLookupStatus.Unavailable); }   // a stopped import doesn't use it
        }

        // ---- reading (its own task) ----

        private void ReadAll()
        {
            try
            {
                foreach (var song in _songs)
                {
                    _memory.Wait(_stop.Token);
                    _meter.Read(song.Number, 0);
                    _queue.Add(new ReadSong(song, SecureReader.ReadTrack(_request.Drive, _request.Toc, song.Number, _request.Accuracy,
                        new SongProgress(_meter, song.Number), _stop.Token)));
                }
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
            catch (CdReadException e) when (e.Kind is CdReadErrorKind.NoDisc or CdReadErrorKind.DriveGone)
            {
                _message = e.Kind == CdReadErrorKind.NoDisc ? DiscRemoved : DriveUnplugged;
                _stop.Cancel();
            }
            catch (Exception e)
            {
                _readerProblem = e;
                _stop.Cancel();
            }
            finally { _queue.CompleteAdding(); }
        }

        // ---- the rest (this run's thread) ----

        private void Process(ReadSong read, Task<CtdbLookupResult> lookup)
        {
            string? wav = null;
            RipStatus? status = null;
            var song = read.Song;
            try
            {
                if (_lookup is null)
                {
                    if (!_stop.IsCancellationRequested)
                        try { lookup.Wait(_stop.Token); } catch (OperationCanceledException) { }
                    if (_stop.IsCancellationRequested) return;
                    _lookup = lookup.Result;
                    _voting = _request.Accuracy.IsChecked() && CanFindOffset();
                }
                var audio = read.Take();
                if (audio.NothingRead)
                {
                    if (!_stop.IsCancellationRequested) Add(new RipTrackResult(song.Number, null, RipStatus.Failed(NothingReadable)));
                    return;
                }
                if (_voting && !_savedFits) Vote(audio, PlaceOf(song.Number));
                if (InDoubt) Hold(song, audio);
                else if (_stop.IsCancellationRequested) return;
                else (wav, status) = WriteWav(song, audio, RipStatus.OffsetNotFound);
            }
            catch (Exception e) when (CanCarryOn(e))
            {
                Failed(song, e);
                return;
            }
            finally { _memory.Release(); }

            if (InDoubt && _votes.Found is { } offset) _offset = offset;
            if (InDoubt) _meter.Waiting(new RipTrackResult(song.Number, null, RipStatus.NotChecked(RipStatus.OffsetNotKnownYet)));
            else FinishHeld("");
            if (wav is not null) Convert(song, wav, status!, _stop.Token);
        }

        /// <summary>What a song says about the offset. A checksum that matches is evidence whatever the read was like, so
        /// songs with bad sectors vote too. A match at the saved offset settles it: that one is right, also when another
        /// was used until now.</summary>
        private void Vote(TrackAudio audio, TrackPlace place)
        {
            var known = _lookup!.Response!;
            if (_saved is { } saved && Ctdb.Match(Ctdb.Crc(audio.Cut(saved), place), known, place.Index) is not null)
            {
                _savedFits = true;
                _offset = saved;
            }
            else _votes.Add(place.Index, OffsetFinder.Search(audio, place, known));
        }

        /// <summary>Two ticked songs must agree on the offset within one entry. When the CUETools Database's results for this
        /// disc can't give that, nothing is kept waiting.</summary>
        private bool CanFindOffset() =>
            _lookup is { Status: CtdbLookupStatus.Found, Response: { } known }
            && known.Entries.Any(e => e.Confidence >= OffsetVotes.MinConfidence
                && _songs.Select(s => PlaceOf(s.Number).Index).Count(i => i < e.TrackCrcs.Count && e.TrackCrcs[i] != 0) >= OffsetVotes.TracksNeeded);

        private void Hold(RipSong song, TrackAudio audio)
        {
            var file = Path.Combine(_work, $"{song.Number:00}.samples");
            File.WriteAllBytes(file, audio.SamplesWithMargin);
            _held.Add(new HeldSong(song, file, audio.MarginSectors, audio.FlawedSectors));
        }

        /// <summary>Finishes the songs that waited for the offset, at the one now in use, also after Stop.</summary>
        private void FinishHeld(string noOffset)
        {
            foreach (var held in _held)
            {
                string wav;
                RipStatus status;
                try
                {
                    var audio = new TrackAudio(File.ReadAllBytes(held.File), held.MarginSectors, held.Flaws);
                    (wav, status) = WriteWav(held.Song, audio, noOffset);
                }
                catch (Exception e) when (CanCarryOn(e))
                {
                    Failed(held.Song, e);
                    continue;
                }
                finally { TryDelete(held.File); }
                Convert(held.Song, wav, status, CancellationToken.None);
            }
            _held.Clear();
        }

        private (string Wav, RipStatus Status) WriteWav(RipSong song, TrackAudio audio, string noOffset)
        {
            var pcm = audio.Cut(_offset ?? 0);
            var status = StatusOf(audio, pcm, PlaceOf(song.Number), _request.Accuracy, _lookup!, _offset, noOffset);
            var wav = Path.Combine(_work, $"{song.Number:00}.wav");
            try { WavFile.Write(wav, pcm); }
            catch { TryDelete(wav); throw; }
            return (wav, status);
        }

        /// <summary>WAV → the import format → tags → the music folder → the library. Cancelled: nothing is left of it.</summary>
        private void Convert(RipSong song, string wav, RipStatus status, CancellationToken ct)
        {
            var made = Path.Combine(_work, $"{song.Number:00}{_request.Format.Extension}");
            RipTrackResult result;
            string? path = null;
            try
            {
                if (ct.IsCancellationRequested) return;
                var replaces = _request.Overwrite?.GetValueOrDefault(song.Number);
                // The file that is there may well be a better copy.
                if (replaces is not null && status.Kind == RipStatusKind.CouldNotReadCleanly) throw new RipEncodeException(KeptExisting);
                _meter.Step(song.Number, RipSteps.Converting);
                var names = Names.For(_request, song);
                var ms = (new FileInfo(wav).Length - WavFile.HeaderBytes) / CdAudio.BytesPerSample * 1000 / 44100;
                _encoder.Encode(wav, made, _request.Format, ct);
                _encoder.Tag(made, TagsFor(song, names));
                var track = TagReader.Read(made);
                if (track.ReadFailed) throw new RipEncodeException("the converted file couldn't be read back");
                if (Math.Abs(track.DurationMs - ms) > FfmpegConverter.LengthTolerance(ms)) throw new RipEncodeException("the converted file has the wrong length");
                if (ct.IsCancellationRequested) return;

                path = replaces is not null ? Replace(made, replaces)
                    : Place(made, RipNaming.PathFor(_request.Folder, names.FileInfo, _request.Format, _request.Layout));
                if (replaces is not null) _ripper.FileReplaced?.Invoke(path);
                // With the final file's size and time, the folder watcher finds nothing new when it notices the file.
                var file = new FileInfo(path);
                (track.Path, track.FileSize, track.FileModifiedUtc) = (path, file.Length, file.LastWriteTimeUtc);
                _ripper.Library.AddOrUpdateFromScan([track]);
                result = new RipTrackResult(song.Number, path, status, _ripper.Library.GetByPath(path)?.Id);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception e) when (CanCarryOn(e))
            {
                // Something listening to the library may break after the song was added: then it is imported all the same.
                if (path is null || _ripper.Library.GetByPath(path) is not { } added)
                {
                    Failed(song, e, path);
                    return;
                }
                result = new RipTrackResult(song.Number, path, status, added.Id);
            }
            finally
            {
                TryDelete(wav);
                TryDelete(made);
            }
            Add(result);
        }

        /// <summary>Moves a finished file to <paramref name="wanted"/>, or to a free name next to it; never over another
        /// file. It first goes to the folder under a name the scanner ignores, so the last step is a rename on one disk.</summary>
        private string Place(string made, string wanted)
        {
            var folder = Path.GetDirectoryName(wanted)!;
            Directory.CreateDirectory(folder);
            var part = PartName(folder);
            try
            {
                File.Move(made, part);
                for (var attempt = 1; ; attempt++)
                {
                    var path = RipNaming.MakeUnique(wanted, _ripper.FileExists);
                    try
                    {
                        File.Move(part, path, overwrite: false);
                        return path;
                    }
                    catch (IOException) when (attempt < 20 && Path.Exists(path)) { }   // taken in the meantime: another name
                }
            }
            catch
            {
                TryDelete(part);
                throw;
            }
        }

        /// <summary>Puts a finished file in the place of <paramref name="existing"/>, which stays whole until the last step
        /// (a rename on one disk), and altogether if that step isn't possible.</summary>
        private static string Replace(string made, string existing)
        {
            var folder = Path.GetDirectoryName(existing)!;
            Directory.CreateDirectory(folder);
            var part = PartName(folder);
            try
            {
                File.Move(made, part);
                try { File.Move(part, existing, overwrite: true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new RipEncodeException(CouldNotReplace); }
                return existing;
            }
            catch
            {
                TryDelete(part);
                throw;
            }
        }

        private ImportTags TagsFor(RipSong song, Names names)
        {
            var release = _request.Release;
            var track = release?.TrackFor(song.Number);
            return new ImportTags(names.Title, names.Artist, names.AlbumArtist, names.Album, song.Number, _audioTracks[^1].Number,
                _request.DiscNumber, _request.DiscCount, _request.Year, _request.Genre, _request.Compilation, _request.Cover,
                release is { ReleaseId.Length: > 0 } ? release.ReleaseId : null, release?.ReleaseGroupId, release?.AlbumArtistId, track?.ArtistId, track?.RecordingId, release?.DiscId);
        }

        private void Failed(RipSong song, Exception e, string? path = null) => Add(new RipTrackResult(song.Number, path, RipStatus.Failed(Reason(e))));

        private void Add(RipTrackResult result)
        {
            _results.Add(result);
            _meter.Finished(result);
        }

        /// <summary>A problem with one song doesn't end the import, unless it is the page's callback that broke.</summary>
        private bool CanCarryOn(Exception e) => !_meter.Broken && e is not OutOfMemoryException;

        /// <summary>The song's place among the disc's audio tracks.</summary>
        private TrackPlace PlaceOf(int number)
        {
            for (var i = 0; i < _audioTracks.Count; i++) if (_audioTracks[i].Number == number) return Ctdb.PlaceOf(_request.Toc, i);
            throw new ArgumentOutOfRangeException(nameof(number));
        }

        // ---- after all songs ----

        /// <summary>Ticks the imported album on every iPod in Selected mode (one that gets the entire library needs nothing).</summary>
        private int AddToIpods(List<RipTrackResult> results)
        {
            if (_ripper.Ipods is not { } access) return 0;
            var keys = results.Select(r => r.LibraryId is { } id ? _ripper.Library.Get(id)?.AlbumKey : null).OfType<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            try { return access.AddAlbums(keys); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; }
        }

        private bool Eject()
        {
            try
            {
                _request.Drive.Eject();
                return true;
            }
            catch (Exception)   // the songs are safe: never more than a message
            {
                _message = CouldNotEject;
                return false;
            }
        }
    }

    private MusicLibrary Library => library;
    private ICtdbLookup Database => ctdb;
    internal IIpodAccess? Ipods => ipods;
}

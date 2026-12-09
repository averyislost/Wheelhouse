"""Build Wheelhouse's iTunesDB writer fixtures with iOpenPod (GPL-3.0-or-later, https://github.com/TheRealSavi/iOpenPod).

Usage (with iOpenPod's dependencies installed):
    python make_ipod_fixtures.py <iOpenPod src dir> <output dir>

Writes:
  mm-style.itdb            synthetic MediaMonkey-style database: datasets 1 + 3 only, no browse indexes,
                           unsigned. Every name is made up.
  mm-style.remove-3.itdb   iOpenPod's Library write removing track 3 (adds dataset 2 + master indexes)
  mm-style.remove-3-then-7-11.itdb   …then removing tracks 7 and 11 from that result (mirror path)
  mm-style.add-1.itdb      iOpenPod adding the song in songs-1.json (MP3, new composer)
  mm-style.add-3.itdb      …adding the three songs in songs-3.json (AAC/ALAC/WAV, playlists, shared composer, Unicode)
  mm-style.remove-3-then-add-1.itdb  …adding songs-1.json to remove-3's result (dataset 2 already present)
  mm-style.add-with-plays.itdb  …adding two copies of songs-1's song: one with plays/last played/skips/last skipped/lyrics, one plain
  play-counts.bin          synthetic iPod "Play Counts" file for mm-style (ratings, bookmarks, skips, played markers,
                           Finder's no-date marker, one extra trailing row)
  mm-style.merge.itdb      iOpenPod consuming play-counts.bin
  mm-style.merge-remove-3.itdb / mm-style.merge-add-1.itdb   …consumed in the same write as a removal / an add
  mm-style.update-*.itdb   iOpenPod editing songs already in mm-style (title, sort clear, album + album artist,
                           rating/plays/last played, Sound Check set and cleared, lyrics flag, several songs, a
                           replacement audio file, and the rating/plays edit together with play-counts.bin)
  mm-style.update-title-then-{rating,album,add-1,remove-3}.itdb   edits/add/remove starting from update-title's
                           result (a dataset-2 companion whose master has browse indexes dataset 3's lacks)
  mm-style.extra-ds{2,3}-index.itdb   update-title's result with an extra sort-0x1D index pair in only the dataset-2
                           (or only the dataset-3) master; …-then-remove-3 / …-then-add-1 are iOpenPod's writes from them
  mm-style.one-write-*.itdb   ONE iOpenPod write with several changes (one_write): remove 12 + add songs-1; remove 3 +
                           retitle 1 + add songs-1 + new playlist [2, new song]; delete "Empty" + new playlist; remove 12 +
                           new playlist; and "everything" (remove, retitle, new audio file, add 2, three playlist changes)
songs-*.json use the same format as Wheelhouse's `--ipod-add` (Track fields, "metadata", "encoding", "playlists").
All outputs are HASH58-signed with the fixture GUID 0123456789abcdef.
"""
import dataclasses
import json
import sys
from pathlib import Path

sys.path.insert(0, sys.argv[1])
out = Path(sys.argv[2])

from iPodDB.iTunesDB.builder.build_iTunesDB import new_iTunesDB, new_itunes_chunk, new_string_mhod  # noqa: E402
from iPodDB.iTunesDB.shared.chunk_defs.mhbd import MhbdHeader  # noqa: E402
from iPodDB.iTunesDB.shared.chunk_defs.mhip import DEFINITION as MHIP, MhipHeader  # noqa: E402
from iPodDB.iTunesDB.shared.chunk_defs.mhit import DEFINITION as MHIT, MhitHeader  # noqa: E402
from iPodDB.iTunesDB.shared.chunk_defs.mhlp import DEFINITION as MHLP  # noqa: E402
from iPodDB.iTunesDB.shared.chunk_defs.mhlt import DEFINITION as MHLT  # noqa: E402
from iPodDB.iTunesDB.shared.chunk_defs.mhsd import DEFINITION as MHSD, MhsdHeader  # noqa: E402
from iPodDB.iTunesDB.shared.chunk_defs.mhyp import DEFINITION as MHYP, MhypHeader  # noqa: E402
from iPodDB.iTunesDB.writer.write_iTunesDB import write_iTunesDB  # noqa: E402
from iPodDB.library import IPodLibrary  # noqa: E402
import struct  # noqa: E402

from iPodDB.library import PlaybackSidecar, Track, TrackMetadata  # noqa: E402
from iPodDB.library._playlist_writing import position_item  # noqa: E402
from iPodDB.library.media import AudioEncoding, prepared_audio  # noqa: E402
from iPodDB.library.playlists import Playlist, PlaylistEntry, playlist_entries  # noqa: E402
from iPodDB.library.writing import FileDependency, PreparedLyrics, WriteChecksum, WriteResources, WriteTarget  # noqa: E402
from iPodDB.shared.chunk import EmptyChunkHeader  # noqa: E402

GUID = bytes.fromhex("0123456789abcdef")

# (title, artist, album, album artist, genre, composer, disc, track, compilation, sort title)
SONGS = [
    ("The Opening", "The Zeta", "Alpha Album", "", "Alternative", "Ann Writer", 1, 1, 0, ""),
    ("Second Song", "The Zeta", "Alpha Album", "", "Alternative", "Ann Writer", 1, 2, 0, ""),
    ("Ænigma", "Æther Band", "Ænima Days", "", "Metal", "", 1, 3, 0, ""),
    ("straße", "Über Group", "Größe", "", "Krautrock", "Böhm", 1, 1, 0, ""),
    ("10 Seconds", "Thistle", "Numbers", "", "Pop", "", 2, 1, 0, ""),
    ("A Day", "an Artist", "A Collection", "Various Artists", "Pop", "", 1, 5, 1, ""),
    ("Day After", "Bee Sharp", "A Collection", "Various Artists", "Jazz", "", 1, 6, 1, "Day After, The"),
    ("ﬁne Ligature", "ＦｕｌｌＷｉｄｔｈ", "Ｗｉｄｅ", "", "J-Pop", "", 0, 0, 0, ""),
    ("Σίσυφος", "Ψάλτης", "Ελληνικά", "", "World", "", 1, 1, 0, ""),
    ("🎵 Emoji Track", "Ümlaut Ünited", "Symbols", "", "", "", 1, 1, 0, ""),
    ("zz Last", "zebra", "zoo", "", "alternative", "", 1, 9, 0, ""),
    ("Middle", "Mid", "Alpha Album", "The Zeta", "Alternative", "Ann Writer", 1, 3, 0, ""),
]


def track(i, song):
    title, artist, album, album_artist, genre, composer, disc, number, comp, sort_title = song
    header = MhitHeader(track_id=i, db_track_id=0x1000 + i, db_track_id_2=0x1000 + i, length=180000 + i,
                        track_number=number, disc_number=disc, compilation_flag=comp, filetype=0x4D503320,
                        media_type=1, size=4_000_000 + i, bitrate=256, year=2000 + i)
    children = [new_string_mhod(1, title), new_string_mhod(2, f":iPod_Control:Music:F0{i % 4}:T{i:03d}.mp3"),
                new_string_mhod(3, album), new_string_mhod(4, artist)]
    for kind, value in ((5, genre), (12, composer), (22, album_artist), (27, sort_title)):
        if value:
            children.append(new_string_mhod(kind, value))
    chunk = new_itunes_chunk(MHIT, header, children=tuple(children))
    return dataclasses.replace(chunk, generic_header=dataclasses.replace(chunk.generic_header, header_length=0x248),
                               raw_header=bytes(0x248))


def playlist(pid, name, ids, master=False):
    items = tuple(position_item(new_itunes_chunk(MHIP, MhipHeader(track_id=t, group_id=n)), n) for n, t in enumerate(ids))
    return new_itunes_chunk(MHYP, MhypHeader(master_flag=int(master), playlist_id=pid),
                            children=(new_string_mhod(1, name), *items))


tracks = [track(i + 1, s) for i, s in enumerate(SONGS)]
ids = [i + 1 for i in range(len(SONGS))]
lists = (playlist(0xAAAA, "Fixture iPod", ids, master=True),
         playlist(0xBBBB, "Mix ß & Æ", [3, 7, 11, 1]),
         playlist(0xCCCC, "Empty", []))
doc = new_iTunesDB(MhbdHeader(version=0x73, db_id=0x1234, db_persistent_id=0x5678), datasets=(
    new_itunes_chunk(MHSD, MhsdHeader(dataset_type=1), children=(new_itunes_chunk(MHLT, EmptyChunkHeader(), children=tuple(tracks)),)),
    new_itunes_chunk(MHSD, MhsdHeader(dataset_type=3), children=(new_itunes_chunk(MHLP, EmptyChunkHeader(), children=lists),)),
))
base = write_iTunesDB(doc)
(out / "mm-style.itdb").write_bytes(base)


def library(data, sidecar):
    lib = IPodLibrary(data)
    return lib.with_sidecars((PlaybackSidecar("Play Counts", sidecar),)) if sidecar else lib


def remove(data, remove_ids, sidecar=None):
    lib = library(data, sidecar)
    snap = lib.snapshot
    keep = tuple(t for t in snap.tracks if t.track_id not in remove_ids)
    pls = tuple(dataclasses.replace(p, entries=tuple(e for e in p.entries if e.track_id not in remove_ids)) for p in snap.playlists)
    draft = lib.begin_draft(dataclasses.replace(snap, tracks=keep, playlists=pls), delete_omissions=True)
    plan = lib.analyze(draft, WriteTarget(checksum=WriteChecksum.HASH58, firewire_guid=GUID))
    result = lib.prepare(plan, WriteResources(pending_playback_sidecars=False, file_inventory=()))
    if result.prepared is None:
        raise SystemExit(f"iOpenPod refused: {result.issues}")
    return result.prepared.itunes


def add(data, songs_file, sidecar=None):
    lib = library(data, sidecar)
    snap = lib.snapshot
    # songs_file: a songs-*.json name, or a list of track dicts in that format.
    spec = {"tracks": songs_file} if isinstance(songs_file, list) else json.loads((out / songs_file).read_text(encoding="utf-8"))
    next_id = max((t.track_id for t in snap.tracks), default=0) + 1000
    new_tracks, media, extra, lyrics = [], [], {}, []
    for n, t in enumerate(spec["tracks"]):
        tid = next_id + n
        meta = TrackMetadata(**t.get("metadata", {}))
        fields = {k: v for k, v in t.items() if k not in ("metadata", "encoding", "playlists")}
        new_tracks.append(Track(track_id=tid, metadata=meta, **fields))
        media.append(prepared_audio(tid, FileDependency(meta.location, fields["size_bytes"], "0" * 64), AudioEncoding(t["encoding"])))
        if meta.lyrics:   # lyrics sit in the song file: iOpenPod needs that file's identity
            lyrics.append(PreparedLyrics(tid, meta.lyrics, FileDependency(meta.location, fields["size_bytes"], "0" * 64)))
        for pid in t.get("playlists", []):
            extra.setdefault(pid, []).append(tid)
    pls = tuple(dataclasses.replace(p, entries=p.entries + tuple(PlaylistEntry(f"new-{k}-{tid}", tid)
                                                                   for k, tid in enumerate(extra.get(p.playlist_id, []))))
                for p in snap.playlists)
    draft = lib.begin_draft(dataclasses.replace(snap, tracks=snap.tracks + tuple(new_tracks), playlists=pls))
    plan = lib.analyze(draft, WriteTarget(checksum=WriteChecksum.HASH58, firewire_guid=GUID))
    result = lib.prepare(plan, WriteResources(media=tuple(media), lyrics=tuple(lyrics), pending_playback_sidecars=False,
                                              file_inventory=()))
    if result.prepared is None:
        raise SystemExit(f"iOpenPod refused: {result.issues}")
    return result.prepared.itunes


def update(data, edits, sidecar=None, media=(), lyrics=()):
    """edits: {track_id: {"track": {field: value}, "metadata": {field: value}}} applied with dataclasses.replace.
    lyrics: PreparedLyrics for lyrics edits (iOpenPod requires the re-tagged file's identity)."""
    lib = library(data, sidecar)
    snap = lib.snapshot
    tracks = []
    for t in snap.tracks:
        e = edits.get(t.track_id)
        if e:
            t = dataclasses.replace(t, **e.get("track", {}),
                                    metadata=dataclasses.replace(t.metadata, **e.get("metadata", {})))
        tracks.append(t)
    draft = lib.begin_draft(dataclasses.replace(snap, tracks=tuple(tracks)))
    plan = lib.analyze(draft, WriteTarget(checksum=WriteChecksum.HASH58, firewire_guid=GUID))
    result = lib.prepare(plan, WriteResources(media=tuple(media), lyrics=tuple(lyrics), pending_playback_sidecars=False,
                                              file_inventory=()))
    if result.prepared is None:
        raise SystemExit(f"iOpenPod refused: {result.issues}")
    return result.prepared.itunes


# Play Counts rows: plays, last played, bookmark ms, rating, (byte 17 played marker), skips, last skipped.
NO_DATE = 2082844800 + 978307200  # Finder's "no date" marker for a database with UTC offset 0
U32 = 0xFFFFFFFF
ROWS = [
    (3, 3700000000, 0, U32, 0, 0, 0),
    (0, 0, 5000, 80, 2, 2, 3700000100),
    (1, NO_DATE, 0, 0, 1, 0, NO_DATE),
    (0, 0, 0, U32, 1, 0, 0),
    (5, 3700000200, 1234, 100, 2, 1, 3700000300),
    (0, 0, 0, U32, 0, 0, 0),
    (2, 3700000400, 0, 20, 0, 0, 0),
    (0, 0, 0, U32, 0, 0, 0),
    (0, 0, 0, U32, 0, 0, 0),
    (0, 0, 0, U32, 0, 0, 0),
    (0, 0, 0, U32, 0, 0, 0),
    (7, 3700000500, 0, U32, 0, 3, 3700000600),
    (9, 3700000700, 0, 60, 1, 0, 0),  # beyond the track table: ignored
]
rows = b"".join(struct.pack("<IIIIBBHII", p, lp, bm, r, 0, mk, 0, sk, ls) for p, lp, bm, r, mk, sk, ls in ROWS)
play_counts = struct.pack("<4sIII", b"mhdp", 96, 28, len(ROWS)).ljust(96, bytes(1)) + rows
(out / "play-counts.bin").write_bytes(play_counts)
(out / "mm-style.merge.itdb").write_bytes(remove(base, set(), play_counts))
(out / "mm-style.merge-remove-3.itdb").write_bytes(remove(base, {3}, play_counts))
(out / "mm-style.merge-add-1.itdb").write_bytes(add(base, "songs-1.json", play_counts))

first = remove(base, {3})
(out / "mm-style.remove-3.itdb").write_bytes(first)
(out / "mm-style.remove-3-then-7-11.itdb").write_bytes(remove(first, {7, 11}))
(out / "mm-style.add-1.itdb").write_bytes(add(base, "songs-1.json"))
(out / "mm-style.add-3.itdb").write_bytes(add(base, "songs-3.json"))
(out / "mm-style.remove-3-then-add-1.itdb").write_bytes(add(first, "songs-1.json"))
# Two new songs built from songs-1's: the first carries playback history and a lyrics flag (lyrics are inside the song
# file, so iOpenPod sets lyrics_flag from metadata.lyrics), the second is plain. The same values are in IpodUpdateTests.
_base_song = json.loads((out / "songs-1.json").read_text(encoding="utf-8"))["tracks"][0]
_played = {**_base_song, "play_count": 7, "metadata": {
    **_base_song["metadata"], "last_played": 1765300000, "skip_count": 2, "last_skipped": 1765400000,
    "played": True, "lyrics": "la la la"}}
_plain = {**_base_song, "title": "Brand New Too", "track_number": 3,
          "metadata": {**_base_song["metadata"], "location": "iPod_Control/Music/F07/WHAC.mp3"}}
# A third song: dates and a skip count but no plays (played stays False, no lyrics).
_skipped = {**_base_song, "title": "Brand New Three", "track_number": 4, "metadata": {
    **_base_song["metadata"], "location": "iPod_Control/Music/F07/WHAD.mp3", "last_played": 1765310000,
    "skip_count": 3, "last_skipped": 1765410000}}
(out / "mm-style.add-with-plays.itdb").write_bytes(add(base, [_played, _plain, _skipped]))

# Edits to songs already on the iPod (track ids in MHIT order).
FIRST, SECOND, THIRD, FOURTH, FIFTH, SIXTH, SEVENTH = ids[:7]
UPDATES = {
    "update-title": {FIRST: {"track": {"title": "The Opening (Remastered)"}}},
    "update-sort-clear": {SEVENTH: {"metadata": {"sort_title": ""}}},
    "update-album-artist": {FIRST: {"track": {"album": "Alpha Album (Deluxe)", "album_artist": "The Zeta"}}},
    "update-rating-plays": {SECOND: {"track": {"rating": 80, "play_count": 7}, "metadata": {"last_played": 1765200000}}},
    "update-soundcheck": {THIRD: {"metadata": {"normalization_gain_db": -6.5}}},
    "update-many": {FIRST: {"track": {"title": "One"}}, FIFTH: {"track": {"genre": "Rock"}}, SIXTH: {"track": {"rating": 100}}},
}
for name, edits in UPDATES.items():
    (out / f"mm-style.{name}.itdb").write_bytes(update(base, edits))
# Track 3 has no Sound Check in mm-style, so clearing starts from update-soundcheck's result.
(out / "mm-style.update-soundcheck-clear.itdb").write_bytes(
    update((out / "mm-style.update-soundcheck.itdb").read_bytes(), {THIRD: {"metadata": {"normalization_gain_db": None}}}))
# Lyrics live in the song file: iOpenPod needs the re-tagged file (same location, new size) and sets lyrics_flag + size.
(out / "mm-style.update-lyrics-flag.itdb").write_bytes(update(
    base, {FOURTH: {"metadata": {"lyrics": "la la la"}}},
    lyrics=(PreparedLyrics(FOURTH, "la la la", FileDependency("iPod_Control/Music/F00/T004.mp3", 4001234, "0" * 64)),)))
(out / "mm-style.update-with-playcounts.itdb").write_bytes(update(base, UPDATES["update-rating-plays"], sidecar=play_counts))
(out / "mm-style.update-replace-audio.itdb").write_bytes(update(
    base, {SECOND: {"track": {"size_bytes": 4321000}, "metadata": {"location": "iPod_Control/Music/F03/NEWA.mp3", "sample_rate_hz": 44100}}},
    media=(prepared_audio(SECOND, FileDependency("iPod_Control/Music/F03/NEWA.mp3", 4321000, "0" * 64), AudioEncoding("mp3")),)))

# Starting from update-title's result: a dataset-2 companion whose master has browse indexes that dataset 3's lacks.
titled = (out / "mm-style.update-title.itdb").read_bytes()
(out / "mm-style.update-title-then-rating.itdb").write_bytes(update(titled, {SECOND: {"track": {"rating": 60}}}))
(out / "mm-style.update-title-then-album.itdb").write_bytes(update(titled, {
    SECOND: {"track": {"album": "Beta Album", "album_artist": "Zeta Collective"}},
    FIFTH: {"metadata": {"composer": "ann writer"}}}))
(out / "mm-style.update-title-then-add-1.itdb").write_bytes(add(titled, "songs-1.json"))
(out / "mm-style.update-title-then-remove-3.itdb").write_bytes(remove(titled, {3}))


def with_extra_index(data, dataset_type, sort=0x1D):
    """Copy the dataset-2 master's sort-0x12 MHOD 52/53 pair, retyped to `sort`, to the end of the MHODs of the
    master in dataset `dataset_type` (so the two masters carry different browse-index sets)."""
    d = bytearray(data)

    def u32(at):
        return struct.unpack_from("<I", d, at)[0]

    def master(kind):
        p = u32(4)
        while u32(p + 12) != kind:
            p += u32(p + 8)
        mhlp = p + u32(p + 4)
        row = mhlp + u32(mhlp + 4)
        assert d[row:row + 4] == b"mhyp" and d[row + 0x14] & 1
        return p, row

    _, src = master(2)
    q, pair = src + u32(src + 4), b""
    for _ in range(u32(src + 12)):
        if u32(q + 12) in (52, 53) and u32(q + 0x18) == 0x12:
            c = bytearray(d[q:q + u32(q + 8)])
            struct.pack_into("<I", c, 0x18, sort)
            pair += c
        q += u32(q + 8)
    dataset, row = master(dataset_type)
    at = row + u32(row + 4)
    for _ in range(u32(row + 12)):
        at += u32(at + 8)
    d[at:at] = pair
    struct.pack_into("<I", d, row + 12, u32(row + 12) + 2)
    for length in (row + 8, dataset + 8, 8):
        struct.pack_into("<I", d, length, u32(length) + len(pair))
    return bytes(d)


# Masters with different browse-index sets: the extra 0x1D pair only in dataset 2's master, or only in dataset 3's.
for label, kind in (("extra-ds2-index", 2), ("extra-ds3-index", 3)):
    patched = with_extra_index(titled, kind)
    (out / f"mm-style.{label}.itdb").write_bytes(patched)
    (out / f"mm-style.{label}-then-remove-3.itdb").write_bytes(remove(patched, {3}))
    (out / f"mm-style.{label}-then-add-1.itdb").write_bytes(add(patched, "songs-1.json"))


def with_private_mhod(data):
    """Give the dataset-2 copy of "Mix ß & Æ" (second playlist) a private string MHOD after its title."""
    d = bytearray(data)

    def u32(at):
        return struct.unpack_from("<I", d, at)[0]

    p = u32(4)
    while u32(p + 12) != 2:
        p += u32(p + 8)
    mhlp = p + u32(p + 4)
    row = mhlp + u32(mhlp + 4)
    row += u32(row + 8)
    assert d[row:row + 4] == b"mhyp" and not d[row + 0x14] & 1
    title = row + u32(row + 4)
    text = "private".encode("utf-16-le")
    mhod = struct.pack("<4sIIIII", b"mhod", 24, 24 + 16 + len(text), 4, 0, 0) + struct.pack("<IIII", 1, len(text), 1, 0) + text
    at = title + u32(title + 8)
    d[at:at] = mhod
    struct.pack_into("<I", d, row + 12, u32(row + 12) + 1)
    for length in (row + 8, p + 8, 8):
        struct.pack_into("<I", d, length, u32(length) + len(mhod))
    return bytes(d)


# A dataset-2 playlist row with an MHOD dataset 3's copy lacks: removing/adding songs edits it in place.
private = with_private_mhod(titled)
(out / "mm-style.extra-ds2-mhod.itdb").write_bytes(private)
(out / "mm-style.extra-ds2-mhod-then-remove-3.itdb").write_bytes(remove(private, {3}))
(out / "mm-style.extra-ds2-mhod-then-add-3.itdb").write_bytes(add(private, "songs-3.json"))


def playlists(data, change):
    """iOpenPod's Library write after `change(snapshot playlists) -> new playlists tuple` (deletion authorized)."""
    lib = IPodLibrary(data)
    snap = lib.snapshot
    draft = lib.begin_draft(dataclasses.replace(snap, playlists=change(snap.playlists)), delete_omissions=True)
    plan = lib.analyze(draft, WriteTarget(checksum=WriteChecksum.HASH58, firewire_guid=GUID))
    result = lib.prepare(plan, WriteResources(pending_playback_sidecars=False, file_inventory=()))
    if result.prepared is None:
        raise SystemExit(f"iOpenPod refused: {result.issues}")
    return result.prepared.itunes


def edit_playlist(pid, **fields):
    """A change that edits playlist `pid`; "track_ids" becomes entries that keep existing occurrences."""
    def change(pls):
        def edited(p):
            extra = dict(fields)
            if "track_ids" in extra:
                extra["entries"] = playlist_entries(extra.pop("track_ids"), p.entries)
            return dataclasses.replace(p, **extra)
        return tuple(edited(p) if p.playlist_id == pid else p for p in pls)
    return change


def delete_playlist(pid):
    return lambda pls: tuple(p for p in pls if p.playlist_id != pid)


# Wheelhouse's own playlists. NEW_PL is only the draft's key: iOpenPod gives a new playlist its own persistent id
# (one more than the largest playlist id in the database), which the edits below use.
NEW_PL = 0x5EED
MIX = 0xBBBB


def create(name, track_ids):
    return lambda pls: pls + (Playlist(playlist_id=NEW_PL, name=name, entries=playlist_entries(track_ids)),)


created = playlists(base, create("Wheelhouse Mix", (FIRST, THIRD, FIFTH)))
(out / "mm-style.pl-create.itdb").write_bytes(created)
new_id = next(p.playlist_id for p in IPodLibrary(created).snapshot.playlists if p.name == "Wheelhouse Mix")
(out / "mm-style.pl-rename.itdb").write_bytes(playlists(created, edit_playlist(new_id, name="Wheelhouse Mix 2")))
(out / "mm-style.pl-reorder.itdb").write_bytes(playlists(created, edit_playlist(new_id, track_ids=(FIFTH, FIRST, THIRD))))
(out / "mm-style.pl-members.itdb").write_bytes(playlists(created, edit_playlist(new_id, track_ids=(THIRD, SECOND))))
(out / "mm-style.pl-delete.itdb").write_bytes(playlists(created, delete_playlist(new_id)))
(out / "mm-style.pl-empty.itdb").write_bytes(playlists(base, create("Empty", ())))
# A dataset-2 companion with a private MHOD in "Mix ß & Æ" (extra-ds2-mhod): new playlists and edits in place.
(out / "mm-style.pl-create-on-companion.itdb").write_bytes(playlists(private, create("Wheelhouse Mix", (FIRST, THIRD, FIFTH))))
(out / "mm-style.pl-members-on-companion.itdb").write_bytes(playlists(private, edit_playlist(MIX, track_ids=(SEVENTH, THIRD, SECOND))))
(out / "mm-style.pl-rename-on-companion.itdb").write_bytes(playlists(private, edit_playlist(MIX, name="Mix Renamed")))
(out / "mm-style.pl-delete-on-companion.itdb").write_bytes(playlists(private, delete_playlist(MIX)))


def mhsd_spans(data):
    """(offset, length, dataset type) of each top-level MHSD."""
    p, spans = struct.unpack_from("<I", data, 4)[0], []
    while p < len(data) and data[p:p + 4] == b"mhsd":
        length, kind = struct.unpack_from("<II", data, p + 8)
        spans.append((p, length, kind))
        p += length
    return spans


def with_dataset_order(data, order):
    """The same datasets stored in another order (e.g. 1, 2, 3); lengths and counts are unchanged."""
    spans = mhsd_spans(data)
    parts = {kind: data[p:p + n] for p, n, kind in spans}
    return data[:spans[0][0]] + b"".join(parts[k] for k in order) + data[spans[-1][0] + spans[-1][1]:]


def with_swapped_ds2_items(data):
    """Swap the first two MHIPs (with their positions) of the dataset-2 copy of "Mix ß & Æ", so dataset 2
    disagrees with dataset 3 and a write starts by repairing it."""
    d = bytearray(data)

    def u32(at):
        return struct.unpack_from("<I", d, at)[0]

    p = next(p for p, _, kind in mhsd_spans(d) if kind == 2)
    mhlp = p + u32(p + 4)
    row = mhlp + u32(mhlp + 4)
    row += u32(row + 8)
    assert d[row:row + 4] == b"mhyp" and u32(row + 0x1C) == MIX
    q, items = row + u32(row + 4), []
    for _ in range(u32(row + 12) + u32(row + 16)):
        if d[q:q + 4] == b"mhip":
            items.append((q, u32(q + 8)))
        q += u32(q + 8)
    (a, na), (b, nb) = items[0], items[1]
    d[a:b + nb] = d[b:b + nb] + d[a:a + na]
    return bytes(d)


def same_playlists(pls):
    """No playlist change (playlist_entries keeps every entry and its 0..n position)."""
    return tuple(dataclasses.replace(p, entries=playlist_entries(p.track_ids, p.entries)) for p in pls)


# Datasets stored 1, 2, 3: iOpenPod moves dataset 3 back in front of dataset 2 whenever it rewrites playlists.
reordered = with_dataset_order(private, (1, 2, 3))
(out / "mm-style.ds-order-2-3.itdb").write_bytes(reordered)
(out / "mm-style.ds-order-2-3-then-pl-create.itdb").write_bytes(playlists(reordered, create("Wheelhouse Mix", (FIRST, THIRD, FIFTH))))
(out / "mm-style.ds-order-2-3-then-remove-3.itdb").write_bytes(remove(reordered, {3}))
(out / "mm-style.ds-order-2-3-then-add-1.itdb").write_bytes(add(reordered, "songs-1.json"))
(out / "mm-style.ds-order-2-3-then-update-title.itdb").write_bytes(update(reordered, {FIRST: {"track": {"title": "Opening Again"}}}))
# A dataset 2 that disagrees with dataset 3: even an edit with nothing to change repairs it.
mismatch = with_swapped_ds2_items(private)
(out / "mm-style.ds2-mismatch.itdb").write_bytes(mismatch)
(out / "mm-style.ds2-mismatch-then-pl-noop.itdb").write_bytes(playlists(mismatch, same_playlists))
(out / "mm-style.ds2-mismatch-then-update-rating.itdb").write_bytes(update(mismatch, {SECOND: {"track": {"rating": 60}}}))
# Consuming Play Counts alone is still a write, and every write starts by repairing dataset 2.
(out / "mm-style.ds2-mismatch-then-merge.itdb").write_bytes(remove(mismatch, set(), play_counts))
# Both: the repair also moves dataset 3 back in front.
both = with_dataset_order(mismatch, (1, 2, 3))
(out / "mm-style.ds-order-mismatch.itdb").write_bytes(both)
(out / "mm-style.ds-order-mismatch-then-pl-noop.itdb").write_bytes(playlists(both, same_playlists))
(out / "mm-style.ds-order-mismatch-then-update-rating.itdb").write_bytes(update(both, {SECOND: {"track": {"rating": 60}}}))
(out / "mm-style.ds-order-mismatch-then-update-nothing.itdb").write_bytes(update(both, {}))


def one_write(data, remove_ids=(), edits=None, songs=(), pl=None, media=()):
    """ONE iOpenPod Library write carrying several kinds of change: remove `remove_ids`, apply `edits` (as update()),
    add `songs` (track dicts in songs-*.json format, their "playlists" ignored), then
    `pl(playlists, new draft track ids) -> playlists` (deletion authorized)."""
    lib = IPodLibrary(data)
    snap = lib.snapshot
    edits = edits or {}
    tracks = []
    for t in snap.tracks:
        if t.track_id in remove_ids:
            continue
        e = edits.get(t.track_id)
        if e:
            t = dataclasses.replace(t, **e.get("track", {}), metadata=dataclasses.replace(t.metadata, **e.get("metadata", {})))
        tracks.append(t)
    next_id = max(t.track_id for t in snap.tracks) + 1000
    media, new_ids = list(media), []
    for n, s in enumerate(songs):
        tid = next_id + n
        meta = TrackMetadata(**s.get("metadata", {}))
        fields = {k: v for k, v in s.items() if k not in ("metadata", "encoding", "playlists")}
        tracks.append(Track(track_id=tid, metadata=meta, **fields))
        media.append(prepared_audio(tid, FileDependency(meta.location, fields["size_bytes"], "0" * 64), AudioEncoding(s["encoding"])))
        new_ids.append(tid)
    pls = tuple(dataclasses.replace(p, entries=tuple(e for e in p.entries if e.track_id not in remove_ids)) for p in snap.playlists)
    if pl:
        pls = pl(pls, new_ids)
    draft = lib.begin_draft(dataclasses.replace(snap, tracks=tuple(tracks), playlists=pls), delete_omissions=True)
    plan = lib.analyze(draft, WriteTarget(checksum=WriteChecksum.HASH58, firewire_guid=GUID))
    result = lib.prepare(plan, WriteResources(media=tuple(media), pending_playback_sidecars=False, file_inventory=()))
    if result.prepared is None:
        raise SystemExit(f"iOpenPod refused: {result.issues}")
    return result.prepared.itunes


def songs_from(name):
    return json.loads((out / name).read_text(encoding="utf-8"))["tracks"]


def new_playlist(name, track_ids):
    return Playlist(playlist_id=NEW_PL, name=name, entries=playlist_entries(track_ids))


# One write, several changes: identities are chosen over the database as it was read (a removed song's track id and
# persistent id, or a deleted playlist's id, are never reused), and new occurrences are numbered in one pass at the end.
LAST = ids[-1]
(out / "mm-style.one-write-remove-12-add-1.itdb").write_bytes(one_write(base, {LAST}, songs=songs_from("songs-1.json")))
(out / "mm-style.one-write-remove-3-title-add-1-pl-create.itdb").write_bytes(one_write(
    base, {THIRD}, {FIRST: {"track": {"title": "Renamed"}}}, songs_from("songs-1.json"),
    lambda pls, n: pls + (new_playlist("Combo", (SECOND, n[0])),)))
(out / "mm-style.one-write-pl-delete-create.itdb").write_bytes(one_write(
    base, pl=lambda pls, n: tuple(p for p in pls if p.playlist_id != 0xCCCC) + (new_playlist("New", (FIRST,)),)))
(out / "mm-style.one-write-remove-12-pl-create.itdb").write_bytes(one_write(
    base, {LAST}, pl=lambda pls, n: pls + (new_playlist("New", (FIRST,)),)))


def everything(pls, n):
    """Delete "Empty", add the second new song to the end of "Mix", create a playlist with an old and a new song."""
    def edited(p):
        if p.playlist_id == MIX:
            return dataclasses.replace(p, entries=p.entries + (PlaylistEntry(f"new-{n[1]}", n[1]),))
        return p
    return tuple(edited(p) for p in pls if p.playlist_id != 0xCCCC) + (new_playlist("Sync Mix", (FIFTH, n[0])),)


# Remove a song, retitle one, give another a new audio file, add two songs, and change three playlists.
(out / "mm-style.one-write-everything.itdb").write_bytes(one_write(
    base, {THIRD},
    {FIRST: {"track": {"title": "One Save"}},
     SECOND: {"track": {"size_bytes": 4321000}, "metadata": {"location": "iPod_Control/Music/F03/NEWA.mp3", "sample_rate_hz": 44100}}},
    songs_from("songs-3.json")[:2], everything,
    media=(prepared_audio(SECOND, FileDependency("iPod_Control/Music/F03/NEWA.mp3", 4321000, "0" * 64), AudioEncoding("mp3")),)))
print("fixtures written to", out)

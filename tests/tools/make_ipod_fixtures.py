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
  play-counts.bin          synthetic iPod "Play Counts" file for mm-style (ratings, bookmarks, skips, played markers,
                           Finder's no-date marker, one extra trailing row)
  mm-style.merge.itdb      iOpenPod consuming play-counts.bin
  mm-style.merge-remove-3.itdb / mm-style.merge-add-1.itdb   …consumed in the same write as a removal / an add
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
from iPodDB.library.playlists import PlaylistEntry  # noqa: E402
from iPodDB.library.writing import FileDependency, WriteChecksum, WriteResources, WriteTarget  # noqa: E402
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
    spec = json.loads((out / songs_file).read_text(encoding="utf-8"))
    next_id = max((t.track_id for t in snap.tracks), default=0) + 1000
    new_tracks, media, extra = [], [], {}
    for n, t in enumerate(spec["tracks"]):
        tid = next_id + n
        meta = TrackMetadata(**t.get("metadata", {}))
        fields = {k: v for k, v in t.items() if k not in ("metadata", "encoding", "playlists")}
        new_tracks.append(Track(track_id=tid, metadata=meta, **fields))
        media.append(prepared_audio(tid, FileDependency(meta.location, fields["size_bytes"], "0" * 64), AudioEncoding(t["encoding"])))
        for pid in t.get("playlists", []):
            extra.setdefault(pid, []).append(tid)
    pls = tuple(dataclasses.replace(p, entries=p.entries + tuple(PlaylistEntry(f"new-{k}-{tid}", tid)
                                                                   for k, tid in enumerate(extra.get(p.playlist_id, []))))
                for p in snap.playlists)
    draft = lib.begin_draft(dataclasses.replace(snap, tracks=snap.tracks + tuple(new_tracks), playlists=pls))
    plan = lib.analyze(draft, WriteTarget(checksum=WriteChecksum.HASH58, firewire_guid=GUID))
    result = lib.prepare(plan, WriteResources(media=tuple(media), pending_playback_sidecars=False, file_inventory=()))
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
print("fixtures written to", out)

"""Build Wheelhouse's ArtworkDB fixtures and check them with iOpenPod (GPL-3.0-or-later, https://github.com/TheRealSavi/iOpenPod).

Usage (with iOpenPod's dependencies installed):
    python make_artwork_fixtures.py <iOpenPod src dir> <output dir>

Writes into <output dir>:
  mm-style.ArtworkDB       synthetic MediaMonkey-style ArtworkDB: one cover entry per song, pictures shared between
                           songs, formats F1060/F1061/F1055 in MediaMonkey's order, the older 56-pixel-wide F1061
                           rows, some entries with a 0x0 size (as MediaMonkey writes them), one odd F1061 entry.
  F1060_1.ithmb, F1061_1.ithmb, F1055_1.ithmb   two made-up pictures each (byte patterns, not real covers).
  mm-style.ArtworkDB.iopenpod.json   what iOpenPod's parser reads from it, plus SHA-256 of each picture decoded by
                           iOpenPod's decode_ithmb (RGB888).
Song ids (0x1001...) match the synthetic tracks of ../iTunesDB/mm-style.itdb.
"""
import hashlib
import json
import struct
import sys
from pathlib import Path

sys.path.insert(0, sys.argv[1])
out = Path(sys.argv[2])
out.mkdir(parents=True, exist_ok=True)

from iPodDB.ArtworkDB.ithmb import IthmbLayout, IthmbPixelFormat, decode_ithmb  # noqa: E402
from iPodDB.ArtworkDB.parser.parse_ArtworkDB import parse_ArtworkDB  # noqa: E402
from iPodDB.ArtworkDB.shared.artwork_index import thumbnail_payload  # noqa: E402
from iPodDB.ArtworkDB.shared.chunk_defs.mhif import MhifHeader  # noqa: E402
from iPodDB.ArtworkDB.shared.chunk_defs.mhii import MhiiHeader  # noqa: E402
from iPodDB.ArtworkDB.writer.write_ArtworkDB import write_ArtworkDB  # noqa: E402

# (format, picture byte size, row bytes, full height, full width as MediaMonkey writes them)
FORMATS = [(1060, 204800, 640, 320, 320), (1061, 6160, 112, 55, 56), (1055, 32768, 256, 128, 128)]
PICTURES = 2


def picture_bytes(fmt, size, k):
    return bytes(((i * 31 + (i >> 9) * 7 + k * 101 + fmt) & 0xFF) for i in range(size))


def header(marker, size, fields):
    h = bytearray(size)
    h[0:4] = marker
    struct.pack_into("<I", h, 4, size)
    for at, fmt, value in fields:
        struct.pack_into(fmt, h, at, value)
    return h


def chunk(marker, hsize, fields, body=b""):
    h = header(marker, hsize, fields)
    struct.pack_into("<I", h, 8, hsize + len(body))
    return bytes(h) + body


def string_mhod(text):
    raw = text.encode("utf-16-le")
    body = struct.pack("<IB3xI", len(raw), 2, 0) + raw
    return chunk(b"mhod", 24, [(0x0C, "<H", 3)], body)


def thumbnail(fmt, offset, size, height, width, hpad=0, vpad=0):
    mhni = chunk(b"mhni", 76, [(0x0C, "<I", 1), (0x10, "<I", fmt), (0x14, "<I", offset), (0x18, "<I", size),
                               (0x1C, "<h", vpad), (0x1E, "<h", hpad), (0x20, "<H", height), (0x22, "<H", width),
                               (0x28, "<I", size)], string_mhod(f":F{fmt}_1.ithmb"))
    return chunk(b"mhod", 24, [(0x0C, "<H", 2)], mhni)


def image(image_id, db_track_id, picture, sized=True, odd=False):
    kids = b""
    for fmt, size, _, height, width in FORMATS:
        if odd and fmt == 1061:
            kids += thumbnail(fmt, picture * size, size, 52, 56, hpad=3)
        else:
            kids += thumbnail(fmt, picture * size, size, height if sized else 0, width if sized else 0)
    return chunk(b"mhii", 152, [(0x0C, "<I", len(FORMATS)), (0x10, "<I", image_id), (0x14, "<Q", db_track_id)], kids)


def lst(marker, items):
    h = header(marker, 92, [(8, "<I", len(items))])
    return bytes(h) + b"".join(items)


images = [image(100, 0x1001, 0), image(101, 0x1002, 0, sized=False), image(102, 0x1005, 1),
          image(103, 0x1006, 1, odd=True), image(104, 0x1007, 1, sized=False)]
formats = [chunk(b"mhif", 124, [(0x10, "<I", fmt), (0x14, "<I", size)]) for fmt, size, *_ in FORMATS]
datasets = [chunk(b"mhsd", 96, [(0x0C, "<H", 1)], lst(b"mhli", images)),
            chunk(b"mhsd", 96, [(0x0C, "<H", 2)], lst(b"mhla", [])),
            chunk(b"mhsd", 96, [(0x0C, "<H", 3)], lst(b"mhlf", formats))]
db = chunk(b"mhfd", 132, [(0x10, "<I", 2), (0x14, "<I", 3), (0x1C, "<I", 105), (0x30, "<I", 2)], b"".join(datasets))
(out / "mm-style.ArtworkDB").write_bytes(db)
for fmt, size, *_ in FORMATS:
    (out / f"F{fmt}_1.ithmb").write_bytes(b"".join(picture_bytes(fmt, size, k) for k in range(PICTURES)))

# ---- what iOpenPod reads ----
doc = parse_ArtworkDB(db)
assert write_ArtworkDB(doc) == db, "iOpenPod doesn't rewrite the fixture byte-identically"
summary = {"next_mhii_id": doc.header.next_mhii_id,
           "formats": [[s.chunk.header.format_id, s.chunk.header.image_size] for s in doc.find_chunks(MhifHeader)],
           "images": [], "decoded": {}}
for s in doc.find_chunks(MhiiHeader):
    h = s.chunk.header
    thumbs = []
    for c in s.chunk.children:
        p = thumbnail_payload(c)
        if p is None:
            continue
        n = p.child.header
        names = [k.payload.value for k in p.child.children if getattr(k.payload, "value", None)]
        thumbs.append([c.header.mhod_type, n.format_id, names[0], n.ithmb_offset, n.image_size, n.image_width,
                       n.image_height, n.horizontal_padding, n.vertical_padding, n.image_time_key, n.image_size_2])
    summary["images"].append([h.image_id, h.db_track_id_ref, thumbs])
for fmt, size, row, height, width in FORMATS:
    data = (out / f"F{fmt}_1.ithmb").read_bytes()
    for k in range(PICTURES):
        pixels = decode_ithmb(data[k * size:(k + 1) * size], IthmbLayout(width, height, row, IthmbPixelFormat.RGB565_LE))
        summary["decoded"][f"F{fmt}_1.ithmb@{k * size}"] = hashlib.sha256(pixels.pixels).hexdigest()
(out / "mm-style.ArtworkDB.iopenpod.json").write_text(json.dumps(summary, indent=1), encoding="utf-8")

# ---- encoding: iOpenPod's encode_ithmb on made-up patterns (same formula in ArtworkTests.Pattern) ----
from PIL import Image  # noqa: E402
from iPodDB.ArtworkDB.ithmb import DecodedImage  # noqa: E402
from iPodDB.ArtworkDB.ithmb_writer import encode_ithmb  # noqa: E402


def pattern(w, h):
    return bytes(v for y in range(h) for x in range(w)
                 for v in ((x * 7 + y * 3) & 255, (x * y + 11) & 255, ((x ^ y) * 5) & 255))


def smooth(w, h):
    return bytes(v for y in range(h) for x in range(w) for v in ((x * 4) & 255, (y * 5) & 255, ((x + y) * 2) & 255))


CLASSIC = [(1055, 128, 128, 256), (1060, 320, 320, 640), (1061, 55, 55, 112)]
encoded = {"resize": {}, "encode": {}}
for w, h, ow, oh in [(300, 200, 97, 61), (37, 53, 320, 457), (500, 500, 128, 128), (1000, 10, 55, 1), (7, 1, 3, 9)]:
    im = Image.frombytes("RGB", (w, h), pattern(w, h)).resize((ow, oh), Image.Resampling.LANCZOS)
    encoded["resize"][f"{w}x{h}->{ow}x{oh}"] = hashlib.sha256(im.tobytes()).hexdigest()
for w, h in [(300, 200), (37, 53), (500, 500), (1, 1), (320, 320), (1000, 10), (129, 128), (600, 601)]:
    for fmt, fw, fh, row in CLASSIC:
        data = encode_ithmb(DecodedImage(w, h, pattern(w, h)), IthmbLayout(fw, fh, row, IthmbPixelFormat.RGB565_LE))
        encoded["encode"][f"{w}x{h}/F{fmt}"] = hashlib.sha256(data).hexdigest()

# ---- decoding: what Pillow (iOpenPod's decoder) reads from small image files ----
Image.frombytes("RGB", (40, 30), pattern(40, 30)).save(out / "cover-40x30.png")
rgba = Image.frombytes("RGBA", (8, 8), bytes((i * 37) & 255 for i in range(8 * 8 * 4)))
rgba.save(out / "cover-alpha-8x8.png")
encoded["alpha_png_rgb"] = hashlib.sha256(rgba.convert("RGB").tobytes()).hexdigest()
Image.frombytes("RGB", (64, 48), smooth(64, 48)).save(out / "cover-64x48.jpg", quality=90)
with Image.open(out / "cover-64x48.jpg") as jpeg:
    (out / "cover-64x48.jpg.pillow.rgb").write_bytes(jpeg.convert("RGB").tobytes())
(out / "encode.iopenpod.json").write_text(json.dumps(encoded, indent=1), encoding="utf-8")

# ---- writing: iOpenPod adding songs with covers / removing songs that have covers ----
# iOpenPod would also rebuild MediaMonkey's 56-pixel F1061 pictures in the same write (_artwork_geometry); Wheelhouse
# deliberately leaves existing covers alone, so that one pass is switched off here and everything else is iOpenPod's.
import dataclasses  # noqa: E402
import iPodDB.library.database as _database  # noqa: E402
from iPodDB.library import IPodLibrary, Track, TrackMetadata  # noqa: E402
from iPodDB.library.artwork import ArtworkPixels, CoverFormat, CoverPixelFormat  # noqa: E402
from iPodDB.library.media import AudioEncoding, prepared_audio  # noqa: E402
from iPodDB.library.playlists import PlaylistEntry  # noqa: E402
from iPodDB.library.writing import ArtworkAsset, FileDependency, SourceFile, WriteChecksum, WriteResources, WriteTarget  # noqa: E402

_database.geometry_requirements = lambda document, target: (False, ())
GUID = bytes.fromhex("0123456789abcdef")
COVERS = tuple(CoverFormat(f, w, h, r, CoverPixelFormat.RGB565_LE) for f, w, h, r in
               [(1055, 128, 128, 256), (1060, 320, 320, 640), (1061, 55, 55, 112), (1068, 128, 128, 256)])
TARGET = WriteTarget(checksum=WriteChecksum.HASH58, firewire_guid=GUID, cover_formats=COVERS, artwork_root_value=2)
itunes_dir = out.parent / "iTunesDB"


def seeded(w, h, seed):
    return bytes(v for y in range(h) for x in range(w)
                 for v in ((x * 7 + y * 3 + seed) & 255, (x * y + 11 + seed) & 255, ((x ^ y) * 5 + seed) & 255))


def artwork_write(name, artdb, songs_file, covers, remove_ids=(), recover=None, max_file=None):
    lib = IPodLibrary((itunes_dir / "mm-style.itdb").read_bytes())
    inventory, sources = (), ()
    if artdb is not None:
        lib = lib.with_artwork(artdb)
        deps = []
        for fmt, *_ in FORMATS:
            data = (out / f"F{fmt}_1.ithmb").read_bytes()
            deps.append((FileDependency(f"iPod_Control/Artwork/F{fmt}_1.ithmb", len(data), hashlib.sha256(data).hexdigest()), data))
        inventory, sources = tuple(d for d, _ in deps), tuple(SourceFile(d, data) for d, data in deps)
    snap = lib.snapshot
    tracks = tuple(t for t in snap.tracks if t.track_id not in remove_ids)
    new_tracks, media, assets, extra = [], [], {}, {}
    # recover: {track id: (width, height, seed) = new cover, None = no cover} for songs already on the iPod.
    for tid, cover in (recover or {}).items():
        art = 0
        if cover:
            w, h, seed = cover
            art = 900000 + seed
            assets[art] = ArtworkAsset(art, ArtworkPixels(w, h, seeded(w, h, seed)))
        tracks = tuple(dataclasses.replace(t, artwork_id=art) if t.track_id == tid else t for t in tracks)
    if songs_file:
        spec = json.loads((itunes_dir / songs_file).read_text(encoding="utf-8"))
        next_id = max((t.track_id for t in snap.tracks), default=0) + 1000
        for n, t in enumerate(spec["tracks"]):
            tid = next_id + n
            meta = TrackMetadata(**t.get("metadata", {}))
            fields = {k: v for k, v in t.items() if k not in ("metadata", "encoding", "playlists")}
            art = 0
            if covers[n]:
                w, h, seed = covers[n]
                art = 900000 + seed
                assets[art] = ArtworkAsset(art, ArtworkPixels(w, h, seeded(w, h, seed)))
            new_tracks.append(Track(track_id=tid, metadata=meta, artwork_id=art, **fields))
            media.append(prepared_audio(tid, FileDependency(meta.location, fields["size_bytes"], "0" * 64), AudioEncoding(t["encoding"])))
            for pid in t.get("playlists", []):
                extra.setdefault(pid, []).append(tid)
    pls = tuple(dataclasses.replace(p, entries=tuple(e for e in p.entries if e.track_id not in remove_ids)
                                    + tuple(PlaylistEntry(f"new-{k}-{tid}", tid) for k, tid in enumerate(extra.get(p.playlist_id, []))))
                for p in snap.playlists)
    draft = lib.begin_draft(dataclasses.replace(snap, tracks=tracks + tuple(new_tracks), playlists=pls), delete_omissions=bool(remove_ids))
    target = TARGET if max_file is None else dataclasses.replace(TARGET, max_artwork_file_bytes=max_file)
    result = lib.prepare(lib.analyze(draft, target), WriteResources(
        media=tuple(media), artwork=tuple(assets.values()), files=sources, file_inventory=inventory, pending_playback_sidecars=False))
    if result.prepared is None or result.issues:
        raise SystemExit(f"{name}: iOpenPod refused or warned: {result.issues}")
    p = result.prepared
    (out / f"{name}.itdb").write_bytes(p.itunes)
    (out / f"{name}.ArtworkDB").write_bytes(p.artwork)
    appended = {}
    for f in p.artwork_files:
        data = bytes(f.data)
        source = out / Path(f.relative_path).name
        prefix = source.stat().st_size if artdb is not None and source.exists() else 0
        assert artdb is None or not source.exists() or data[:prefix] == source.read_bytes(), "iOpenPod changed existing pictures"
        appended[Path(f.relative_path).name] = [prefix, len(data) - prefix, hashlib.sha256(data[prefix:]).hexdigest()]
    return appended


# Covers are (width, height, seed) of a seeded pattern (ArtworkTests.Seeded); None = no cover.
SCENARIOS = {
    "covers.new-db-add-1": (None, "songs-1.json", [(300, 300, 1)], ()),
    "covers.mm-add-3": (db, "songs-3.json", [(400, 300, 2), (400, 300, 2), (37, 53, 3)], ()),
    "covers.mm-remove-1-5": (db, None, [], (1, 5)),
    # Changing covers of songs already on the iPod (track 2 owns entry 101; track 1 owns 100, whose pictures entry 101
    # shares; track 3 has no cover). iOpenPod keeps old entries and pictures, only clearing their link back to the song.
    "covers.mm-recover-2": (db, None, [], (), {2: (200, 150, 4)}),
    "covers.mm-uncover-1": (db, None, [], (), {1: None}),
    "covers.mm-recover-2-uncover-1-add-1": (db, "songs-1.json", [(300, 300, 5)], (), {2: (200, 150, 4), 1: None}),
    # Two songs re-covered (track 4's new cover = the added song's, so they share one entry), one cover taken away,
    # one song removed and one added with a cover, in one write.
    "covers.mm-mixed": (db, "songs-1.json", [(300, 300, 5)], (5,), {2: (200, 150, 4), 4: (300, 300, 5), 1: None}),
    # A 409600-byte limit per picture file: F1060_1.ithmb is full, so track 2's new F1060 picture goes to F1060_2.ithmb
    # and its copied picture record is renamed (the other formats still fit in their _1 files).
    "covers.mm-recover-2-rollover": (db, None, [], (), {2: (200, 150, 4)}, 409600),
}
appends = {name: artwork_write(name, artdb, songs, covers, *rest) for name, (artdb, songs, covers, *rest) in SCENARIOS.items()}
(out / "covers.iopenpod.json").write_text(json.dumps(appends, indent=1), encoding="utf-8")
print("wrote", out)

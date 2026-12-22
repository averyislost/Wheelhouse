"""Writes Fixtures/iPodModels/<name>.json: made-up iPod databases like the ones iTunes writes for each iPod model, with
random edits applied by iOpenPod. Every step holds the edit and the SHA-256 of iOpenPod's result; Wheelhouse makes the
same edits and must get the same bytes (IpodModelWriteTests).

Usage: python make_ipod_model_fixtures.py <iOpenPod src dir> <output dir> [folder for the full databases, to debug with] [writes|podcasts|doubles|saves|nanos]
The last one makes only that part (all by default), so they can run at the same time.
Same iOpenPod commit and Python packages as make_ipod_fixtures.py. Everything is random but seeded: the same every run.
"""
import base64
import dataclasses
import gzip
import hashlib
import json
import random
import struct
import sys
from pathlib import Path

sys.path.insert(0, sys.argv[1])
out = Path(sys.argv[2])
out.mkdir(parents=True, exist_ok=True)
debug = Path(sys.argv[3]) if len(sys.argv) > 3 else None
half = sys.argv[4] if len(sys.argv) > 4 else ""

import iPodDB.library.creation as creation  # noqa: E402
from iPodDB.library import IPodLibrary, MediaType, PlaybackSidecar, Track, TrackMetadata  # noqa: E402
from iPodDB.library.media import AudioEncoding, prepared_audio  # noqa: E402
from iPodDB.library.playlists import Playlist, playlist_entries  # noqa: E402
from iPodDB.iTunesDB.writer.signature import extract_hash72_material, sign_hash58, sign_hash72  # noqa: E402
from iPodDB.library.writing import FileDependency, WriteChecksum, WriteResources, WriteTarget  # noqa: E402

from iPodDB.library.sqlite import SQLiteSource  # noqa: E402
from iPodDB.library.signing import Hash72Material  # noqa: E402

import logging  # noqa: E402
logging.disable(logging.CRITICAL)

GUID = bytes.fromhex("0123456789abcdef")
MATERIAL = Hash72Material(None, bytes(range(1, 13)), bytes(range(100, 116)))     # made up
ARTISTS = ["The Zeta", "Æther Band", "an Artist", "Bee-Sharp", "Ψάλτης", "zebra", "Guest feat. Zeta", ""]
ALBUMS = ["Alpha Album", "A Collection", "Größe", "The Numbers", "12 Songs", "", "O’Hara’s"]
ALBUM_ARTISTS = ["", "", "", "Various Artists", "The Zeta"]
GENRES = ["Pop", "Metal", "", "alternative"]
COMPOSERS = ["", "", "Ann Writer", "ann writer", "Böhm"]


def pack(data):
    return base64.b64encode(gzip.compress(data, 9, mtime=0)).decode()


def song(r, n):
    meta = {"location": f"iPod_Control/Music/F{n % 6:02d}/S{n:03d}.mp3", "sample_rate_hz": 44100, "file_format": "MPEG audio file",
            "disc_number": r.choice([0, 1, 1, 2]), "date_added": 1700000000 + n, "composer": r.choice(COMPOSERS),
            "compilation": r.random() < 0.2}
    if r.random() < 0.2:
        meta["sort_artist"] = r.choice(["Zeta, The", "Sharp, Bee"])
    if r.random() < 0.2:
        meta["sort_album"] = r.choice(["Collection, A", "zzz"])
    if r.random() < 0.15:
        meta["sort_album_artist"] = "Zeta, The"
    return {"title": f"Song {n}", "artist": r.choice(ARTISTS), "album": r.choice(ALBUMS), "album_artist": r.choice(ALBUM_ARTISTS),
            "genre": r.choice(GENRES), "length_ms": 180000 + n, "size_bytes": 4000000 + n, "bitrate_kbps": 256, "year": 2000 + n % 20,
            "track_number": r.choice([0, 1, 2, 3, 4]), "encoding": "mp3", "metadata": meta}


SHOWS = [("Harbour Radio", "https://example.test/harbour.xml"), ("Knots", "https://example.test/knots.xml"), ("Größe", "https://example.test/g.xml"),
         ("Knots", "https://example.test/other-knots.xml"), ("Alpha Album", "")]
KINDS = {"music": MediaType.AUDIO, "podcast": MediaType.PODCAST, "audiobook": MediaType.AUDIOBOOK}


def spoken(r, s, n):
    """Some of the new songs are episodes or audiobook parts."""
    pick = r.random()
    if pick < 0.35:
        show, feed = r.choice(SHOWS)
        s.update(kind="podcast", album=show, show=r.choice([show, show, ""]), season_number=r.choice([0, 0, 1, 2]), episode_number=r.randrange(5), genre="Podcast",
                 album_artist=r.choice(["", "", "The Zeta"]))
        s["metadata"].update(podcast_guid=f"guid-{n}", podcast_rss_url=feed, description=f"About {n}, größer", subtitle="Short",
                             release_date=r.choice([0, 1700000000 + r.randrange(9) * 86400]), bookmark_time_ms=r.choice([0, 0, 61000]))
    elif pick < 0.5:
        s.update(kind="audiobook", genre="Audiobook")
        s["metadata"]["bookmark_time_ms"] = r.choice([0, 90000])
    return s


def of_kind(fields, metadata, kind):
    fields["media_types"] = (KINDS[kind],)
    metadata.update(skip_shuffle=kind != "music", remember_position=kind != "music", podcast=kind == "podcast")


def edits(r, snap):
    result = {}
    for t in r.sample(snap.tracks, min(len(snap.tracks), r.choice([1, 1, 2, 4]))):
        e = {"track": {}, "metadata": {}}
        for _ in range(r.choice([1, 1, 2])):
            what = r.choice(["title", "artist", "album", "album_artist", "rating", "composer", "sort_album", "sort_album_artist", "compilation",
                             "disc_number", "track_number", "genre"])
            if what in ("composer", "sort_album", "sort_album_artist", "compilation", "disc_number"):
                e["metadata"][what] = {"composer": r.choice(COMPOSERS), "sort_album": r.choice(["", "mmm"]), "disc_number": r.choice([1, 2, 3]),
                                       "sort_album_artist": r.choice(["", "Zeta, The", "Q"]), "compilation": r.random() < 0.5}[what]
            else:
                e["track"][what] = {"title": f"Renamed {r.randrange(99)}", "artist": r.choice(ARTISTS), "album": r.choice(ALBUMS),
                                    "album_artist": r.choice(ALBUM_ARTISTS), "rating": r.choice([0, 20, 60, 100]),
                                    "track_number": r.randrange(9), "genre": r.choice(GENRES)}[what]
        result[t.track_id] = e
    # A whole album or artist renamed at once.
    if r.random() < 0.3 and snap.tracks:
        one = r.choice(snap.tracks)
        field = r.choice(["album", "artist"])
        for t in snap.tracks:
            if getattr(t, field) == getattr(one, field):
                result.setdefault(t.track_id, {"track": {}, "metadata": {}})["track"][field] = "Renamed " + field
    return result


def target(model):
    if model.get("sqlite"):
        kind = WriteChecksum(model["checksum"])
        return WriteTarget(checksum=kind, firewire_guid=GUID, database_version=model["version"], max_database_bytes=64 << 20, compressed_database=True,
                           sqlite_database=True, sqlite_checksum=kind, hash72_material=MATERIAL if model["checksum"] == "hash72" else None)
    return WriteTarget(checksum=WriteChecksum(model["checksum"]), firewire_guid=GUID if model["checksum"] != "none" else b"",
                       database_version=model["version"], max_database_bytes=32 << 20)


def write(data, model, step, databases=None):
    """One iOpenPod write of a step: removals, edits, new songs, playlist changes. databases: a nano's own, as read; the new ones replace them."""
    lib = IPodLibrary(data)
    if step.get("plays"):
        lib = lib.with_sidecars((PlaybackSidecar("Play Counts", base64.b64decode(step["plays"])),))
    snap = lib.snapshot
    gone = set(step["remove"])
    tracks = []
    for t in snap.tracks:
        if t.track_id in gone:
            continue
        e = step["update"].get(t.track_id)
        if e:
            fields, changed = dict(e["track"]), dict(e["metadata"])
            if e.get("kind"):
                of_kind(fields, changed, e["kind"])
            t = dataclasses.replace(t, **fields, metadata=dataclasses.replace(t.metadata, **changed))
        tracks.append(t)
    next_id = max((t.track_id for t in snap.tracks), default=0) + 1000
    media, new_ids = [], []
    for x in step.get("replace", []):
        media.append(prepared_audio(x["id"], FileDependency(x["location"], x["size"], "0" * 64), AudioEncoding.MP3))
        tracks = [dataclasses.replace(t, size_bytes=x["size"], metadata=dataclasses.replace(t.metadata, location=x["location"])) if t.track_id == x["id"] else t
                  for t in tracks]
    for n, s in enumerate(step["add"]):
        fields, meta = {k: v for k, v in s.items() if k not in ("metadata", "encoding", "kind")}, dict(s["metadata"])
        if s.get("kind"):
            of_kind(fields, meta, s["kind"])
        meta = TrackMetadata(**meta)
        tracks.append(Track(track_id=next_id + n, metadata=meta, **fields))
        media.append(prepared_audio(next_id + n, FileDependency(meta.location, s["size_bytes"], "0" * 64), AudioEncoding(s["encoding"])))
        new_ids.append(next_id + n)
    pls = tuple(dataclasses.replace(p, entries=tuple(e for e in p.entries if e.track_id not in gone)) for p in snap.playlists)
    for n, p in enumerate(step["playlists"]):
        ids = [*p["songs"], *(new_ids[i] for i in p["new_songs"])]
        if p["op"] == "create":
            pls += (Playlist(playlist_id=(1 << 62) + n, name=p["name"], entries=playlist_entries(ids)),)
        elif p["op"] == "delete":
            pls = tuple(x for x in pls if x.playlist_id != p["id"])
        else:
            pls = tuple(dataclasses.replace(x, name=p["name"], entries=playlist_entries(ids, x.entries)) if x.playlist_id == p["id"] else x for x in pls)
    # Podcasts are put in order when they come, go or change shows (Wheelhouse's rule; iOpenPod's app does it in every sync that has any).
    old = {t.track_id: t for t in snap.tracks if t.metadata.podcast}
    now = {t.track_id: t for t in tracks if t.metadata.podcast}
    normalize = bool(now) and (list(old) != list(now) or any(old[i].album != t.album for i, t in now.items()))
    if model.get("sqlite"):
        normalize = bool(now)           # these get it in every write, as in iOpenPod's app
    draft = lib.begin_draft(dataclasses.replace(snap, tracks=tuple(tracks), playlists=pls), delete_omissions=True, normalize_podcasts=normalize,
                            replace_media=tuple(x["id"] for x in step.get("replace", [])))
    result = lib.prepare(lib.analyze(draft, target(model)), WriteResources(media=tuple(media), pending_playback_sidecars=False, file_inventory=(),
                         sqlite_sources=tuple(SQLiteSource(k, v) for k, v in (databases or {}).items() if not k.endswith(".cbk"))))
    if result.prepared and databases is not None:
        databases.update(result.prepared.sqlite.artifacts())
    return result.prepared.itunes if result.prepared else None, [i for i in result.issues if i.severity.value == "error"]


def play_counts(r, count):
    """An iPod's Play Counts file: plays, last played, bookmark, rating, played marker, skips, last skipped per song."""
    rows = b""
    for _ in range(count):
        plays, skips = r.choice([0, 0, 1, 3]), r.choice([0, 0, 0, 2])
        row = bytearray(28)
        struct.pack_into("<IIII", row, 0, plays, 3800000000 + r.randrange(9999) if plays else 0, r.choice([0, 0, 5000]), r.choice([0, 0, 40, 100]))
        row[17] = r.choice([0, 0, 1, 2])
        struct.pack_into("<II", row, 20, skips, 3800000000 + r.randrange(9999) if skips else 0)
        rows += bytes(row)
    return base64.b64encode(struct.pack("<4sIII", b"mhdp", 96, 28, count).ljust(96, b"\0") + rows).decode()


def random_step(r, snap, counter, podcasts=False):
    ids = [t.track_id for t in snap.tracks]
    step = {"remove": [], "update": {}, "add": [], "playlists": []}
    kind = r.choice(["remove", "update", "update", "add", "add", "playlist", "mixed", "plays"])
    if kind == "plays" or r.random() < 0.15:
        step["plays"] = play_counts(r, len(ids))
    if kind in ("remove", "mixed") and ids:
        step["remove"] = sorted(r.sample(ids, min(len(ids), r.choice([1, 1, 2, 5]))))
    if kind in ("update", "mixed"):
        step["update"] = {i: e for i, e in edits(r, snap).items() if i not in step["remove"]}
    if kind in ("add", "mixed"):
        for _ in range(r.choice([1, 2, 4])):
            counter[0] += 1
            step["add"].append(song(r, counter[0]))
    if kind in ("playlist", "mixed"):
        kept = [i for i in ids if i not in step["remove"]]
        new = list(range(len(step["add"])))
        ordinary = [p for p in snap.playlists if p.kind.value == "regular" or p.kind.name in ("REGULAR", "NORMAL", "ORDINARY")]
        op = r.choice(["create", "create", "set", "delete"]) if ordinary else "create"
        some = r.sample(kept, min(len(kept), 3))
        if op == "create":
            step["playlists"].append({"op": op, "name": f"List {r.randrange(1000)}", "songs": some, "new_songs": new[:1]})
        elif op == "set":
            step["playlists"].append({"op": op, "id": r.choice(ordinary).playlist_id, "name": "Changed", "songs": some, "new_songs": new[:1]})
        else:
            step["playlists"].append({"op": op, "id": r.choice(ordinary).playlist_id, "name": "", "songs": [], "new_songs": []})
    if podcasts:
        for n, s in enumerate(step["add"]):
            spoken(r, s, counter[0] * 10 + n)
        for i in step["update"]:
            if r.random() < 0.3:
                step["update"][i]["kind"] = r.choice(["music", "podcast", "audiobook"])
            if r.random() < 0.3:
                step["update"][i]["metadata"]["bookmark_time_ms"] = r.choice([0, 5000, 100000])
    return step


# ---------- making a database look like one iTunes has had its hands on ----------

def u32(d, at):
    return struct.unpack_from("<I", d, at)[0]


def rows(d, kind):
    """(offset, length) of the records in dataset `kind`."""
    p, end = u32(d, 4), u32(d, 8)
    while p < end:
        if u32(d, p + 12) == kind:
            q = p + u32(d, p + 4)
            count, q = u32(d, q + 8), q + u32(d, q + 4)
            for _ in range(count):
                yield q, u32(d, q + 8)
                q += u32(d, q + 8)
            return
        p += u32(d, p + 8)


def insert(d, kind, at, data, count_at=None):
    """Put bytes into dataset `kind`, growing the root and the dataset (and adding one to a list's count)."""
    p = u32(d, 4)
    while u32(d, p + 12) != kind:
        p += u32(d, p + 8)
    if count_at is not None:
        struct.pack_into("<I", d, count_at, u32(d, count_at) + 1)
    for length in (8, p + 8):
        struct.pack_into("<I", d, length, u32(d, length) + len(data))
    d[at:at] = data


def like_itunes(r, data, album_index):
    """Several records for one album, artist records shared by several artists or named after the album artist, store ids."""
    d = bytearray(data)
    songs = [at for at, _ in rows(d, 1)]
    long_enough = [s for s in songs if u32(d, s + 4) >= 0x1E4]
    for kind, ref in ((4, 0x120), (8, 0x1E0)):
        table = list(rows(d, kind))
        if not table or not long_enough:
            continue
        # Merge: some songs point at another artist's record.
        if kind == 8 and len(table) > 2:
            for _ in range(2):
                a, b = r.sample(table, 2)
                for s in long_enough:
                    if u32(d, s + ref) == u32(d, b[0] + 0x10) and r.random() < 0.7:
                        struct.pack_into("<I", d, s + ref, u32(d, a[0] + 0x10))
        # Split: a copy of a record with its own id takes over some of its songs.
        for _ in range(2):
            at, length = r.choice(table)
            copy = bytearray(d[at:at + length])
            fresh = max([u32(d, x + 0x10) for k in (4, 8) for x, _ in rows(d, k)] + [u32(d, s + 0x1F4) for s in long_enough if u32(d, s + 4) >= 0x1F8]) + 1
            struct.pack_into("<I", copy, 0x10, fresh)
            struct.pack_into("<Q", copy, 0x14, 0x5000 + fresh)
            for n, s in enumerate(s for s in long_enough if u32(d, s + ref) == u32(d, at + 0x10)):
                if n % 2:
                    struct.pack_into("<I", d, s + ref, fresh)
                    if kind == 4:
                        struct.pack_into("<I", d, s + 0xF0, 7000 + fresh)
            first = table[0][0]
            insert(d, kind, table[-1][0] + table[-1][1], bytes(copy), first - 0x5C + 8 if u32(d, first - 0x5C + 4) == 0x5C else None)
            table = list(rows(d, kind)) + ([] if len(list(rows(d, kind))) > len(table) else [])
            songs = [at for at, _ in rows(d, 1)]
            long_enough = [s for s in songs if u32(d, s + 4) >= 0x1E4]
    if album_index:
        for kind in (2, 3):
            for at, length in list(rows(d, kind)):
                if not d[at + 0x14] & 1:
                    continue
                order = album_order(bytes(d), kind)
                body = struct.pack("<II", 36, len(order)) + bytes(40) + b"".join(struct.pack("<I", i) for i in order)
                mhod = struct.pack("<4sIIIII", b"mhod", 24, 24 + len(body), 52, 0, 0) + body
                struct.pack_into("<I", d, at + 12, u32(d, at + 12) + 1)
                struct.pack_into("<I", d, at + 8, length + len(mhod))
                insert(d, kind, at + u32(d, at + 4), mhod)
                break
    return bytes(d)


def without_tables(data):
    d = bytearray(data)
    p = u32(d, 4)
    while p < len(d):
        size = u32(d, p + 8)
        if u32(d, p + 12) in (4, 8):
            del d[p:p + size]
            struct.pack_into("<I", d, 8, u32(d, 8) - size)
            struct.pack_into("<I", d, 0x14, u32(d, 0x14) - 1)
        else:
            p += size
    return bytes(d)


def album_order(data, kind):
    from iPodDB.iTunesDB.shared.chunk_defs.mhod_payloads.library_index_mhod import MhodLibraryIndexPayload
    from iPodDB.library import _album_index as ai
    from iPodDB.library._playlist_datasets import is_master, playlist_rows
    from iPodDB.library._projection import project_tracks
    doc = IPodLibrary(data).document if hasattr(IPodLibrary(data), "document") else IPodLibrary(data)._document
    master = next(s.chunk for k, s in playlist_rows(doc) if k == kind and is_master(k, s.chunk.header))
    return ai.prepare_album_index(doc, doc, (), ai.master_tracks(master, project_tracks(doc)), MhodLibraryIndexPayload((), b"")).payload.indices


def scenario(name, model, seed, itunes=True, album_index=False, steps=8, songs=14, made_as=None, captured=None, podcasts=False):
    """made_as: the database version the iPod's database was first written with, when that's older than the model's."""
    r = random.Random(seed)
    creation.randbits = lambda n: r.getrandbits(n)
    model_now, model = model, {**model, "version": made_as or model["version"]}
    made = creation.create_empty_library("Fixture iPod", target(model), supports_podcasts=model["podcasts"])
    if made.prepared is None:
        raise SystemExit(f"{name}: iOpenPod refused: {made.issues}")
    if captured is not None:
        random_chain(name, model, r, captured, [], [], steps, [1000], podcasts)
        return
    counter = [0]
    first = {"remove": [], "update": {}, "add": [], "playlists": []}
    for _ in range(songs):
        counter[0] += 1
        first["add"].append(song(r, counter[0]))
        if podcasts is True:
            spoken(r, first["add"][-1], counter[0])
        if model["version"] <= 0x12:         # records this short have no room for sort texts
            for k in ("sort_artist", "sort_album", "sort_album_artist"):
                first["add"][-1]["metadata"].pop(k, None)
    empty = made.prepared.itunes
    if model["version"] <= 0x12:
        empty = without_tables(empty)       # databases this old have no album or artist list
    data, issues = write(empty, model, first)
    if data is None:
        raise SystemExit(f"{name}: iOpenPod refused: {issues}")
    recorded = [{**first, "version": model["version"], "sha": hashlib.sha256(data).hexdigest()}]
    chains = [{"base": pack(empty), "steps": recorded}]
    model = model_now
    if itunes:
        data = signed(like_itunes(r, data, album_index), model)
        recorded = []
        chains.append({"base": pack(data), "steps": recorded})
    if debug:
        (debug / name).mkdir(parents=True, exist_ok=True)
        (debug / name / f"{len(chains) - 1}-base.itdb").write_bytes(data)
    random_chain(name, model, r, data, recorded, chains, steps, counter, podcasts)


def signed(data, model):
    if model.get("second"):     # HASH72 next to HASH58; "stale" = one that no longer fits the database
        data = bytearray(sign_hash72(data, MATERIAL.iv, MATERIAL.random_part, hashing_scheme=1))
        if model["second"] == "stale":
            data[0x72 + 40] ^= 1
        data = bytes(data)
    return bytes(sign_hash58(data, GUID)) if model["checksum"] == "hash58" else data


def random_chain(name, model, r, data, recorded, chains, steps, counter, podcasts=False):
    if debug:
        (debug / name).mkdir(parents=True, exist_ok=True)
    if not chains:
        chains.append({"base": pack(data), "steps": recorded})
    refused = 0
    while len(recorded) < steps and refused < 20:
        step = random_step(r, IPodLibrary(data).snapshot, counter, podcasts)
        result, issues = write(data, model, step)
        if result is None:
            refused += 1
            print(f"  {name}: iOpenPod refused a step: {issues[0].message} {issues[0].detail}")
            continue
        data = result
        recorded.append({**step, "version": model["version"], "sha": hashlib.sha256(data).hexdigest()})
        if model.get("second") == "valid" and extract_hash72_material(data) != (MATERIAL.iv, MATERIAL.random_part):
            raise SystemExit(f"{name}: iOpenPod didn't keep the second signature")
        if debug:
            (debug / name / f"{len(chains) - 1}-{len(recorded) - 1}.itdb").write_bytes(data)
    for chain in chains:
        for s in chain["steps"]:
            s["update"] = [{"id": i, **e} for i, e in s["update"].items()]
    (out / f"{name}.json").write_text(json.dumps({"model": model, "chains": chains}, ensure_ascii=False, separators=(",", ":")), encoding="utf-8")


CLASSIC = {"checksum": "hash58", "version": 0x30, "podcasts": True}


def all_writes():
    for seed in range(6):
        scenario(f"hash58-{seed}", CLASSIC, seed)
    for seed in range(6):
        scenario(f"hash58-albumorder-{seed}", CLASSIC, 100 + seed, album_index=True)
    scenario("hash58-plain", CLASSIC, 200, itunes=False)
    # Databases iTunes wrote (iOpenPod's own captures, already among Wheelhouse's fixtures).
    captures = Path(__file__).parents[1] / "Wheelhouse.SelfTest" / "Fixtures" / "iTunesDB"
    for n, file in enumerate(sorted(captures.glob("captured-album-index-*.b64"))):
        scenario(file.stem, CLASSIC, 800 + n, captured=base64.b64decode(file.read_text()))
    OLD = {"checksum": "none", "version": 0x13, "podcasts": True}       # iPod 4, mini 1, nano 1 and 2
    OLDEST = {**OLD, "podcasts": False}                                   # iPod 1 to 3
    VIDEO = {"checksum": "none", "version": 0x30, "podcasts": True}     # iPod video, mini 2
    for seed in range(4):
        scenario(f"old-{seed}", OLD, 300 + seed)
        scenario(f"oldest-{seed}", OLDEST, 400 + seed)
        scenario(f"video-{seed}", VIDEO, 500 + seed, album_index=seed % 2 == 1)
    # Databases an older iTunes made: the song records are short and grow when a change needs it.
    for seed in range(4):
        scenario(f"grow-old-{seed}", OLD, 600 + seed, itunes=seed % 2 == 1, made_as=0x12)
        scenario(f"grow-video-{seed}", VIDEO, 700 + seed, made_as=(0x13, 0x19, 0x2A, 0x12)[seed])


def all_podcasts():
    """Podcasts and audiobooks: episodes in, out and renamed; shows with several album records; old, short song records that must grow."""
    CLASSIC = {"checksum": "hash58", "version": 0x30, "podcasts": True}
    OLD = {"checksum": "none", "version": 0x13, "podcasts": True}
    VIDEO = {"checksum": "none", "version": 0x30, "podcasts": True}
    for seed in range(8):
        scenario(f"podcasts-{seed}", CLASSIC, 1000 + seed, podcasts=True, itunes=seed != 7)
    for seed in range(4):
        scenario(f"podcasts-old-{seed}", OLD, 1100 + seed, podcasts=True, itunes=seed % 2 == 1)
        scenario(f"podcasts-video-{seed}", VIDEO, 1200 + seed, podcasts=True)
        scenario(f"podcasts-grow-{seed}", OLD if seed % 2 else VIDEO, 1400 + seed, podcasts="later", made_as=0x12)
    captures = Path(__file__).parents[1] / "Wheelhouse.SelfTest" / "Fixtures" / "iTunesDB"
    for n, file in enumerate(sorted(captures.glob("captured-album-index-*.b64"))):
        scenario("podcasts-" + file.stem, CLASSIC, 1300 + n, captured=base64.b64decode(file.read_text()), podcasts=True)


def all_doubles():
    """Databases with two signatures (HASH58 and HASH72), as iTunes leaves on some iPod classics: iOpenPod makes both again."""
    for seed in range(4):
        scenario(f"double-{seed}", {**CLASSIC, "second": "valid"}, 1500 + seed, podcasts=seed % 2 == 1, album_index=seed == 2)
    scenario("double-stale", {**CLASSIC, "second": "stale"}, 1510)


# ---------- whole saves with covers, on a fake iPod of each model (IpodModelSaveTests) ----------

from device_registry.data import catalog  # noqa: E402
from iPodDB.library import CoverFormat, CoverPixelFormat  # noqa: E402
from iPodDB.library.artwork import ArtworkPixels  # noqa: E402
from iPodDB.library.writing import ArtworkAsset, SourceFile  # noqa: E402


def seeded(w, h, seed):
    """The same picture as ArtworkTests.Seeded."""
    return bytes(v for y in range(h) for x in range(w)
                 for v in ((x * 7 + y * 3 + seed) & 255, (x * y + 11 + seed) & 255, ((x ^ y) * 5 + seed) & 255))


def location(slot, folders):
    """MusicPathAllocator's name for a slot."""
    name, folder = divmod(slot, folders)
    letters = ""
    for _ in range(4):
        letters = chr(65 + name % 26) + letters
        name //= 26
    return f"iPod_Control/Music/F{folder:02d}/{letters}.mp3"


def model_saves(name, family, generation, seed):
    profile = next(p for p in catalog._profiles() if (p.family, p.generation) == (family, generation))
    db, art = profile.capabilities.database, profile.capabilities.artwork
    model = {"checksum": db.checksum.value, "version": db.binary_version, "podcasts": profile.capabilities.audio.supports_podcasts}
    where = WriteTarget(checksum=WriteChecksum(model["checksum"]), firewire_guid=GUID if model["checksum"] != "none" else b"",
                        database_version=db.binary_version, max_database_bytes=db.max_database_bytes,
                        cover_formats=tuple(CoverFormat(f.format_id, f.width, f.height, f.row_bytes, CoverPixelFormat(f.pixel_format.value)) for f in art.cover_formats),
                        artwork_root_value=art.artwork_root_value or 2, include_auxiliary_image_records=art.include_auxiliary_image_records,
                        supports_sparse_artwork=art.supports_sparse_artwork)
    r = random.Random(seed)
    creation.randbits = lambda n: r.getrandbits(n)
    empty = creation.create_empty_library("Fixture iPod", target(model), supports_podcasts=model["podcasts"]).prepared.itunes
    counter = [0]

    def songs(count, covers):
        nonlocal slot
        made = []
        for n in range(count):
            counter[0] += 1
            s = song(r, counter[0])
            s["size_bytes"] = 1000 + counter[0]
            s["metadata"]["location"] = location(slot, db.music_directory_count)
            slot += 1
            made.append({**s, "cover": covers[n] if art.cover_formats else None})
        return made

    slot = 1000
    first, _ = write(empty, model, {"remove": [], "update": {}, "playlists": [], "add": [{k: v for k, v in s.items() if k != "cover"} for s in songs(6, [None] * 6)]})
    data = signed(like_itunes(r, first, False), model)
    artwork, files, steps = None, {}, []
    A, B, C, D = [90, 70, 1], [60, 80, 2], [97, 97, 3], [33, 20, 4]
    ids = [t.track_id for t in IPodLibrary(data).snapshot.tracks]
    plan = [([], {ids[0]: A, ids[1]: B}, [A, A, B, None]), ([ids[0]], {ids[1]: C, ids[2]: C}, [B, D]), ([ids[3]], {ids[1]: None, ids[4]: D}, [D])]
    start = pack(data)
    for remove, recover, covers in plan:
        recover = recover if art.cover_formats else {}
        slot, begin = 2000 + 100 * len(steps), 2000 + 100 * len(steps)
        added = songs(len(covers), covers)
        lib = IPodLibrary(data)
        if artwork is not None:
            lib = lib.with_artwork(artwork)
        snap = lib.snapshot
        assets = {}

        def cover_id(c):
            if c is None:
                return 0
            assets[900000 + c[2]] = ArtworkAsset(900000 + c[2], ArtworkPixels(c[0], c[1], seeded(*c)))
            return 900000 + c[2]

        tracks = [dataclasses.replace(t, artwork_id=cover_id(recover[t.track_id])) if t.track_id in recover else t for t in snap.tracks if t.track_id not in remove]
        next_id = max(t.track_id for t in snap.tracks) + 1000
        media = []
        for n, s in enumerate(added):
            meta = TrackMetadata(**s["metadata"])
            tracks.append(Track(track_id=next_id + n, metadata=meta, artwork_id=cover_id(s["cover"]),
                                **{k: v for k, v in s.items() if k not in ("metadata", "encoding", "cover")}))
            media.append(prepared_audio(next_id + n, FileDependency(meta.location, s["size_bytes"], "0" * 64), AudioEncoding.MP3))
        pls = tuple(dataclasses.replace(p, entries=tuple(e for e in p.entries if e.track_id not in remove)) for p in snap.playlists)
        deps = [(FileDependency(k, len(v), hashlib.sha256(v).hexdigest()), v) for k, v in files.items()]
        draft = lib.begin_draft(dataclasses.replace(snap, tracks=tuple(tracks), playlists=pls), delete_omissions=True)
        result = lib.prepare(lib.analyze(draft, where), WriteResources(media=tuple(media), artwork=tuple(assets.values()),
                             files=tuple(SourceFile(d, v) for d, v in deps), file_inventory=tuple(d for d, _ in deps), pending_playback_sidecars=False))
        if result.prepared is None:
            raise SystemExit(f"{name}: iOpenPod refused: {result.issues}")
        data = result.prepared.itunes
        artwork = result.prepared.artwork if result.prepared.artwork is not None else artwork
        files.update({f.relative_path: bytes(f.data) for f in result.prepared.artwork_files})
        steps.append({"remove": remove, "covers": [{"id": k, "cover": v} for k, v in recover.items()], "slot": begin, "add": added,
                      "sha": hashlib.sha256(data).hexdigest(), "artwork": hashlib.sha256(artwork).hexdigest() if artwork else None,
                      "files": {k.rsplit("/", 1)[-1]: hashlib.sha256(v).hexdigest() for k, v in files.items()}})
        if debug:
            (debug / "saves").mkdir(parents=True, exist_ok=True)
            (debug / "saves" / f"{name}-{len(steps) - 1}.itdb").write_bytes(data)
            if artwork:
                (debug / "saves" / f"{name}-{len(steps) - 1}.ArtworkDB").write_bytes(artwork)
    saves = out.parent / "iPodModelSaves"
    saves.mkdir(exist_ok=True)
    (saves / f"{name}.json").write_text(json.dumps({"base": start, "steps": steps}, ensure_ascii=False, separators=(",", ":")), encoding="utf-8")


def all_saves():
    for n, (name, family, generation) in enumerate([
            ("Ipod1", "iPod", "1st Gen"), ("Ipod2", "iPod", "2nd Gen"), ("Ipod3", "iPod", "3rd Gen"), ("Ipod4", "iPod", "4th Gen (mono)"),
            ("Ipod4Photo", "iPod", "4th Gen (photo)"), ("Ipod4Color", "iPod", "4th Gen (color)"), ("Video5", "iPod", "5th Gen"),
            ("Video55", "iPod", "5.5th Gen"), ("Classic6", "iPod Classic", "6th Gen"), ("Classic65", "iPod Classic", "6.5th Gen"), ("Classic7", "iPod Classic", "7th Gen"),
            ("Mini1", "iPod Mini", "1st Gen"), ("Mini2", "iPod Mini", "2nd Gen"), ("Nano1", "iPod Nano", "1st Gen"), ("Nano2", "iPod Nano", "2nd Gen"),
            ("Nano3", "iPod Nano", "3rd Gen"), ("Nano4", "iPod Nano", "4th Gen")]):
        model_saves(name, family, generation, 900 + n)


# ---------- iPod nano 5th to 7th generation: a packed song list and five SQLite databases (IpodNanoTests) ----------

import os  # noqa: E402
import sqlite3  # noqa: E402
import tempfile  # noqa: E402
import zlib  # noqa: E402

from iPodDB.iTunesDB.cdb import decompress_iTunesCDB  # noqa: E402


def on_file(data, use):
    """Run something on a database held as bytes; gives (its result, the bytes afterwards)."""
    handle, path = tempfile.mkstemp(suffix=".itdb")
    os.close(handle)
    try:
        Path(path).write_bytes(data)
        db = sqlite3.connect(path)
        result = use(db)
        db.commit()
        db.close()
        return result, Path(path).read_bytes()
    finally:
        os.unlink(path)


def value(v):
    if v is None:
        return "null"
    if isinstance(v, float):
        return "r" + struct.pack(">d", v).hex()
    if isinstance(v, bytes):
        return "b" + v.hex()
    return ("i" if isinstance(v, int) else "t") + str(v)


def dump(databases):
    """Every table's rows in a form both programs can make: table -> sorted lines."""
    result = {}
    for name in sorted(databases):
        if name.endswith(".cbk"):
            continue
        def tables(db):
            for (table,) in db.execute("SELECT name FROM sqlite_master WHERE type='table'").fetchall():
                columns = sorted(r[1] for r in db.execute(f'PRAGMA table_info("{table}")'))
                rows = db.execute(f"""SELECT {",".join('"' + c + '"' for c in columns)} FROM "{table}" """).fetchall()
                if table == "genius_similarities":      # packed lists are compared unpacked: two programs pack them into different bytes
                    at = columns.index("data")
                    rows = [(*row[:at], row[at][:4] + zlib.decompress(row[at][8:]) if row[at][0] else row[at], *row[at + 1:]) for row in rows]
                result[f"{name}/{table}"] = sorted("|".join(f"{c}={value(v)}" for c, v in zip(columns, row)) for row in rows)
        on_file(databases[name], tables)
    return result


def digest(lines):
    return hashlib.sha256("".join(sorted(hashlib.sha256(line.encode()).hexdigest() for line in lines)).encode()).hexdigest()[:16]


def without_signature(data):
    d = bytearray(data)
    for at, size in ((0x30, 2), (0x58, 20), (0x72, 46), (0xAB, 57)):
        d[at:at + size] = bytes(size)
    return bytes(d)


def similar(ids, packed, version_tail=b""):
    body = struct.pack("<I", len(ids)) + b"".join(struct.pack("<Q", i) for i in ids)
    if packed:
        body = zlib.compress(body)
    return struct.pack("<II", 1 if packed else 0, len(body)) + body


def lived_in(r, databases, n):
    """What an iPod or Apple's software may have added since the last sync: SQL per database, done by both programs."""
    pids = [p for (p,) in on_file(databases["Library.itdb"], lambda db: db.execute("SELECT pid FROM item ORDER BY pid").fetchall())[0]]
    albums = [p for (p,) in on_file(databases["Library.itdb"], lambda db: db.execute("SELECT pid FROM album ORDER BY pid").fetchall())[0]]
    if len(pids) < 4:
        return []
    some = r.sample(pids, min(len(pids), 5))
    lib, dyn, ext, gen = "Library.itdb", "Dynamic.itdb", "Extras.itdb", "Genius.itdb"
    sql = []
    if n == 1:
        sql += [(lib, "ALTER TABLE item ADD COLUMN extra_unknown INTEGER DEFAULT 5"), (lib, "ALTER TABLE item DROP COLUMN is_tone"),
                (lib, "ALTER TABLE album DROP COLUMN item_count"), (lib, "CREATE TABLE apple_private (id INTEGER, what TEXT)"),
                (lib, "INSERT INTO apple_private VALUES (3,'kept, größer')"), (lib, "UPDATE db_info SET media_folder_url='file://x',audio_language=2,bib=X'0102'"),
                (dyn, "ALTER TABLE item_stats DROP COLUMN genius_id"), (lib, "UPDATE version_info SET minor=9"),
                (lib, "INSERT INTO store_link VALUES (1,'https://example.test/s')")]
        for i, p in enumerate(pids):
            sql += [(lib, f"UPDATE item SET genius_id={9000 + i},extra_unknown={i} WHERE pid={p}"), (gen, f"INSERT OR REPLACE INTO genius_metadata VALUES ({9000 + i},2,X'00')"),
                    (gen, f"INSERT OR REPLACE INTO genius_similarities VALUES ({9000 + i},{r.choice([1, 2])},X'{similar([9000 + x for x in r.sample(range(len(pids)), 3)], i % 2 == 0).hex()}')")]
        mix = 7777777
        sql += [(lib, "INSERT INTO container (pid,distinguished_kind,name,name_order,media_kinds,smart_is_genius,smart_criteria) VALUES (7777777,32,'Rock Mix',100,1,1,X'AA')"),
                (dyn, "INSERT INTO container_ui VALUES (7777777,1,0,52,0,0,0)")]
        sql += [(lib, f"INSERT INTO item_to_container VALUES ({p},7777777,{i},{9 - i})") for i, p in enumerate(some)]
        sql += [(lib, f"INSERT INTO container_seed VALUES (7777777,{some[0]},0)")]
    for p in some[:3]:
        sql += [(lib, f"INSERT OR REPLACE INTO store_info (item_pid,store_kind,account_id,store_link_id,xid) VALUES ({p},1,{n},{1 if r.random() < 0.5 else 0},'x')"),
                (ext, f"INSERT OR REPLACE INTO lyrics VALUES ({p},{n},'la la {n}')"), (ext, f"INSERT OR REPLACE INTO chapter VALUES ({p},X'0{n % 10}')"),
                (dyn, f"UPDATE item_stats SET play_count_recent={n},rental_expired=1 WHERE item_pid={p}"),
                (lib, f"UPDATE item SET content_rating_level={n},total_burn_time_ms=1.5,collection_description='c' WHERE pid={p}"),
                (lib, f"UPDATE avformat_info SET channels=2,audio_fingerprint={n} WHERE item_pid={p}")]
    if albums:
        sql += [(lib, f"UPDATE album SET user_rating=80 WHERE pid={r.choice(albums)}")]
    sql += [(dyn, "UPDATE container_ui SET repeat_mode=2,shuffle_items=1 WHERE container_pid%2=0"), (lib, "UPDATE container SET workout_template_id=4")]
    return [list(x) for x in sql]


def nano_chain(name, model, seed, podcasts=False, steps=9, songs=14):
    r = random.Random(seed)
    creation.randbits = lambda n: r.getrandbits(n)
    made = creation.create_empty_library("Fixture iPod", target(model), supports_podcasts=True)
    if made.prepared is None:
        raise SystemExit(f"{name}: iOpenPod refused: {made.issues}")
    data, databases = made.prepared.itunes, dict(made.prepared.sqlite.artifacts())
    base = {"cdb": base64.b64encode(data).decode(), "files": {k: pack(v) for k, v in databases.items()}}
    counter, recorded, refused = [0], [], 0
    while len(recorded) < steps and refused < 20:
        n = len(recorded)
        if n == 0:
            step = {"remove": [], "update": {}, "add": [], "playlists": []}
            for _ in range(songs):
                counter[0] += 1
                step["add"].append(song(r, counter[0]))
                if podcasts:
                    spoken(r, step["add"][-1], counter[0])
        else:
            snap = IPodLibrary(data).snapshot
            step = random_step(r, snap, counter, podcasts)
            free = [t.track_id for t in snap.tracks if t.track_id not in step["remove"] and t.track_id not in step["update"]]
            if r.random() < 0.5 and free:
                step["replace"] = [{"id": r.choice(free), "location": f"iPod_Control/Music/F01/R{n:03d}.mp3", "size": 5000000 + n}]
        step["sql"] = lived_in(r, databases, n) if n else []
        trial = dict(databases)
        for file, text in step["sql"]:
            _, trial[file] = on_file(trial[file], lambda db, text=text: db.execute(text) and None)
        result, issues = write(data, model, step, trial)
        if result is None:
            refused += 1
            print(f"  {name}: iOpenPod refused a step: {issues[0].message} {issues[0].detail}")
            continue
        data, databases = result, trial
        logical = without_signature(decompress_iTunesCDB(data).logical_bytes)
        tables = dump(databases)
        recorded.append({**step, "update": [{"id": i, **e} for i, e in step["update"].items()], "sha": hashlib.sha256(logical).hexdigest(),
                         "tables": {k: digest(v) for k, v in tables.items()}})
        if debug:
            (debug / name).mkdir(parents=True, exist_ok=True)
            (debug / name / f"{n}.itdb").write_bytes(logical)
            (debug / name / f"{n}.txt").write_text("\n".join(f"{k}: {line}" for k, v in sorted(tables.items()) for line in v), encoding="utf-8")
    nanos = out.parent / "iPodNano"
    nanos.mkdir(exist_ok=True)
    (nanos / f"{name}.json").write_text(json.dumps({"model": model, **base, "steps": recorded}, ensure_ascii=False, separators=(",", ":")), encoding="utf-8")


def all_nanos():
    NANO5 = {"checksum": "hash72", "version": 0x30, "podcasts": True, "sqlite": True}
    NANO67 = {**NANO5, "checksum": "hashab"}
    for seed in range(4):
        nano_chain(f"chain-music-{seed}", NANO5 if seed % 2 else NANO67, 2000 + seed)
        nano_chain(f"chain-podcasts-{seed}", NANO67 if seed % 2 else NANO5, 2100 + seed, podcasts=True)


if half in ("", "nanos"):
    all_nanos()
if half in ("", "writes"):
    all_writes()
if half in ("", "doubles"):
    all_doubles()
if half in ("", "podcasts"):
    all_podcasts()
if half in ("", "saves"):
    all_saves()
print("written to", out)

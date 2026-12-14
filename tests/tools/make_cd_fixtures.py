"""Make the CD ripping fixtures (tests/Wheelhouse.SelfTest/Fixtures/Cd/*.json).

An independent, deliberately plain Python implementation of the disc ids and AccurateRip checksums that
src/Wheelhouse.Cd implements in C#. The C# checks compare against what this script writes, so the two must
agree although they were written separately.

Usage (no network, no CD drive, standard library only):
    py -I make_cd_fixtures.py [output folder]
The output folder defaults to tests/Wheelhouse.SelfTest/Fixtures/Cd next to this script's repository.

Rules followed (public descriptions of the algorithms, as implemented by well-known open-source rippers
such as whipper / morituri, EAC-compatible "accuraterip-checksum" and CUETools):

* TOC offsets here are LBAs (sector 0 = the first sector after the 2-second pregap). CDDB and MusicBrainz
  add 150 to every offset; AccurateRip does not.
* MusicBrainz disc id: SHA-1 of the upper-case hex text "%02X" first track, "%02X" last track, then 100 x
  "%08X" offsets (offset 0 = lead-out, then tracks 1..99, absent tracks = 0), base64 with + / = replaced by
  . _ -. On an enhanced CD (audio tracks, then a data track in a second session) the data track is left out
  and the lead-out becomes the data track's start - 11400. A leading data track (mixed mode) stays in, as in
  libdiscid.
* CDDB (FreeDB) id: all tracks (data included) and the real lead-out. n = sum over tracks of the digit sum
  of (lba + 150) // 75; t = (leadout + 150) // 75 - (first lba + 150) // 75;
  id = (n % 255) << 24 | t << 8 | track count.
* AccurateRip disc ids: over audio tracks only, id1 = sum of the track LBAs + lead-out, id2 = sum of
  max(lba, 1) * track number + lead-out * (audio track count + 1). The lead-out is the disc's real lead-out
  (on an enhanced CD the data track still sets it). The file name uses the audio track count.
* AccurateRip CRCs over a track's samples (one sample = one stereo frame, 4 bytes, read as a little-endian
  unsigned 32-bit number), position multiplier m = 1, 2, 3, ...:
    v1 = sum(sample * m) mod 2^32
    v2 = sum(low 32 bits + high 32 bits of the 64-bit product sample * m) mod 2^32
  On the disc's first audio track the first 5 * 588 - 1 = 2939 samples are skipped (m >= 2940 counts);
  on the last audio track the last 5 * 588 = 2940 samples are skipped. A disc's only track does both.
"""
import base64
import hashlib
import json
import os
import sys

SKIP_FIRST = 5 * 588 - 1
SKIP_LAST = 5 * 588
SAMPLES_PER_SECTOR = 588


# ---- TOCs ---------------------------------------------------------------------------------------------
# Each track: (number, lba, is_audio). The plain disc is the worked example from MusicBrainz's
# "Disc ID Calculation" documentation (its offsets there include the 150-sector pregap; here they don't).
TOCS = {
    "plain": {
        "tracks": [(1, 0, True), (2, 15213, True), (3, 32164, True), (4, 46442, True), (5, 63264, True), (6, 80339, True)],
        "leadout": 95312,
    },
    "enhanced": {
        "tracks": [(1, 0, True), (2, 18000, True), (3, 36500, True), (4, 51000, True), (5, 81000, False)],
        "leadout": 120000,
    },
    "single": {
        "tracks": [(1, 0, True)],
        "leadout": 2000,
    },
    # Mixed mode: a data track first, then audio.
    "mixed": {
        "tracks": [(1, 0, False), (2, 21000, True), (3, 40500, True), (4, 52345, True)],
        "leadout": 70000,
    },
}


def musicbrainz_id(tracks, leadout):
    # As libdiscid: only a trailing data track (enhanced CD) is dropped; a leading data track (mixed mode) stays.
    kept = list(tracks)
    out = leadout
    if len(kept) > 1 and not kept[-1][2] and any(t[2] for t in kept[:-1]):
        out = kept[-1][1] - 11400
        kept = kept[:-1]
    first, last = kept[0][0], kept[-1][0]
    offsets = [0] * 100
    offsets[0] = out + 150
    for number, lba, _ in kept:
        offsets[number] = lba + 150
    text = "%02X%02X" % (first, last) + "".join("%08X" % o for o in offsets)
    digest = hashlib.sha1(text.encode("ascii")).digest()
    return base64.b64encode(digest).decode("ascii").replace("+", ".").replace("/", "_").replace("=", "-")


def digit_sum(n):
    return sum(int(c) for c in str(n))


def cddb_id(tracks, leadout):
    n = sum(digit_sum((lba + 150) // 75) for _, lba, _ in tracks)
    t = (leadout + 150) // 75 - (tracks[0][1] + 150) // 75
    return ((n % 255) << 24) | (t << 8) | len(tracks)


def accuraterip_ids(tracks, leadout):
    audio = [t for t in tracks if t[2]]
    id1 = sum(lba for _, lba, _ in audio) + leadout
    id2 = sum(max(lba, 1) * number for number, lba, _ in audio) + leadout * (len(audio) + 1)
    return id1 & 0xFFFFFFFF, id2 & 0xFFFFFFFF, len(audio)


# ---- synthetic PCM ------------------------------------------------------------------------------------
# Samples from a 32-bit linear congruential generator (Numerical Recipes constants) that the C# check
# recreates: state = state * 1664525 + 1013904223 (mod 2^32); each new state is one sample.
TRACKS = {"a": (1, 12), "b": (2, 9), "c": (3, 15)}  # name -> (seed, length in sectors)


def samples(seed, sectors):
    state = seed
    out = []
    for _ in range(sectors * SAMPLES_PER_SECTOR):
        state = (state * 1664525 + 1013904223) & 0xFFFFFFFF
        out.append(state)
    return out


def crcs(data, is_first, is_last):
    start = SKIP_FIRST if is_first else 0          # number of samples skipped at the start
    end = len(data) - SKIP_LAST if is_last else len(data)
    v1 = 0
    v2 = 0
    for i in range(start, end):
        product = data[i] * (i + 1)
        v1 = (v1 + product) & 0xFFFFFFFF
        v2 = (v2 + (product & 0xFFFFFFFF) + (product >> 32)) & 0xFFFFFFFF
    return v1, v2


def main():
    here = os.path.dirname(os.path.abspath(__file__))
    out_dir = sys.argv[1] if len(sys.argv) > 1 else os.path.join(here, "..", "Wheelhouse.SelfTest", "Fixtures", "Cd")
    os.makedirs(out_dir, exist_ok=True)

    tocs = []
    for name, toc in TOCS.items():
        tracks, leadout = toc["tracks"], toc["leadout"]
        id1, id2, count = accuraterip_ids(tracks, leadout)
        tocs.append({
            "name": name,
            "tracks": [{"number": n, "lba": lba, "audio": audio} for n, lba, audio in tracks],
            "leadout": leadout,
            "musicbrainz": musicbrainz_id(tracks, leadout),
            "cddb": "%08x" % cddb_id(tracks, leadout),
            "accuraterip_id1": "%08x" % id1,
            "accuraterip_id2": "%08x" % id2,
            "accuraterip_count": count,
        })

    tracks = []
    for name, (seed, sectors) in TRACKS.items():
        data = samples(seed, sectors)
        entry = {"name": name, "seed": seed, "sectors": sectors, "crcs": []}
        for index, count in ((0, 3), (1, 3), (2, 3), (0, 1)):
            v1, v2 = crcs(data, index == 0, index == count - 1)
            entry["crcs"].append({"index": index, "count": count, "v1": "%08x" % v1, "v2": "%08x" % v2})
        tracks.append(entry)

    with open(os.path.join(out_dir, "discids.json"), "w", encoding="utf-8", newline="\n") as f:
        json.dump({"generator": "tests/tools/make_cd_fixtures.py", "tocs": tocs}, f, indent=2)
        f.write("\n")
    with open(os.path.join(out_dir, "accuraterip-crcs.json"), "w", encoding="utf-8", newline="\n") as f:
        json.dump({"generator": "tests/tools/make_cd_fixtures.py",
                   "lcg": "state = state * 1664525 + 1013904223 mod 2^32, starting from the seed; each new state is one sample",
                   "tracks": tracks}, f, indent=2)
        f.write("\n")
    print("wrote", os.path.normpath(out_dir))


if __name__ == "__main__":
    main()

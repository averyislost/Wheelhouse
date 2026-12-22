# Wheelhouse licensing and credits

Wheelhouse
Copyright (C) 2026 averyislost

This program is free software: you can redistribute it and/or modify it under the terms of the
GNU General Public License as published by the Free Software Foundation, either version 3 of the
License, or (at your option) any later version. The full text is in `LICENSE`.
SPDX identifier: `GPL-3.0-or-later`.

This program is distributed in the hope that it will be useful, but WITHOUT ANY WARRANTY; without
even the implied warranty of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.

## Built on iOpenPod

Wheelhouse's iPod support (`src/Wheelhouse.IPod`) is ported from **iOpenPod**
(<https://github.com/TheRealSavi/iOpenPod>), Copyright (C) 2025-2026 John Gibbons,
licensed GPL-3.0-or-later. Ported files say which iOpenPod modules they come from.
The iPod model list and identification (`src/Wheelhouse.IPod/Models`) are ported from iOpenPod's
`src/device_registry` (`data/catalog.py`, `registry.py`, `identifiers.py`, `models.py`, `metadata.py`) at commit
`a03fa8d44f1d90c7281723aa54321c08608937fe`; `IpodModelCatalog.Data.cs` is generated from that `catalog.py` by
`tests/tools/make_ipod_catalog.py`.
Reading the iPod's own description (`src/Wheelhouse.IPod/Device/IpodDescription.cs`, `WindowsScsiInquiry.cs`,
`IpodDescriptionReader.cs`) is ported from iOpenPod's `src/storage/scsi_vpd.py`, `src/storage/platform/windows.py` and
the SysInfo page plan in `src/iOpenPod/app/services/device_coordinator.py`, at the same commit.
The iTunesDB test fixtures in `tests/Wheelhouse.SelfTest/Fixtures/iTunesDB` are iOpenPod's
(`tests/fixtures/iTunesDB`), and the `*.iopenpod.json` files are iOpenPod's own parse of them.

## Third-party libraries

| Library | License | Use |
|---|---|---|
| NAudio | MIT | Audio decoding and output |
| TagLib# (TagLibSharp) | LGPL-2.1 | Reading and writing song tags |

## Online services

When an audio CD is put in, Wheelhouse looks it up with numbers worked out from its table of contents, and asks
for the cover with the ids MusicBrainz answered. Only if you use "Look Up Cover…" (right-click on the cover) or "Look Up Album Art…" (right-click on an album in
the library) are the artist and album in that window sent to MusicBrainz too. Nothing else is sent (no account, no drive serial).
Every request names the app, its version and its page (<https://github.com/averyislost/Wheelhouse>), never the person using it. None of these services' code is part of Wheelhouse.

Artists shows album art. Only when you right-click an artist and use "Choose Artist Photo…" does Wheelhouse look for photos. It
sends the artist's name and up to three of their album titles to MusicBrainz, then ids, file names and category names to Wikidata
and Wikimedia Commons; if that finds nothing, it searches Wikimedia Commons for the artist's name. A picture you pick with "Choose from File…" isn't sent anywhere. The photo you choose is kept
in `%LOCALAPPDATA%\Wheelhouse\ArtistPhotos`; "Use Album Art" deletes it.

| Service | Use | Terms |
|---|---|---|
| MusicBrainz (<https://musicbrainz.org>) | Album, artist and song names; finding an album by name for "Look Up Cover…" and "Look Up Album Art…"; finding an artist for a photo | The core data is CC0 (public domain); genres come from its users' tags, which MusicBrainz offers under CC BY-NC-SA 3.0 |
| Cover Art Archive (<https://coverartarchive.org>) | The front cover | The covers belong to their copyright holders; used under the Cover Art Archive's terms |
| CUETools Database (<http://db.cuetools.net>) | Checksums that tell whether a song was read perfectly | Its contents are public domain. It is only asked, never sent results; the checksum code is Wheelhouse's own, written after the rules in CUETools' published source |
| Wikidata (<https://www.wikidata.org>) | Which picture shows an artist | CC0 (public domain) |
| Apple's podcast directory (the public search at `itunes.apple.com`) | Finding a podcast, only when you search in "Add Podcast". It gets the words you type; the small covers in the list come from Apple's servers | Apple's terms for its search service; the shows and their covers belong to their makers |
| The podcasts you subscribe to (each show's own server) | The show's feed, its cover and the episodes: when you subscribe, check or download, and by itself only for shows with "Download new episodes" on | Belong to their makers |
| Wikimedia Commons (<https://commons.wikimedia.org>) | The artist's photo | Each photo has its own licence; right-click the artist ▸ Photo Credit… shows the author, the licence and the file page |

## ffmpeg (shipped next to the app)

Wheelhouse converts songs for the iPod (FLAC, Ogg, Opus, WMA, hi-res and so on → ALAC, AAC or MP3) and the songs it
imports from CDs (→ ALAC, FLAC, AAC or MP3) by running
**ffmpeg** (<https://ffmpeg.org>) as a separate program, `ffmpeg.exe`, placed next to `Wheelhouse.exe` by `build.cmd`.

- Build: **Wheelhouse's own small build of FFmpeg 9.1** with only the parts Wheelhouse uses, made by
  `tools/ffmpeg/build-ffmpeg.sh` (double-click `build-ffmpeg.cmd`; needs MSYS2).
- License: **GPL-3.0** (configured with `--enable-gpl --enable-version3`). Its licence text ships beside it as
  `ffmpeg-LICENSE.txt`, and what it is, with its configure line, as `ffmpeg-README.txt`.

| Built into it | Version | License | Source |
|---|---|---|---|
| FFmpeg | 9.1 | LGPL-2.1-or-later and GPL-2.0-or-later parts; GPL-3.0-or-later as built | `ffmpeg-9.1.tar.xz` from <https://ffmpeg.org/releases/> |
| LAME (libmp3lame, makes the MP3s) | 3.100 | LGPL-2.0-or-later | `lame-3.100.tar.gz` from <https://sourceforge.net/projects/lame/files/lame/3.100/> |
| zlib (reads PNG covers) | MSYS2's package | zlib licence (no source duty) | <https://zlib.net> |

The programs and the source archives aren't kept in the source repository (git-ignored, in `tools/ffmpeg/` and
`tools/ffmpeg/source/`); the script has the archives' SHA-256 and builds from exactly those, unchanged.

**Source offer. Before giving Wheelhouse to anyone else:** put the two archives in `tools/ffmpeg/source/` and
`tools/ffmpeg/build-ffmpeg.sh` next to the download (or in the same package). They are the complete source of the
`ffmpeg.exe` that goes with it. Links to ffmpeg.org alone aren't enough, as those files may move.

gyan.dev's 9.1 essentials build (`tools/ffmpeg/full/`) is used only by the tests and never given to anyone.

"iPod" and "iTunes" are trademarks of Apple Inc. Wheelhouse is not affiliated with or endorsed by Apple.

## hashab (calcHashAB)

The signature program for the iPod nano 6th and 7th generation (`src/Wheelhouse.IPod/Nano/calcHashAB.wasm.b64`) is from
https://github.com/dstaley/hashab (commit f80d46432204c6238cad7d8ca3b3dd52ea66836b) by Dylan Staley, released into the public
domain under the Unlicense. See `calcHashAB.NOTICE` beside it.

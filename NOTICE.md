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

## Online services used for CDs

When an audio CD is put in, Wheelhouse looks it up with numbers worked out from its table of contents, and asks
for the cover with the ids MusicBrainz answered. Only if you use "Look Up Cover…" (right-click on the cover) are the artist
and album in that window sent to MusicBrainz too. Nothing else is sent (no account, no drive serial). None of these services' code is part of Wheelhouse.

| Service | Use | Terms |
|---|---|---|
| MusicBrainz (<https://musicbrainz.org>) | Album, artist and song names; finding an album by name for "Look Up Cover…" | The core data is CC0 (public domain); genres come from its users' tags, which MusicBrainz offers under CC BY-NC-SA 3.0 |
| Cover Art Archive (<https://coverartarchive.org>) | The front cover | The covers belong to their copyright holders; used under the Cover Art Archive's terms |
| AccurateRip (<http://www.accuraterip.com>) | Checksums that tell whether a song was read perfectly | Only the look-up service is used; the checksum code is Wheelhouse's own |

## ffmpeg (shipped next to the app)

Wheelhouse converts songs for the iPod (FLAC, Ogg, Opus, WMA, hi-res and so on → ALAC, AAC or MP3) and the songs it
imports from CDs (→ ALAC, FLAC, AAC or MP3) by running
**ffmpeg** (<https://ffmpeg.org>) as a separate program, `ffmpeg.exe`, placed next to `Wheelhouse.exe` by `build.cmd`.

- Build: **ffmpeg version 9.1-essentials_build-www.gyan.dev**, a Windows build by gyan.dev
  (<https://www.gyan.dev/ffmpeg/builds/>).
- License: **GPL-3.0** (configured with `--enable-gpl --enable-version3`). Its licence text ships beside it as
  `ffmpeg-LICENSE.txt`, and gyan.dev's build notes (the libraries it includes and their versions) as `ffmpeg-README.txt`.
- It includes **LAME** (libmp3lame, LGPL), used for MP3 encoding.
- Source code for this build: <https://github.com/FFmpeg/FFmpeg/commit/74e4393595>; the libraries' sources are
  linked from gyan.dev's builds page.

The file itself isn't kept in the source repository (`tools/ffmpeg/` is git-ignored); put the same build there before
running `build.cmd`.

**Before giving Wheelhouse to anyone else:** this ffmpeg build has many GPL/LGPL libraries built into it, so the
matching source code must go with it: the FFmpeg source at commit 74e4393595 plus the source of each library at the
version listed in `ffmpeg-README.txt` (or a written offer to provide them). averyislost's own use is fine as it is.

"iPod" and "iTunes" are trademarks of Apple Inc. Wheelhouse is not affiliated with or endorsed by Apple.

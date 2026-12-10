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

"iPod" and "iTunes" are trademarks of Apple Inc. Wheelhouse is not affiliated with or endorsed by Apple.

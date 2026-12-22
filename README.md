# Wheelhouse

Your music library, your CDs, and your iPod, all in one place. Wheelhouse is a free, open-source music player for Windows, with a familiar layout.

**Early version (0.1).** There is no installer yet, so for now you build it yourself (see below).

## What it does

- **Library**: add your music folders (nothing is moved or copied). Wheelhouse reads MP3, AAC/M4A, ALAC, FLAC, WAV, AIFF, Ogg, Opus and WMA, and keeps watching the folders for changes. Wheelhouse has been built to support large music libraries.
- **Views**: Cover Flow and pages for Artists, Albums, Genres and Recently Added.
- **Playback**: gapless or crossfade, Up Next, shuffle and repeat, volume levelling, a 10-band equalizer, a sleep timer, a mini player and a full-screen porthole visualizer. Works with media keys and Windows' own media controls.
- **Playlists**: standard, and smart playlists with your own rules.
- **Get Info**: edit the details of one song or hundreds at once, with undo.
- **Library Checkup** finds missing covers, gaps in albums and duplicates.
- **CDs**: play or import CDs as FLAC, ALAC, AAC or MP3. Names and covers are looked up, and songs are checked against the CUETools Database.
- **iPod**: sync your whole library or only what you choose, with a preview before anything changes. Play counts and ratings sync back and forth, songs the iPod can't play are converted, and music can be copied back to the PC.
- **Podcasts and audiobooks**, also capable of syncing to iPod.

## Currently supported iPods

Syncing has been tried on an iPod classic 7th gen only. It is switched on for every other model in the list except the 1st and 2nd generation iPod, but **other iPods are untested**, and the iPod nano 5th to 7th generation carries the most risk. An iPhone or iPod touch won't work.

Wheelhouse backs up the iPod's song list before every sync. That backup holds no music, but it does hold the list of music currently on the iPod, as well as Playlist data. 

## Building it

You need 64-bit Windows 10 (version 1809) or later.

1. Install the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (free, from Microsoft; choose Windows x64). You don't need Visual Studio.
2. Download this project (**Code ▸ Download ZIP**) and unzip it somewhere permanent.
3. Double-click `build.cmd`. It downloads a few packages, builds the app, adds a desktop shortcut and starts Wheelhouse.

**ffmpeg isn't included.** Importing CDs and converting songs for the iPod need it; everything else works without it. To make it, see `tools/ffmpeg/build-ffmpeg.sh` and `build-ffmpeg.cmd` (needs [MSYS2](https://www.msys2.org)), then run `build.cmd` again.

If the build fails, `build-log.txt` opens by itself. To update, replace the files and run `build.cmd` again: your library and settings are kept.

## Your data and privacy

Your library and settings stay on your PC, in `%LOCALAPPDATA%\Wheelhouse`. There is no account and no tracking. Wheelhouse goes online to look up a CD you put in, and when you use a look-up on songs/albums or podcasts. [NOTICE.md](NOTICE.md) lists every service and what is sent.

## Known limits

- Windows' volume pop-up calls Wheelhouse "Unknown app" until there is an installer.
- Many MP3 files have a small gap at the start and end, so a tiny pause can remain between them. AAC, ALAC and FLAC play truly gapless.

## For developers

| Project | Role |
|---|---|
| `src/Wheelhouse.Core` | Library, scanning, tags, search and sorting, smart playlists, conversion |
| `src/Wheelhouse.Playback` | Sound output, gapless playback, equalizer, visualizer data |
| `src/Wheelhouse.Cd` | Reading audio CDs |
| `src/Wheelhouse.IPod` | Reading and writing iPod databases (ported from iOpenPod) |
| `src/Wheelhouse.Presentation` | Everything the screens do, without the drawing |
| `src/Wheelhouse.App` | The WPF app |
| `tests/Wheelhouse.SelfTest` | The checks: `dotnet run --project tests/Wheelhouse.SelfTest -- --ipod` needs no media files |

## What's next

- An installer
- Importing ratings, play counts and playlists from MediaMonkey and iTunes
- Looking up missing or messy song details
- A "Repair this iPod" check

## Licence and credits

Wheelhouse is free software under the [GNU GPL, version 3 or later](LICENSE), with no warranty. Its iPod support is ported from [iOpenPod](https://github.com/TheRealSavi/iOpenPod). All credits are in [NOTICE.md](NOTICE.md).

Wheelhouse is not affiliated with or endorsed by Apple. iPod and iTunes are trademarks of Apple Inc.

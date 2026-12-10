# Wheelhouse

A music library and player for Windows, built to manage iPod classic (and other older iPods)
with an iTunes-style layout updated for today.

**This is build 0.1: the library and player.** It doesn't connect to your iPod yet, so it can't
change anything on it. iPod syncing, CD ripping and importing from MediaMonkey come in the next builds.

## Getting it running (about 5 minutes)

1. **Install the .NET 8 SDK** (free, from Microsoft): <https://dotnet.microsoft.com/download/dotnet/8.0>.
   Under *.NET 8.0 → SDK*, download the **Windows x64** installer and run it. You don't need Visual Studio.
2. **Unzip this folder** somewhere permanent, for example `Documents\Wheelhouse-source`.
3. **Double-click `build.cmd`.** The first time, it downloads a few packages (a minute or two), then builds
   the app, adds a desktop shortcut and opens Wheelhouse.

If the build fails, `build-log.txt` opens automatically. Send that file (or the lines containing `error`)
back to Claude and it will fix the problem. To update to a newer version later, replace the files and run
`build.cmd` again. Your library and settings are kept.

## What's in this build

- **Library**: add your music folders (nothing is moved or copied). Wheelhouse reads MP3, AAC/M4A, ALAC, FLAC,
  WAV, AIFF, Ogg, Opus and WMA files, and keeps watching the folders for new, changed or deleted songs.
- **Cover Flow and Browser views**: album covers come from the files themselves or from a `cover.jpg` /
  `folder.jpg` beside them. The Browser view has the classic Genre → Artist → Album columns.
- **Playback**: no gaps between tracks (gapless), shuffle, repeat (all / one), Up Next with drag-to-reorder,
  Play Next / Add to Up Next, a seek bar, a volume control and the bar visualizer. Media keys on your keyboard
  work even when Wheelhouse is in the background.
- **Play counts and skips** are counted like iTunes does: a song counts as played when it finishes or you've
  heard at least half of it, and as skipped if you move on after 2–20 seconds.
- **Get Info**: edit one song or hundreds at once. Fields that differ between the selected songs show
  *Mixed* and are left alone unless you type in them. Album Artist, sort fields, the compilation flag and
  ratings are all included. Changes are written into the music files, and **Ctrl+Z** undoes them.
- **Playlists**: regular playlists, plus smart playlists (Top Rated, Recently Added, Recently Played,
  Top 25 Most Played, Not Played in 6 Months). An editor for your own smart playlist rules comes next.
- **The "On iPod as" column** shows what each song will become when iPod sync arrives: lossless files become
  ALAC, MP3 and AAC files are copied untouched, and Ogg/Opus/WMA files become AAC at the bitrate they already have.
- **Built for big libraries**: the song list only draws the rows on screen, search runs in the background,
  and the library file is written safely with automatic backups. In testing, a 60,000-song library searched
  in under 10 ms, sorted in about 0.3 s and loaded in under a second.
- Light and dark mode (**View → Dark Mode**), plus keyboard shortcuts (**Help → Keyboard Shortcuts**).
- A menu bar (File, Edit, View, Controls, Help), and the sidebar, Up Next, Cover Flow and the browser can be resized by
  dragging their dividers (double-click one to put it back).

## Where your data lives

Everything Wheelhouse keeps is in `%LOCALAPPDATA%\Wheelhouse`:

| File | What it is |
|---|---|
| `library.json` | Your library: songs, ratings, play counts, playlists, watched folders |
| `library.prev.json`, `library.bak1-5.json` | Automatic backups. If `library.json` is ever damaged, Wheelhouse loads the newest good one |
| `settings.json` | Window size, volume, view, theme |
| `ArtworkCache\` | Resized album covers, so Cover Flow is fast. Safe to delete |
| `wheelhouse.log` | Error details, useful when reporting a problem |

Your music files are only changed when you save edits in Get Info (and Ctrl+Z puts them back).

## Known limits in this build

- No iPod syncing yet; the Devices section is a placeholder.
- Media keys: while Wheelhouse is open it takes the keyboard's media keys, so other players (a browser tab,
  Spotify) won't get them until you close it. If another player grabbed them first, they only work while
  Wheelhouse is the active window. Windows' on-screen media controls (the volume pop-up) come in a later build.
- MP3 files encoded with a small gap at the start and end (most of them) can still show a tiny pause between
  tracks; AAC, ALAC and FLAC play truly gapless.
- Right-click menus use the standard Windows colors in dark mode.

## For developers

| Project | Role |
|---|---|
| `src/Wheelhouse.Core` | Library model, scanning, tags (TagLib#), search/sort/grouping, smart playlists, iPod format rules |
| `src/Wheelhouse.Playback` | Audio output (NAudio: Media Foundation + WASAPI), gapless queueing, spectrum for the visualizer |
| `src/Wheelhouse.Presentation` | View models (platform-neutral): everything the screens do, minus the drawing |
| `src/Wheelhouse.App` | The WPF app: windows, Cover Flow control, themes |
| `src/Wheelhouse.IPod` | iPod database reading, HASH58 signing, iPod backup (ported from iOpenPod) |
| `tests/Wheelhouse.SelfTest` | 181 checks against real audio files. Make the files with `tests/make-test-media.sh <folder>` (needs ffmpeg), then `dotnet run --project tests/Wheelhouse.SelfTest -- <folder>` |

Wheelhouse is free software under GPL-3.0-or-later (see `LICENSE` and `NOTICE.md`); its iPod support is
ported from [iOpenPod](https://github.com/TheRealSavi/iOpenPod). Wheelhouse is not affiliated with Apple. iPod and iTunes are trademarks of Apple Inc.

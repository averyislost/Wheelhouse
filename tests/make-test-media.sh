#!/usr/bin/env bash
# Generates the small audio files the self-test uses (needs ffmpeg with libmp3lame, libvorbis, libopus).
# Usage: tests/make-test-media.sh <output folder>   then: dotnet run --project tests/Wheelhouse.SelfTest -- <output folder>
set -e
F="${1:?output folder}"; mkdir -p "$F"; cd "$F"
L="Library"; mkdir -p "$L/Pink Floyd/Wish You Were Here" "$L/The Beatles/Abbey Road" "$L/Various/Hits" "$L/Misc" pcm
ffmpeg -hide_banner -loglevel error -y -f lavfi -i "color=c=0xC9B48A:s=600x600" -frames:v 1 cover.png
gen(){ ffmpeg -hide_banner -loglevel error -y -f lavfi -i "sine=frequency=$1:duration=$2:sample_rate=$3" -ac 2 "${@:4}"; }
D="$L/Pink Floyd/Wish You Were Here"
gen 440 6 44100 -i cover.png -map 0:a -map 1:v -c:a flac -c:v png -disposition:v attached_pic -metadata title="Welcome to the Machine" -metadata artist="Pink Floyd" -metadata album_artist="Pink Floyd" -metadata album="Wish You Were Here" -metadata genre="Rock" -metadata date=1975 -metadata track=2/5 -metadata disc=1/1 "$D/02 Welcome to the Machine.flac"
gen 523 5 96000 -sample_fmt s32 -c:a flac -bits_per_raw_sample 24 -metadata title="Have a Cigar" -metadata artist="Pink Floyd" -metadata album="Wish You Were Here" -metadata genre="Rock" -metadata date=1975 -metadata track=3/5 "$D/03 Have a Cigar.flac"
gen 330 7 44100 -c:a alac -metadata title="Wish You Were Here" -metadata artist="Pink Floyd" -metadata album="Wish You Were Here" -metadata genre="Rock" -metadata date=1975 -metadata track=4/5 "$D/04 Wish You Were Here.m4a"
D="$L/The Beatles/Abbey Road"
gen 600 5 44100 -c:a libmp3lame -b:a 320k -id3v2_version 3 -metadata title="Come Together" -metadata artist="The Beatles" -metadata album="Abbey Road" -metadata genre="Rock" -metadata date=1969 -metadata track=1/17 "$D/01 Come Together.mp3"
gen 700 5 44100 -c:a aac -b:a 256k -metadata title="Something" -metadata artist="The Beatles" -metadata album="Abbey Road" -metadata genre="Rock" -metadata date=1969 -metadata track=2/17 "$D/02 Something.m4a"
D="$L/Various/Hits"
gen 800 5 44100 -c:a libvorbis -b:a 192k -metadata title="Song One" -metadata artist="Artist A" -metadata album="Hits" -metadata genre="Pop" -metadata compilation=1 "$D/01 Song One.ogg"
gen 900 5 48000 -c:a libopus -b:a 160k -metadata title="Song Two" -metadata artist="Artist B" -metadata album="Hits" -metadata genre="Pop" "$D/02 Song Two.opus"
gen 1000 5 44100 -c:a wmav2 -b:a 192k -metadata title="Song Three" -metadata artist="Artist C" -metadata album="Hits" -metadata genre="Pop" "$D/03 Song Three.wma"
gen 300 4 44100 -c:a pcm_s16le "$L/Misc/untagged recording.wav"
# Outside Library/ so the scan counts stay put: plain audio only (the self-test adds ReplayGain and lyrics with TagLib):
# an .mp3, an .m4a, raw ADTS .aac, .m4b, audio-only .mp4.
mkdir -p tagged
gen 440 3 44100 -c:a libmp3lame -b:a 128k -id3v2_version 3 -metadata title="Gain Song" -metadata artist="Gain Artist" -metadata album="Gain Album" tagged/plain.mp3
gen 440 3 44100 -c:a aac -b:a 128k -metadata title="Gain Song M4A" -metadata artist="Gain Artist" -metadata album="Gain Album" tagged/plain.m4a
gen 440 3 44100 -c:a aac -b:a 128k -f adts tagged/raw.aac
gen 440 3 44100 -c:a aac -b:a 128k -f ipod -metadata title="Book" tagged/book.m4b
gen 440 3 44100 -c:a aac -b:a 128k -f mp4 -metadata title="Plain Mp4" tagged/audio.mp4
echo "not audio" > "$L/Misc/notes.txt"; printf 'garbage' > "$L/Misc/broken.mp3"
ffmpeg -hide_banner -loglevel error -y -f lavfi -i "sine=frequency=1000:duration=1:sample_rate=44100" -ac 2 -c:a pcm_s16le pcm/a.wav
ffmpeg -hide_banner -loglevel error -y -f lavfi -i "sine=frequency=300:duration=0.5:sample_rate=48000" -ac 1 -c:a pcm_s16le pcm/b.wav
ffmpeg -hide_banner -loglevel error -y -f lavfi -i "sine=frequency=5000:duration=0.25:sample_rate=44100" -ac 6 -c:a pcm_s16le pcm/c.wav
echo "Test media written to $F"

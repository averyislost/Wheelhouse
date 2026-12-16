#!/usr/bin/env bash
# Builds Wheelhouse's own small ffmpeg.exe: FFmpeg + LAME with only the parts Wheelhouse uses.
# Run it with build-ffmpeg.cmd (it needs MSYS2 in C:\msys64, UCRT64 environment). It downloads nothing: the two source
# archives below must already be in tools/ffmpeg/source/. The result is tools/ffmpeg/ffmpeg-small.exe + BUILDINFO.txt.
# Design: docs/superpowers/specs/2026-12-11-small-ffmpeg-design.md
set -euo pipefail

FFMPEG_VERSION=9.1
FFMPEG_ARCHIVE=ffmpeg-$FFMPEG_VERSION.tar.xz            # https://ffmpeg.org/releases/
FFMPEG_SHA256=1a4d394ae63d190a526cd052eb4415c156b5c5e2df37efab41a7de0b8fde2433
LAME_VERSION=3.100
LAME_ARCHIVE=lame-$LAME_VERSION.tar.gz                  # https://sourceforge.net/projects/lame/files/lame/3.100/
LAME_SHA256=ddfe36cab873794038ae2c1210557ad34857a4b6bdc515785d1da9e175b1da1e

# What Wheelhouse needs. The configure line and the check at the end both use these lists.
# The second group is for rarer files with the same extensions: old or float WAV/AIFF, MP2 named .mp3, Speex, WMA Voice.
# The last is for covers: they're copied, but ffmpeg must read their size (webp is built on vp8).
DECODERS="flac alac aac aac_latm mp3 mp3float vorbis opus wmav1 wmav2 wmapro wmalossless
  pcm_s16le pcm_s24le pcm_s32le pcm_f32le pcm_s16be pcm_s24be pcm_s32be pcm_u8
  pcm_s8 pcm_f32be pcm_f64le pcm_f64be pcm_alaw pcm_mulaw adpcm_ms adpcm_ima_wav adpcm_ima_qt mp2 mp2float speex wmavoice
  mjpeg png bmp gif webp tiff"
ENCODERS="alac aac libmp3lame flac"
DEMUXERS="flac ogg mov mp3 aac asf wav aiff"
MUXERS="mp4 ipod mp3 flac"
PARSERS="aac flac mpegaudio opus vorbis mjpeg png bmp gif webp"
BSFS="aac_adtstoasc"
FILTERS="aresample aformat anull"                       # configure switches
BUILT_IN_FILTERS="abuffer abuffersink"                  # always part of libavfilter: no switch, only checked
PROTOCOLS="file pipe"
MAX_BYTES=$((15 * 1024 * 1024))

here=$(cygpath -u "$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)")   # /c/…, not C:/…: tar takes "C:" for a computer's name
source_dir="$here/source"
work="$(cygpath -u "${TEMP:-/tmp}")/wheelhouse-ffmpeg-build"
prefix="$work/prefix"
exe="$here/ffmpeg-small.exe"
info="$here/BUILDINFO.txt"

fail() { echo; echo "FAILED: $*" >&2; exit 1; }
step() { echo; echo "== $* =="; }

[ "${MSYSTEM:-}" = UCRT64 ] || fail "run this from MSYS2's UCRT64 shell (double-click build-ffmpeg.cmd)."
for tool in gcc make nasm pkgconf strip ldd sha256sum; do
  command -v "$tool" >/dev/null || fail "$tool isn't installed in MSYS2."
done

step "Checking the sources"
check_source() {
  [ -f "$source_dir/$1" ] || fail "tools/ffmpeg/source/$1 is missing."
  echo "$2 *$source_dir/$1" | sha256sum -c --quiet - || fail "$1 isn't the file this script was written for."
  echo "$1 ok"
}
check_source "$FFMPEG_ARCHIVE" "$FFMPEG_SHA256"
check_source "$LAME_ARCHIVE" "$LAME_SHA256"

# An old result must never be mistaken for a new one.
rm -f "$exe" "$info"
rm -rf "$work"
mkdir -p "$prefix"
tar -xf "$source_dir/$LAME_ARCHIVE" -C "$work"
tar -xf "$source_dir/$FFMPEG_ARCHIVE" -C "$work"
jobs=$(nproc)

step "Building LAME $LAME_VERSION"
cd "$work/lame-$LAME_VERSION"
# LAME 3.100 is from 2017: gnu17 because newer compilers default to a newer C.
./configure --build=x86_64-w64-mingw32 --prefix="$prefix" --disable-shared --enable-static --disable-frontend \
  --disable-decoder CFLAGS="-O3 -std=gnu17" > "$work/lame.log" 2>&1 || { tail -20 "$work/lame.log"; fail "LAME's configure"; }
{ make -j"$jobs" && make install; } >> "$work/lame.log" 2>&1 || { tail -20 "$work/lame.log"; fail "LAME's build"; }

step "Building FFmpeg $FFMPEG_VERSION (a few minutes)"
cd "$work/ffmpeg-$FFMPEG_VERSION"
enable() { local kind=$1; shift; local name; for name in "$@"; do printf -- '--enable-%s=%s\n' "$kind" "$name"; done; }
# zlib (small, permissive licence, static from MSYS2) is there for the png decoder, which can't be built without it.
# shellcheck disable=SC2046,SC2086
options=(
  --prefix="$prefix" --pkg-config-flags=--static --extra-cflags="-I$prefix/include" --extra-ldflags="-L$prefix/lib -static"
  --enable-gpl --enable-version3 --enable-static --disable-shared
  --disable-everything --disable-autodetect --disable-network --disable-doc --disable-ffprobe --disable-ffplay
  --disable-avdevice --enable-zlib --enable-libmp3lame
  $(enable decoder $DECODERS) $(enable encoder $ENCODERS) $(enable demuxer $DEMUXERS) $(enable muxer $MUXERS)
  $(enable parser $PARSERS) $(enable bsf $BSFS) $(enable filter $FILTERS) $(enable protocol $PROTOCOLS)
)
./configure "${options[@]}" > "$work/ffmpeg.log" 2>&1 || { tail -20 "$work/ffmpeg.log"; fail "FFmpeg's configure"; }
grep -i '^WARNING' "$work/ffmpeg.log" || true
make -j"$jobs" ffmpeg.exe >> "$work/ffmpeg.log" 2>&1 || { grep -i -E 'error|undefined' "$work/ffmpeg.log" | tail -20; fail "FFmpeg's build"; }
built="$work/ffmpeg-small.exe"
cp ffmpeg.exe "$built"
strip "$built"

step "Checking the result"
missing=()
# check_list <what> <ffmpeg option> <names...>: each name must be in the second column of that list.
check_list() {
  local what=$1 option=$2 have name; shift 2
  have=$("$built" -hide_banner "$option" | tr -d '\r' | awk '{ n = split($2, a, ","); for (i = 1; i <= n; i++) print a[i] }')
  for name in "$@"; do grep -qxF -- "$name" <<< "$have" || missing+=("$what $name"); done
}
check_list decoder -decoders $DECODERS
check_list encoder -encoders $ENCODERS
check_list demuxer -demuxers $DEMUXERS
check_list muxer -muxers $MUXERS
check_list filter -filters $FILTERS $BUILT_IN_FILTERS
# These two print one bare name per line.
bsfs=$("$built" -hide_banner -bsfs | tr -d '\r ')
for name in $BSFS; do grep -qxF "$name" <<< "$bsfs" || missing+=("bitstream filter $name"); done
protocols=$("$built" -hide_banner -protocols | tr -d '\r ')
for name in $PROTOCOLS; do grep -qxF "$name" <<< "$protocols" || missing+=("protocol $name"); done
# ffmpeg can't list its parsers: read what was configured.
for name in $PARSERS; do grep -qx "#define CONFIG_${name^^}_PARSER 1" config_components.h || missing+=("parser $name"); done
[ ${#missing[@]} -eq 0 ] || fail "missing from the build: $(IFS=,; echo "${missing[*]}")"
echo "Every needed part is there."

libraries=$(ldd "$built") || fail "ldd couldn't read the result."
others=$(grep -v -i -E '=> /[a-z]/windows/' <<< "$libraries" || true)
[ -z "$others" ] || fail "it needs DLLs that aren't part of Windows: $others"
echo "It needs only Windows' own DLLs."

size=$(stat -c %s "$built")
[ "$size" -le "$MAX_BYTES" ] || fail "it is $size bytes, over the 15 MB limit: something unneeded got in."

cp "$built" "$exe"
{
  echo "Wheelhouse's small ffmpeg"
  echo
  echo "FFmpeg $FFMPEG_VERSION   $FFMPEG_ARCHIVE   SHA-256 $FFMPEG_SHA256"
  echo "LAME $LAME_VERSION   $LAME_ARCHIVE   SHA-256 $LAME_SHA256"
  echo "zlib $(pkgconf --modversion zlib) (MSYS2 package, static)"
  echo "Compiler: $(gcc --version | head -1)"
  echo
  echo "ffmpeg-small.exe   $size bytes   SHA-256 $(sha256sum < "$exe" | cut -d' ' -f1)"
  echo
  echo "FFmpeg configure line:"
  printf './configure'; printf ' %q' "${options[@]}"; echo
} > "$info"

step "Done"
echo "tools/ffmpeg/ffmpeg-small.exe: $size bytes"

ffmpeg.exe - Wheelhouse's own small build
=========================================

This is FFmpeg (https://ffmpeg.org), built for Wheelhouse with only the parts it uses: reading music files and
making ALAC, AAC, MP3 and FLAC ones. Wheelhouse runs it as a separate program. It isn't a general ffmpeg: it can't
make video, record, stream or generate test sounds.

What is in it
  FFmpeg 9.1     GPL version 3 or later as built here (--enable-gpl --enable-version3)
  LAME 3.100     LGPL version 2 or later; makes the MP3s (https://lame.sourceforge.io)
  zlib           zlib licence; reads PNG covers (https://zlib.net)

Licence
  GNU General Public License, version 3. The text is in LICENSE (ffmpeg-LICENSE.txt next to Wheelhouse.exe).
  There is no warranty, as the licence says.

Source code
  It is made from these two files, unchanged:
    ffmpeg-9.1.tar.xz     https://ffmpeg.org/releases/ffmpeg-9.1.tar.xz
      SHA-256 1a4d394ae63d190a526cd052eb4415c156b5c5e2df37efab41a7de0b8fde2433
    lame-3.100.tar.gz     https://sourceforge.net/projects/lame/files/lame/3.100/
      SHA-256 ddfe36cab873794038ae2c1210557ad34857a4b6bdc515785d1da9e175b1da1e
  and by the script tools/ffmpeg/build-ffmpeg.sh in Wheelhouse's source code (GCC from MSYS2, UCRT64).
  Whoever gives you a copy of Wheelhouse must give you these files too, or tell you where to get them.

FFmpeg's configure line
  ./configure --prefix=/tmp/wheelhouse-ffmpeg-build/prefix --pkg-config-flags=--static --extra-cflags=-I/tmp/wheelhouse-ffmpeg-build/prefix/include --extra-ldflags=-L/tmp/wheelhouse-ffmpeg-build/prefix/lib\ -static --enable-gpl --enable-version3 --enable-static --disable-shared --disable-everything --disable-autodetect --disable-network --disable-doc --disable-ffprobe --disable-ffplay --disable-avdevice --enable-zlib --enable-libmp3lame --enable-decoder=flac --enable-decoder=alac --enable-decoder=aac --enable-decoder=aac_latm --enable-decoder=mp3 --enable-decoder=mp3float --enable-decoder=vorbis --enable-decoder=opus --enable-decoder=wmav1 --enable-decoder=wmav2 --enable-decoder=wmapro --enable-decoder=wmalossless --enable-decoder=pcm_s16le --enable-decoder=pcm_s24le --enable-decoder=pcm_s32le --enable-decoder=pcm_f32le --enable-decoder=pcm_s16be --enable-decoder=pcm_s24be --enable-decoder=pcm_s32be --enable-decoder=pcm_u8 --enable-decoder=pcm_s8 --enable-decoder=pcm_f32be --enable-decoder=pcm_f64le --enable-decoder=pcm_f64be --enable-decoder=pcm_alaw --enable-decoder=pcm_mulaw --enable-decoder=adpcm_ms --enable-decoder=adpcm_ima_wav --enable-decoder=adpcm_ima_qt --enable-decoder=mp2 --enable-decoder=mp2float --enable-decoder=speex --enable-decoder=wmavoice --enable-decoder=mjpeg --enable-decoder=png --enable-decoder=bmp --enable-decoder=gif --enable-decoder=webp --enable-decoder=tiff --enable-encoder=alac --enable-encoder=aac --enable-encoder=libmp3lame --enable-encoder=flac --enable-demuxer=flac --enable-demuxer=ogg --enable-demuxer=mov --enable-demuxer=mp3 --enable-demuxer=aac --enable-demuxer=asf --enable-demuxer=wav --enable-demuxer=aiff --enable-muxer=mp4 --enable-muxer=ipod --enable-muxer=mp3 --enable-muxer=flac --enable-parser=aac --enable-parser=flac --enable-parser=mpegaudio --enable-parser=opus --enable-parser=vorbis --enable-parser=mjpeg --enable-parser=png --enable-parser=bmp --enable-parser=gif --enable-parser=webp --enable-bsf=aac_adtstoasc --enable-filter=aresample --enable-filter=aformat --enable-filter=anull --enable-protocol=file --enable-protocol=pipe

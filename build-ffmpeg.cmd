@echo off
setlocal
title Build Wheelhouse's ffmpeg
cd /d "%~dp0"

rem Rarely needed: only when FFmpeg or LAME is updated, or Wheelhouse needs another format. build.cmd doesn't run this.

if not exist "C:\msys64\msys2_shell.cmd" (
    echo  MSYS2 isn't installed in C:\msys64. It's free from https://www.msys2.org
    echo  After installing it, open "MSYS2 UCRT64" and run:
    echo    pacman -S --needed mingw-w64-ucrt-x86_64-gcc mingw-w64-ucrt-x86_64-nasm mingw-w64-ucrt-x86_64-pkgconf make diffutils tar xz
    pause
    exit /b 1
)

call "C:\msys64\msys2_shell.cmd" -ucrt64 -defterm -no-start -here -c "./tools/ffmpeg/build-ffmpeg.sh"
if errorlevel 1 (
    echo.
    echo  The build didn't finish. Send the lines above to Claude.
    pause
    exit /b 1
)

echo.
echo  Made tools\ffmpeg\ffmpeg-small.exe. Wheelhouse doesn't use this new one until it's copied over
echo  tools\ffmpeg\ffmpeg.exe ^(test it first: ask Claude^) and build.cmd is run again.
pause
exit /b 0

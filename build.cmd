@echo off
setlocal
title Build Wheelhouse
cd /d "%~dp0"

echo.
echo  ==========================================
echo    Wheelhouse - build and start
echo  ==========================================
echo.

rem --- 1. Is the .NET SDK installed? -------------------------------------------
where dotnet >nul 2>nul
if errorlevel 1 goto :nosdk
dotnet --list-sdks 2>nul | findstr /r "^[89]\. ^1[0-9]\." >nul
if errorlevel 1 goto :nosdk

rem --- 2. Wheelhouse must be closed so its files can be replaced -------------
tasklist /fi "imagename eq Wheelhouse.exe" 2>nul | find /i "Wheelhouse.exe" >nul
if not errorlevel 1 (
    echo  Wheelhouse is running. Please close it, then press any key to continue.
    pause >nul
)

rem --- 3. Build ---------------------------------------------------------------
echo  Building... The first build downloads a few packages and takes a minute or two.
echo.
dotnet publish "src\Wheelhouse.App\Wheelhouse.App.csproj" -c Release -r win-x64 --self-contained false -o "%~dp0Wheelhouse" > "%~dp0build-log.txt" 2>&1
if errorlevel 1 goto :failed

rem --- 4. Desktop shortcut (only the first time) ------------------------------
if not exist "%USERPROFILE%\Desktop\Wheelhouse.lnk" (
    powershell -NoProfile -ExecutionPolicy Bypass -Command "$s=(New-Object -ComObject WScript.Shell).CreateShortcut([Environment]::GetFolderPath('Desktop')+'\Wheelhouse.lnk'); $s.TargetPath='%~dp0Wheelhouse\Wheelhouse.exe'; $s.WorkingDirectory='%~dp0Wheelhouse'; $s.Save()" >nul 2>nul
    echo  Added a Wheelhouse shortcut to your desktop.
)

echo  Done! Starting Wheelhouse...
start "" "%~dp0Wheelhouse\Wheelhouse.exe"
timeout /t 3 >nul
exit /b 0

:nosdk
echo  The .NET 8 SDK isn't installed yet. It's free from Microsoft.
echo.
echo  1. On the page that opens, under ".NET 8.0", find "SDK" and download
echo     the Windows x64 installer.
echo  2. Run the installer (just click through).
echo  3. Double-click build.cmd again.
echo.
start "" "https://dotnet.microsoft.com/download/dotnet/8.0"
pause
exit /b 1

:failed
echo  The build didn't finish. The details are in build-log.txt (opening it now).
echo  Send that file, or copy the lines that say "error", to Claude and it will fix them.
echo.
start "" notepad "%~dp0build-log.txt"
pause
exit /b 1

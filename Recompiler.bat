@echo off
rem Recompiles BrainUp.exe from the code in the app folder, and shows what changed.
chcp 65001 >nul
cd /d "%~dp0"
title Recompile BrainUp
set PS=powershell -NoProfile -ExecutionPolicy Bypass -Command "[Console]::OutputEncoding=[Text.Encoding]::UTF8;

echo.
echo  Files changed since the last BrainUp.exe
echo  ------------------------------------------------
%PS% $exe = Get-Item 'BrainUp.exe' -ErrorAction SilentlyContinue; $t = if ($exe) { $exe.LastWriteTime } else { [datetime]::MinValue }; if ($exe) { '  BrainUp.exe compiled on {0:yyyy-MM-dd HH:mm}' -f $t; '' }; $c = Get-ChildItem app -File | Where-Object { $_.LastWriteTime -gt $t -and $_.Extension -in '.cs','.xaml','.ps1','.png','.ico','.gz' }; if ($c) { $c | Sort-Object LastWriteTime | ForEach-Object { '  {0:MM-dd HH:mm}   {1}' -f $_.LastWriteTime, $_.Name } } else { '  None: BrainUp.exe is already up to date.' }"

echo.
echo  Latest change noted in CHANGEMENTS.txt
echo  --------------------------------------------
%PS% $l = Get-Content 'CHANGEMENTS.txt' -Encoding UTF8; $i = 3; while ($i -lt $l.Count -and $l[$i].Trim()) { '  ' + $l[$i]; $i++ }"
echo.

:check
rem The .exe is locked as long as BrainUp is running from this folder.
if not exist BrainUp.exe goto build
powershell -NoProfile -Command "try { [IO.File]::Open('BrainUp.exe', 'Open', 'ReadWrite', 'None').Close() } catch { exit 1 }"
if not errorlevel 1 goto build
echo  BrainUp is open: you have to quit it to replace the .exe.
echo  Right-click its icon near the clock, then Quit.
echo  Press a key when it's done.
pause >nul
goto check

:build
echo  Compiling...
powershell -NoProfile -ExecutionPolicy Bypass -File app\build.ps1
if errorlevel 1 goto fail
echo.
echo  Protection (obfuscating the exe and the site)...
powershell -NoProfile -ExecutionPolicy Bypass -File obfusquer.ps1
echo.
echo  Done: BrainUp.exe is recompiled and protected.
echo.
pause
exit /b 0

:fail
echo.
echo  Compilation failed: the error message is right above.
echo.
pause
exit /b 1

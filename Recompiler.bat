@echo off
rem Recompile BrainUp.exe a partir du code du dossier app, et montre ce qui a change.
chcp 65001 >nul
cd /d "%~dp0"
title Recompiler BrainUp
set PS=powershell -NoProfile -ExecutionPolicy Bypass -Command "[Console]::OutputEncoding=[Text.Encoding]::UTF8;

echo.
echo  Fichiers changés depuis le dernier BrainUp.exe
echo  ------------------------------------------------
%PS% $exe = Get-Item 'BrainUp.exe' -ErrorAction SilentlyContinue; $t = if ($exe) { $exe.LastWriteTime } else { [datetime]::MinValue }; if ($exe) { '  BrainUp.exe compilé le {0:dd\/MM\/yyyy à HH:mm}' -f $t; '' }; $c = Get-ChildItem app -File | Where-Object { $_.LastWriteTime -gt $t -and $_.Extension -in '.cs','.xaml','.ps1','.png','.ico','.gz' }; if ($c) { $c | Sort-Object LastWriteTime | ForEach-Object { '  {0:dd\/MM à HH:mm}   {1}' -f $_.LastWriteTime, $_.Name } } else { '  Aucun : BrainUp.exe est déjà à jour.' }"

echo.
echo  Dernier changement noté dans CHANGEMENTS.txt
echo  --------------------------------------------
%PS% $l = Get-Content 'CHANGEMENTS.txt' -Encoding UTF8; $i = 3; while ($i -lt $l.Count -and $l[$i].Trim()) { '  ' + $l[$i]; $i++ }"
echo.

:check
rem Le .exe est bloqué tant que BrainUp tourne depuis ce dossier.
if not exist BrainUp.exe goto build
powershell -NoProfile -Command "try { [IO.File]::Open('BrainUp.exe', 'Open', 'ReadWrite', 'None').Close() } catch { exit 1 }"
if not errorlevel 1 goto build
echo  BrainUp est ouvert : il faut le quitter pour remplacer le .exe.
echo  Clic droit sur son icône près de l'horloge, puis Quitter.
echo  Appuie sur une touche quand c'est fait.
pause >nul
goto check

:build
echo  Compilation...
powershell -NoProfile -ExecutionPolicy Bypass -File app\build.ps1
if errorlevel 1 goto fail
echo.
echo  Protection (obfuscation de l'exe et du site)...
powershell -NoProfile -ExecutionPolicy Bypass -File obfusquer.ps1
echo.
echo  C'est fait : BrainUp.exe est recompilé et protégé.
echo.
pause
exit /b 0

:fail
echo.
echo  La compilation a échoué : le message d'erreur est juste au-dessus.
echo.
pause
exit /b 1

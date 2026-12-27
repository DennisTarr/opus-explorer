@echo off
rem Removes Opus Explorer. Settings and collections in %APPDATA%\Opus Explorer stay.
setlocal
set "DST=%ProgramFiles%\Opus Explorer"
if /i not "%~dp0"=="%DST%\" (echo Start this from "%DST%". & pause & exit /b 1)
fltmc >nul 2>&1
if errorlevel 1 (powershell -NoProfile -Command "Start-Process -FilePath '%~f0' -ArgumentList '%~1' -Verb RunAs" & exit /b)
cd /d "%SystemRoot%"
if /i "%~1"=="/quiet" goto go
choice /c YN /n /m "Remove Opus Explorer? Your settings stay. (Y/N) "
if errorlevel 2 exit /b 0
:go
start "" /wait "%DST%\OpusExplorer.exe" --desktop-stop
2>nul (>>"%DST%\OpusExplorer.exe" (call )) && goto free
echo Please close Opus Explorer first.
if /i not "%~1"=="/quiet" pause
exit /b 2
:free
rem folders open as before again
start "" /wait "%DST%\OpusExplorer.exe" --substitution-off
del /q "%DST%\OpusExplorer.exe" "%DST%\OpusExplorer.old.exe" "%DST%\THIRD-PARTY.md" "%DST%\tools\7z.exe" "%DST%\tools\7z.dll" "%DST%\tools\ffmpeg.exe" 2>nul
rmdir "%DST%\tools" 2>nul
del /q "%ProgramData%\Microsoft\Windows\Start Menu\Programs\Opus Explorer.lnk" 2>nul
reg delete "HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Opus Explorer" /f >nul 2>&1
rem the last line removes this file while it runs
(goto) 2>nul & del /q "%DST%\uninstall.bat" & rmdir "%DST%"

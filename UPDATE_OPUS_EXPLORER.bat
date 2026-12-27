@echo off
rem Installs the new build from out-new to Program Files, keeps the old exe as OpusExplorer.old.exe, starts the program.
rem /quiet: no waiting, no questions, no start. Exit code 2: the program is running, nothing was changed.
setlocal
cd /d "%~dp0"
set "DST=%ProgramFiles%\Opus Explorer"
set "KEY=HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Opus Explorer"
set "QUIET="
if /i "%~1"=="/quiet" set "QUIET=1"
if not exist "out-new\OpusExplorer.exe" (echo There is no new version. & call :hold & exit /b 1)
if not exist "out-new\tools\7z.exe" (echo out-new is not complete, tools are missing. & call :hold & exit /b 1)
fltmc >nul 2>&1
if not errorlevel 1 goto admin
if defined QUIET (echo Administrator rights are needed. & exit /b 1)
powershell -NoProfile -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
exit /b
:admin
if not exist "%DST%" mkdir "%DST%"
rem the small process that waits for a double-click on the desktop
start "" /wait "out-new\OpusExplorer.exe" --desktop-stop
set "told="
:wait
if not exist "%DST%\OpusExplorer.exe" goto free
rem a running program cannot be opened for writing
2>nul (>>"%DST%\OpusExplorer.exe" (call )) && goto free
if defined QUIET exit /b 2
if not defined told echo Please close Opus Explorer. The update continues by itself.
set told=1
ping -n 2 127.0.0.1 >nul
goto wait
:free
if exist "%DST%\OpusExplorer.exe" copy /y "%DST%\OpusExplorer.exe" "%DST%\OpusExplorer.old.exe" >nul
xcopy /y /e /i /q /d "out-new\tools" "%DST%\tools" >nul
if errorlevel 1 (echo The tools could not be copied, the program was not changed. & call :hold & exit /b 1)
copy /y "out-new\OpusExplorer.exe" "%DST%\OpusExplorer.exe" >nul
if not errorlevel 1 goto copied
if exist "%DST%\OpusExplorer.old.exe" copy /y "%DST%\OpusExplorer.old.exe" "%DST%\OpusExplorer.exe" >nul
echo Update failed, the old version is back.
call :hold
exit /b 1
:copied
copy /y "uninstall.bat" "%DST%\uninstall.bat" >nul
copy /y "THIRD-PARTY.md" "%DST%\THIRD-PARTY.md" >nul
powershell -NoProfile -Command "$l=(New-Object -ComObject WScript.Shell).CreateShortcut($env:ProgramData+'\Microsoft\Windows\Start Menu\Programs\Opus Explorer.lnk'); $l.TargetPath=$env:DST+'\OpusExplorer.exe'; $l.WorkingDirectory=$env:DST; $l.Save()"
for /f "delims=" %%v in ('powershell -NoProfile -Command "(Get-Item ($env:DST+'\OpusExplorer.exe')).VersionInfo.ProductVersion.Split('+')[0]"') do set "VER=%%v"
reg add "%KEY%" /f /v DisplayName /d "Opus Explorer" >nul
reg add "%KEY%" /f /v DisplayVersion /d "%VER%" >nul
reg add "%KEY%" /f /v DisplayIcon /d "%DST%\OpusExplorer.exe" >nul
reg add "%KEY%" /f /v InstallLocation /d "%DST%" >nul
reg add "%KEY%" /f /v UninstallString /d "\"%DST%\uninstall.bat\"" >nul
reg add "%KEY%" /f /v NoModify /t REG_DWORD /d 1 >nul
reg add "%KEY%" /f /v NoRepair /t REG_DWORD /d 1 >nul
reg add "%KEY%" /f /v EstimatedSize /t REG_DWORD /d 145000 >nul
rd /s /q "out-new"
echo Opus Explorer %VER% is installed.
rem through Explorer, so that the program runs without administrator rights
if not defined QUIET explorer.exe "%DST%\OpusExplorer.exe"
exit /b 0
:hold
if not defined QUIET pause
exit /b

@echo off
setlocal DisableDelayedExpansion
if /i "%~1"=="--session" goto session

pushd "%~dp0" || exit /b 1
set "cmdExe=%ComSpec%"
if not defined cmdExe set "cmdExe=%SystemRoot%\System32\cmd.exe"
start "HarukaStudio CLI" "%cmdExe%" /d /k HarukaStudio.Terminal.cmd --session
popd
exit /b

:session
title HarukaStudio CLI
"%~dp0HarukaStudio.CLI.exe" --help

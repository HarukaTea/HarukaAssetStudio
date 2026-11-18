@echo off
setlocal DisableDelayedExpansion
if /i "%~1"=="--session" goto session

pushd "%~dp0" || exit /b 1
set "wezterm="
if exist "%~dp0terminal\wezterm\wezterm-gui.exe" (
    set "wezterm=%~dp0terminal\wezterm\wezterm-gui.exe"
    if not defined WEZTERM_CONFIG_FILE set "WEZTERM_CONFIG_FILE=%~dp0HarukaStudio.WezTerm.lua"
)
if not defined wezterm for %%I in (wezterm-gui.exe) do set "wezterm=%%~$PATH:I"
if not defined wezterm if exist "%ProgramFiles%\WezTerm\wezterm-gui.exe" set "wezterm=%ProgramFiles%\WezTerm\wezterm-gui.exe"

if defined wezterm (
    start "" "%wezterm%" start --always-new-process --cwd "%CD%" -- "%ComSpec%" /d /k HarukaStudio.Terminal.cmd --session
) else (
    start "" "%ComSpec%" /d /k HarukaStudio.Terminal.cmd --session
)
popd
exit /b

:session
if exist "%~dp0terminal\clink\clink_x64.exe" (
    "%~dp0terminal\clink\clink_x64.exe" inject --quiet --profile "%LOCALAPPDATA%\HarukaStudio\Clink"
    goto help
)
set "clink="
for %%I in (clink_x64.exe clink.exe) do if not defined clink set "clink=%%~$PATH:I"
if not defined clink if exist "%ProgramFiles(x86)%\clink\clink_x64.exe" set "clink=%ProgramFiles(x86)%\clink\clink_x64.exe"
if not defined clink if exist "%ProgramFiles%\clink\clink_x64.exe" set "clink=%ProgramFiles%\clink\clink_x64.exe"
if defined clink "%clink%" inject --quiet

:help
"%~dp0HarukaStudio.CLI.exe" --help

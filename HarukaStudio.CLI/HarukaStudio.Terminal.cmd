@echo off
setlocal DisableDelayedExpansion
if /i "%~1"=="--session" goto session

pushd "%~dp0" || exit /b 1
set "alacritty="
set "terminalConfig=%HARUKA_ALACRITTY_CONFIG%"
if exist "%~dp0terminal\alacritty\alacritty.exe" (
    set "alacritty=%~dp0terminal\alacritty\alacritty.exe"
    if not defined terminalConfig if exist "%~dp0HarukaStudio.Alacritty.toml" set "terminalConfig=%~dp0HarukaStudio.Alacritty.toml"
)
if not defined alacritty for %%I in (alacritty.exe) do set "alacritty=%%~$PATH:I"
if not defined alacritty if exist "%ProgramFiles%\Alacritty\alacritty.exe" set "alacritty=%ProgramFiles%\Alacritty\alacritty.exe"

if defined alacritty (
    if defined terminalConfig (
        start "" "%alacritty%" --config-file "%terminalConfig%" --working-directory "%CD%" -e "%ComSpec%" /d /k HarukaStudio.Terminal.cmd --session
    ) else (
        start "" "%alacritty%" --working-directory "%CD%" -e "%ComSpec%" /d /k HarukaStudio.Terminal.cmd --session
    )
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

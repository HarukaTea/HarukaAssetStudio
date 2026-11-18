HarukaStudio CLI · Windows x64

Extract the entire ZIP and open HarukaStudio.Terminal.cmd. The terminal displays help and leaves the prompt ready for commands.
Batch scripts can run HarukaStudio.CLI.exe directly.

Export example
HarukaStudio.CLI.exe "D:\GameAssets" "D:\Exports" --types Texture2D Sprite

The package includes .NET 11, Alacritty, and Clink.
Edit HarukaStudio.Alacritty.toml to customize the terminal, or set HARUKA_ALACRITTY_CONFIG to use your own Alacritty configuration.
The terminal theme uses JetBrainsMono Nerd Font. If needed, install the Medium and Bold fonts from terminal/fonts.
Clink stores user settings and history in
%LOCALAPPDATA%\HarukaStudio\Clink by default. Set CLINK_PROFILE to use a different directory.

Third-party software

Alacritty 0.17.0
https://github.com/alacritty/alacritty/releases/tag/v0.17.0
See terminal/alacritty/LICENSE-APACHE and LICENSE-MIT for the licenses.

Clink 1.9.36.af9152
https://github.com/chrisant996/clink/releases/tag/v1.9.36
See terminal/clink/LICENSE for the GPLv3 license and sources/clink-1.9.36-source.tar.gz for the corresponding source code.

JetBrainsMono Nerd Font 3.5.1
https://github.com/ryanoasis/nerd-fonts/releases/tag/v3.5.1
See terminal/fonts/OFL.txt for the font license and terminal/alacritty/THEME-LICENSE for the terminal theme license.

.NET 11 Windows x64
https://github.com/dotnet/runtime
See terminal/dotnet-notices for the license and third-party notices.

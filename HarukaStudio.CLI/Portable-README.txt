HarukaStudio CLI · Windows x64

解压整个 ZIP，双击 HarukaStudio.Terminal.cmd。窗口会显示帮助并保留命令提示符。
批量脚本可直接运行 HarukaStudio.CLI.exe。

导出示例
HarukaStudio.CLI.exe "D:\GameAssets" "D:\Exports" --types Texture2D Sprite

包内自带 .NET 11、WezTerm 和 Clink。编辑 HarukaStudio.WezTerm.lua 可调整终端外观，
也可通过 WEZTERM_CONFIG_FILE 指向现有配置。Clink 默认将用户设置和历史记录保存在
%LOCALAPPDATA%\HarukaStudio\Clink。使用 CLINK_PROFILE 可指定自己的配置目录。

第三方软件

WezTerm 20240203-110809-5046fc22
https://github.com/wezterm/wezterm/releases/tag/20240203-110809-5046fc22
WezTerm 的许可证及内置字体授权见 terminal/wezterm/LICENSE.md 和 LICENSE-OFL.txt。

Clink 1.9.36.af9152
https://github.com/chrisant996/clink/releases/tag/v1.9.36
GPLv3 许可证见 terminal/clink/LICENSE。此版本对应源码见 sources/clink-1.9.36-source.tar.gz。

.NET 11 Windows x64
https://github.com/dotnet/runtime
许可证及第三方声明见 terminal/dotnet-notices。

# HarukaStudio

HarukaStudio 是一款基于 Anime Studio 和 AssetStudio 的 Windows 原神资源浏览与导出工具。

项目在 [HarukaTea/HarukaGIStudio](https://github.com/HarukaTea/HarukaGIStudio) 独立维护，支持原神正式服（Live）资源。命令行中的格式名为 `GI`。

面向使用者的改动见[更新日志](Changelog.md)，验证结果和待办事项见[项目进度](PROGRESS.md)，维护方式见[仓库约定](AGENTS.md)。

## 功能

- 加载 Unity 资源包、原神加密容器和分片资源。
- 浏览和筛选资源，预览纹理、模型、音频和文本。
- 导出纹理、网格、带动画的 FBX 模型、音频、着色器和结构化数据。
- 生成 CAB 依赖映射和资源映射（AssetMap），用 AssetIndex 还原原神资源路径，并比较不同版本的资源。
- 在图形界面中交互式导出，或通过命令行批量导出。

项目已移除其他游戏的适配、UnityCN 密钥管理以及《崩坏：星穹铁道》和《绝区零》的动画库。原神仍使用共用的 Unity 读取器和编解码器，因此继续保留这些组件。

## 使用方法

在 Windows x64 上使用发行包时，先安装 x64 版 .NET 11 桌面运行时和 Microsoft Edge WebView2 Runtime，并将启动程序与 `bin` 文件夹放在同一目录下。双击 `HarukaStudio.exe` 会以最大化窗口打开工作台。还原后，窗口在主屏幕居中，宽高各占可用区域的 70%。选择文件或文件夹即可浏览、预览和导出资源。

桌面工作台的中英文使用随包提供的梦源黑体简体版 W17。字体许可证位于 `bin/web/fonts/DreamHanSans-OFL.txt`。

启用桌面端的「调试终端」选项时，随包的 Alacritty 会打开 104 列 × 26 行的只读窗口，显示英文彩色日志。手动关闭日志窗口会让桌面程序正常退出。

批量导出时，在发行包目录下打开 PowerShell，将示例中的输入和输出路径换成你的实际路径。第一条命令用于导出纹理和精灵，第二条演示如何在现有脚本中显式指定默认的正式服格式。

```powershell
.\HarukaStudio.CLI.exe "D:\GameAssets" "D:\Exports" --types Texture2D Sprite --export_type Convert
.\HarukaStudio.CLI.exe "D:\GameAssets" "D:\Exports" --game GI
```

运行 `.\HarukaStudio.CLI.exe --help` 可查看筛选、分组和映射选项。

CLI 的运行日志会输出到终端，同时写入发行包的 `bin/cli-log.txt`。上一次运行保存在 `bin/cli-log_prev.txt`。在 `bin/HarukaStudio.CLI.dll.config` 中可关闭 `enableFileLogging`。

### CLI 便携包

将 `HarukaStudio.CLI-win-x64.zip` 完整解压后，双击 `HarukaStudio.Terminal.cmd`。包内自带 .NET 11、Alacritty 和 Clink。窗口会显示帮助，随后可输入导出命令。批量脚本也可以直接调用 `HarukaStudio.CLI.exe`。

编辑包内的 `HarukaStudio.Alacritty.toml` 可调整终端外观，或者用 `HARUKA_ALACRITTY_CONFIG` 指向自己的 Alacritty 配置。缺少 JetBrainsMono Nerd Font 时，可安装 `terminal/fonts` 中附带的字体。Clink 的默认用户目录是 `%LOCALAPPDATA%\HarukaStudio\Clink`。

在交互式终端中，帮助标题和日志级别会以颜色区分。设置 `NO_COLOR` 可关闭颜色，重定向输出也会自动使用纯文本。

正式服格式继续使用 ID 2，以兼容现有的正式服 AssetMap 和图形界面设置。原先选用已移除格式的设置会恢复为正式服格式。程序会拒绝非正式服的映射文件和命令行格式名。

## 构建

安装 .NET 11 SDK 后，在仓库根目录运行相应命令，即可单独构建所需程序。构建桌面端需要 Node.js（20.19 及以上的 20.x，或 22.12 及以上）和 pnpm 12.18.0。它会按 `pnpm-lock.yaml` 安装前端依赖、检查 TypeScript 类型并生成离线页面。

```powershell
dotnet build HarukaStudio.Desktop -c Release
dotnet build HarukaStudio.CLI -c Release
```

要一起构建和打包桌面端和 CLI，可在仓库根目录运行以下命令。

```powershell
.\build.ps1
```

脚本使用独立安装的 .NET SDK 和 `HarukaStudio.Libraries` 中预编译的原生库，生成依赖 .NET 运行时的发行目录 `dist/net11.0-windows` 和分发 ZIP `dist/net11.0-windows.zip`。发行包包含 `HarukaStudio.exe` 和 `HarukaStudio.CLI.exe`、完整的 x64 发行文件和 `sources/` 下的 Clink 源码归档。临时构建和下载缓存位于 `artifacts/packaging/`。

要制作可直接分发的 CLI 便携包，运行 `.\build-cli.ps1`。脚本会验证官方终端组件的校验值，并生成 `dist/HarukaStudio.CLI-win-x64.zip`。

重新编译原生代码需要 Visual Studio C++ v143 工具集和 Windows SDK。重新编译 `HarukaStudio.FBXNative` 还需要 Autodesk FBX SDK 2020.3.7。原神的动画解码使用 `HarukaStudio.ACL.MHY` 和 `HarukaStudio.ACL.DB`。

### 开发 WebView 界面

`HarukaStudio.Desktop` 承载 WebView2、系统对话框和资源操作，`HarukaStudio.Web` 提供 Vue 3、Vite 和 TypeScript 工作台。从仓库根目录打开两个 PowerShell 窗口。先在第一个窗口启动开发服务。

```powershell
pnpm --dir HarukaStudio.Web install --frozen-lockfile
pnpm --dir HarukaStudio.Web run dev
```

再在第二个窗口启动桌面宿主，修改 Vue 组件即可在窗口中看到热更新。

```powershell
dotnet run --project HarukaStudio.Desktop -- --web-dev
```

桌面工作台固定使用深色模式。顶部命令区可打开文件、文件夹和映射浏览器，以及调用导出操作。左侧切换「预览」和「序列化数据」，右侧浏览场景层级、资源列表和资源类型。属性面板显示并筛选选中项的信息。拖动两处分隔线可调整预览区宽度和属性面板高度。工作台动效遵循 Windows 的动画效果设置。

菜单、场景树、资源与类型列表、预览、序列化数据、映射浏览器和导出选项都在 Web 工作台中运行。三维模型使用 WebGL 2，音频使用 FMOD，文件与目录选择使用 Windows 对话框。在发行目录直接打开 `HarukaStudio.exe` 即可运行离线界面。Node.js 只用于开发和构建。

## 验证

```powershell
dotnet run --project HarukaStudio.SmokeTests -c Release
```

冒烟测试覆盖旧版映射 ID、已移除格式的拒绝处理、设置迁移、正式服未压缩 UnityFS 资源提取、命令行默认值以及原生动画库初始化。加密游戏文件的读取和动画导出仍需使用对应版本的原神资源样本验证。

---

# 贡献者 ✨

感谢以下贡献者。

<!-- ALL-CONTRIBUTORS-LIST:START - Do not remove or modify this section -->
<!-- prettier-ignore-start -->
<!-- markdownlint-disable -->
<table>
  <tbody>
    <tr>
      <td align="center" valign="top" width="14.28%"><a href="https://github.com/hrothgar234567"><img src="https://avatars.githubusercontent.com/u/215089974?v=4?s=100" width="100px;" alt="hrothgar234567"/><br /><sub><b>hrothgar234567</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/commits?author=hrothgar234567" title="Code">💻</a> <a href="https://github.com/Escartem/AnimeStudio/pulls?q=is%3Apr+reviewed-by%3Ahrothgar234567" title="Reviewed Pull Requests">👀</a> <a href="#ideas-hrothgar234567" title="Ideas, Planning, & Feedback">🤔</a> <a href="#question-hrothgar234567" title="Answering Questions">💬</a> <a href="#platform-hrothgar234567" title="Packaging/porting to new platform">📦</a> <a href="#security-hrothgar234567" title="Security">🛡️</a></td>
      <td align="center" valign="top" width="14.28%"><a href="https://soundcloud.com/eleiyas/"><img src="https://avatars.githubusercontent.com/u/16349939?v=4?s=100" width="100px;" alt="Elliot Bastiani"/><br /><sub><b>Elliot Bastiani</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/commits?author=Eleiyas" title="Code">💻</a> <a href="#ideas-Eleiyas" title="Ideas, Planning, & Feedback">🤔</a></td>
      <td align="center" valign="top" width="14.28%"><a href="https://github.com/yarik0chka"><img src="https://avatars.githubusercontent.com/u/64433879?v=4?s=100" width="100px;" alt="yarik0chka"/><br /><sub><b>yarik0chka</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/commits?author=yarik0chka" title="Code">💻</a> <a href="https://github.com/Escartem/AnimeStudio/issues?q=author%3Ayarik0chka" title="Bug reports">🐛</a> <a href="#question-yarik0chka" title="Answering Questions">💬</a></td>
      <td align="center" valign="top" width="14.28%"><a href="https://www.youtube.com/c/Manashiku"><img src="https://avatars.githubusercontent.com/u/46613923?v=4?s=100" width="100px;" alt="manashiku"/><br /><sub><b>manashiku</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/commits?author=Manashiku" title="Code">💻</a> <a href="https://github.com/Escartem/AnimeStudio/issues?q=author%3AManashiku" title="Bug reports">🐛</a></td>
      <td align="center" valign="top" width="14.28%"><a href="https://github.com/Razmoth"><img src="https://avatars.githubusercontent.com/u/32140579?v=4?s=100" width="100px;" alt="Razmoth"/><br /><sub><b>Razmoth</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/commits?author=Razmoth" title="Code">💻</a> <a href="https://github.com/Escartem/AnimeStudio/issues?q=author%3ARazmoth" title="Bug reports">🐛</a> <a href="#ideas-Razmoth" title="Ideas, Planning, & Feedback">🤔</a> <a href="#research-Razmoth" title="Research">🔬</a></td>
      <td align="center" valign="top" width="14.28%"><a href="https://github.com/Dimbreath"><img src="https://avatars.githubusercontent.com/u/1474840?v=4?s=100" width="100px;" alt="Dimbreath"/><br /><sub><b>Dimbreath</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/issues?q=author%3ADimbreath" title="Bug reports">🐛</a></td>
      <td align="center" valign="top" width="14.28%"><a href="https://github.com/LukeFZ"><img src="https://avatars.githubusercontent.com/u/17146677?v=4?s=100" width="100px;" alt="Luke"/><br /><sub><b>Luke</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/issues?q=author%3ALukeFZ" title="Bug reports">🐛</a> <a href="#security-LukeFZ" title="Security">🛡️</a></td>
    </tr>
    <tr>
      <td align="center" valign="top" width="14.28%"><a href="https://github.com/aelurum"><img src="https://avatars.githubusercontent.com/u/6244109?v=4?s=100" width="100px;" alt="VaDiM"/><br /><sub><b>VaDiM</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/commits?author=aelurum" title="Code">💻</a></td>
      <td align="center" valign="top" width="14.28%"><a href="https://festivity.moe/"><img src="https://avatars.githubusercontent.com/u/77230051?v=4?s=100" width="100px;" alt="festivity"/><br /><sub><b>festivity</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/commits?author=festivities" title="Code">💻</a></td>
      <td align="center" valign="top" width="14.28%"><a href="https://github.com/MiemieMethod"><img src="https://avatars.githubusercontent.com/u/40489495?v=4?s=100" width="100px;" alt="方法放寒假"/><br /><sub><b>方法放寒假</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/commits?author=MiemieMethod" title="Code">💻</a> <a href="#platform-MiemieMethod" title="Packaging/porting to new platform">📦</a></td>
      <td align="center" valign="top" width="14.28%"><a href="https://github.com/jokelbaf"><img src="https://avatars.githubusercontent.com/u/60827680?v=4?s=100" width="100px;" alt="JokelBaf"/><br /><sub><b>JokelBaf</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/commits?author=jokelbaf" title="Code">💻</a></td>
      <td align="center" valign="top" width="14.28%"><a href="https://github.com/formagGinoo"><img src="https://avatars.githubusercontent.com/u/67542068?v=4?s=100" width="100px;" alt="formagGino"/><br /><sub><b>formagGino</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/commits?author=formagGinoo" title="Code">💻</a> <a href="#platform-formagGinoo" title="Packaging/porting to new platform">📦</a></td>
      <td align="center" valign="top" width="14.28%"><a href="https://github.com/hashblen"><img src="https://avatars.githubusercontent.com/u/62646051?v=4?s=100" width="100px;" alt="Hashblen"/><br /><sub><b>Hashblen</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/issues?q=author%3Ahashblen" title="Bug reports">🐛</a> <a href="https://github.com/Escartem/AnimeStudio/commits?author=hashblen" title="Code">💻</a></td>
      <td align="center" valign="top" width="14.28%"><a href="https://github.com/Sieluna"><img src="https://avatars.githubusercontent.com/u/88884784?v=4?s=100" width="100px;" alt="Sieluna"/><br /><sub><b>Sieluna</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/commits?author=Sieluna" title="Code">💻</a> <a href="#infra-Sieluna" title="Infrastructure (Hosting, Build-Tools, etc)">🚇</a></td>
    </tr>
    <tr>
      <td align="center" valign="top" width="14.28%"><a href="https://github.com/1004452714"><img src="https://avatars.githubusercontent.com/u/28773469?v=4?s=100" width="100px;" alt="DarkFlameMaster"/><br /><sub><b>DarkFlameMaster</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/issues?q=author%3A1004452714" title="Bug reports">🐛</a></td>
      <td align="center" valign="top" width="14.28%"><a href="https://github.com/SherkeyXD"><img src="https://avatars.githubusercontent.com/u/57581480?v=4?s=100" width="100px;" alt="SherkeyXD"/><br /><sub><b>SherkeyXD</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/commits?author=SherkeyXD" title="Code">💻</a> <a href="https://github.com/Escartem/AnimeStudio/issues?q=author%3ASherkeyXD" title="Bug reports">🐛</a></td>
      <td align="center" valign="top" width="14.28%"><a href="https://github.com/djpadbit"><img src="https://avatars.githubusercontent.com/u/9431263?v=4?s=100" width="100px;" alt="djpadbit"/><br /><sub><b>djpadbit</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/commits?author=djpadbit" title="Code">💻</a> <a href="#platform-djpadbit" title="Packaging/porting to new platform">📦</a></td>
      <td align="center" valign="top" width="14.28%"><a href="https://github.com/tserj"><img src="https://avatars.githubusercontent.com/u/17748861?v=4?s=100" width="100px;" alt="tserj"/><br /><sub><b>tserj</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/issues?q=author%3Atserj" title="Bug reports">🐛</a></td>
      <td align="center" valign="top" width="14.28%"><a href="http://momokko.moe"><img src="https://avatars.githubusercontent.com/u/78632509?v=4?s=100" width="100px;" alt="綾瀬桃桃"/><br /><sub><b>綾瀬桃桃</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/issues?q=author%3AMomoko-Ayase" title="Bug reports">🐛</a> <a href="https://github.com/Escartem/AnimeStudio/commits?author=Momoko-Ayase" title="Code">💻</a></td>
      <td align="center" valign="top" width="14.28%"><a href="https://github.com/bbdd2729"><img src="https://avatars.githubusercontent.com/u/179790579?v=4?s=100" width="100px;" alt="bbdd"/><br /><sub><b>bbdd</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/commits?author=bbdd2729" title="Code">💻</a></td>
      <td align="center" valign="top" width="14.28%"><a href="https://github.com/ihzgniqgnem"><img src="https://avatars.githubusercontent.com/u/161725897?v=4?s=100" width="100px;" alt="ihzgniqgnem"/><br /><sub><b>ihzgniqgnem</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/issues?q=author%3Aihzgniqgnem" title="Bug reports">🐛</a> <a href="https://github.com/Escartem/AnimeStudio/commits?author=ihzgniqgnem" title="Code">💻</a></td>
    </tr>
    <tr>
      <td align="center" valign="top" width="14.28%"><a href="https://github.com/Koko-boya"><img src="https://avatars.githubusercontent.com/u/53186299?v=4?s=100" width="100px;" alt="Koks"/><br /><sub><b>Koks</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/commits?author=Koko-boya" title="Code">💻</a></td>
      <td align="center" valign="top" width="14.28%"><a href="https://github.com/xiaoding521234"><img src="https://avatars.githubusercontent.com/u/167662303?v=4?s=100" width="100px;" alt="xiaoding521234"/><br /><sub><b>xiaoding521234</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/commits?author=xiaoding521234" title="Code">💻</a> <a href="https://github.com/Escartem/AnimeStudio/issues?q=author%3Axiaoding521234" title="Bug reports">🐛</a></td>
      <td align="center" valign="top" width="14.28%"><a href="https://github.com/Melioli"><img src="https://avatars.githubusercontent.com/u/31974197?v=4?s=100" width="100px;" alt="Meliodas"/><br /><sub><b>Meliodas</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/issues?q=author%3AMelioli" title="Bug reports">🐛</a></td>
      <td align="center" valign="top" width="14.28%"><a href="https://github.com/YinCQL"><img src="https://avatars.githubusercontent.com/u/71113782?v=4?s=100" width="100px;" alt="YinCQL"/><br /><sub><b>YinCQL</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/issues?q=author%3AYinCQL" title="Bug reports">🐛</a></td>
      <td align="center" valign="top" width="14.28%"><a href="https://github.com/Hellyon"><img src="https://avatars.githubusercontent.com/u/33961650?v=4?s=100" width="100px;" alt="Ilyace Benjelloun"/><br /><sub><b>Ilyace Benjelloun</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/issues?q=author%3AHellyon" title="Bug reports">🐛</a></td>
    </tr>
  </tbody>
</table>

<!-- markdownlint-restore -->
<!-- prettier-ignore-end -->

<!-- ALL-CONTRIBUTORS-LIST:END -->

欢迎以各种方式参与贡献！

---

# 致谢

Anime Studio 派生自 Razmoth 的 [Studio](https://github.com/RazTools/Studio)，而 Studio 派生自 Perfare 的 [AssetStudio](https://github.com/Perfare/AssetStudio)。Razmoth 停止维护仓库后，游戏更新陆续导致部分功能失效。多个分支分别修复了不同的问题，这些修复分散在各自的分支中。Anime Studio 旨在汇集这些修复，其大部分代码源自 Studio 和 AssetStudio。

原生组件使用了以下项目。

- Kraken 解压使用 powzix 的 ooz，通过 zao 的分支引入。[ooz](https://github.com/powzix/ooz) · [zao 的分支](https://github.com/zao/ooz)
- FBX 导出使用 Autodesk 的 FBX SDK，封装代码基于 Perfare 和 hozuki 的工作。[FBX SDK](https://aps.autodesk.com/developer/overview/fbx-sdk)
- 着色器反编译使用 3Dmigoto 和 Unity 的 HLSLcc。[3Dmigoto](https://github.com/bo3b/3Dmigoto) · [HLSLcc](https://github.com/Unity-Technologies/HLSLcc)
- 动画解压使用 Nicholas Frechette 的 ACL 和 RTM，封装代码由 Razmoth 编写。[ACL](https://github.com/nfrechette/acl) · [RTM](https://github.com/nfrechette/rtm)
- 音频预览和导出使用 Firelight Technologies 的 FMOD Engine。[FMOD Engine](https://www.fmod.com/)

FMOD 依据 Firelight 的免费许可用于非商业用途，FBX SDK 遵循 Autodesk 的条款。其余组件采用 MIT 或类似许可证，详情请查阅各项目的许可说明。

<!--
FMOD is used under Firelight's free license for non commercial use, and the FBX SDK under Autodesk's terms. Everything else is MIT or similar, see each project for details.
-->

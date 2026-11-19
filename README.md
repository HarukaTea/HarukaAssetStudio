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

### 查看原神 BinData 与简中原文

直接打开 `.blk`，或从资源映射选择「加载到工作台」，再在资源列表中选中 `MiHoYoBinData`。预览会显示识别依据、采用的原始或 XOR 字节，以及可核实的字段。「十六进制与 ASCII」可以切换查看两种字节。未识别的条目默认展开字节视图。二进制导出继续使用导出选项中的 XOR 设置。

在国服 7.2.0 的 `blocks/00/25539185.blk` 中选择 `9930d6e8`，在角色记录中输入 `10000015` 或「凯亚」，即可查看两个文本哈希、字段偏移、简中译文和图标名。能力配置预览列出已验证的特效引用。游戏 TextMap 分片预览列出计数、已解析的文本哈希和可核对的记录边界。

工作台启动时读取 `bin/TextMap/CHS/` 中的 JSON 词典。也可用「映射 → 导入简中 TextMap…」为当前会话更换词典，按住 Ctrl 同时选择同一版本的主卷和 Medium 卷。角色名称和描述通常在 Medium 卷中。点击预览内的「简中 TextMap 来源」可查看实际文件。词典格式是以十进制文本哈希为键、原文字符串为值的 JSON 对象。

#### 直接打开已导出的 bin

把同版本的 `111ad972`、`1cb9bcab`、`c768ed2e` 放在同一个目录，直接用「文件」或「文件夹」打开。支持无扩展名的八位索引短名、`.bin` 和 `.MiHoYoBinData`；同目录以短名或表名命名的关联配置会一并加载。选择技能组表，在预览中搜索技能组 ID，点击「查看技能」。例如测试 7.2.52 的 `14901` 可自动关联三个主动技能和四个固有天赋，字段来自文件内容。只有这三张表时，角色身份仍应从角色表核对。

程序先检查原始字节，未识别才尝试当前 XOR 设置。相同内容的重复文件会在关联时去重；不同布局版本的表不会混合关联。单个原始文件上限为 16 MiB。未知负载继续显示字节预览，可沿用导出菜单导出。

#### 突破材料与游戏内获取途径

从角色表点击「查看突破材料」，或选择武器表搜索武器后点击同名按钮。切换突破阶段可查看等级上限、冒险等阶、摩拉、材料数量，以及采集、掉落、兑换等来源文字和关联秘境。展开「字段与关联证据」可核对材料 ID、文本哈希与记录偏移。也可直接从突破表按组查看。

| 内容 | 原生表 | 索引短名 |
| --- | --- | --- |
| 角色身份与突破组 | AvatarExcelConfigData | `9930d6e8` |
| 武器身份与突破组 | WeaponExcelConfigData | `52de0bdd` |
| 角色突破阶段和消耗 | AvatarPromoteExcelConfigData | `e64e071f` |
| 武器突破阶段和消耗 | WeaponPromoteExcelConfigData | `8cc6ecc8` |
| 材料名称、描述和图标 | MaterialExcelConfigData | `b9943871` |
| 材料获取途径及副本引用 | MaterialSourceDataExcelConfigData | `54302e8e` |
| 关联副本名称 | DungeonExcelConfigData | `c39aec1e` |

直接加载 `.blk` 或映射条目时，关联表从该包的客户端索引读取；使用原始文件时需把对应表放在同目录。突破组来自 `avatarPromoteId` / `weaponPromoteId`，不会用角色 ID 尾数推测。缺表时保留已读取的 ID 和数量；缺词典时显示哈希及缺失提示。

配置字段由客户端原始负载解析。随包简中词典仍是 Dimbreath 的 7.2.0 主卷与 Medium 卷；测试 7.2.52 另可从本机 Medium 包恢复已验证的 30 条角色及技能文本。该范围外的新材料、新副本和新技能文本需要导入同版本词典。本机全量 TextMap 独立解码尚未完成。获取途径仅显示配置中已解析并可翻译的内容，不包含地图坐标、路线规划或未验证的开放日推断。

#### 从角色找到技能与各级倍率

1. 打开国服 7.2.0 的 `blocks/00/25539185.blk`，在资源列表中查找 `9930d6e8`。已有资源映射时，搜索相同短名，选择「加载到工作台」并选中这一项。
2. 在角色表中搜「凯亚」或输入 `10000015`，点击「查看技能」，在技能下拉框选择「霜袭」。普通攻击和元素爆发也在这里，固有天赋可另行展开。旅行者还可以切换技能组。
3. 切换「天赋等级」。霜袭 1 级的技能伤害为 **191.2%**，10 级为 **344.16%**，冷却均为 **6.0 秒**。展开「原始参数与文本哈希」可核对该等级的 ID、参数列表和倍率模板。

| 要找的内容 | 工作台使用的字段 |
| --- | --- |
| 角色有哪些技能 | 角色的 `skillDepotId`、`candSkillDepotIds` 指向技能组，组内 `skills` 和 `energySkill` 指向技能 ID |
| 技能叫什么、说明怎么写 | 技能的 `nameTextMapHash`、`descTextMapHash` 查询同版简中 TextMap |
| 每级伤害和冷却 | 技能的 `proudSkillGroupId` 对应多个等级。每级 `paramDescList` 查询简中模板，`paramList` 按模板中的参数序号从 1 起代入 |
| 固有天赋何时生效 | 技能组的 `inherentProudSkillOpens` 给出天赋组和突破等级，名称与说明取自对应天赋记录 |

四张配置表直接读取自客户端。发布包的完整简中词典取自 Dimbreath 同版公开导出。替换为自己的词典后，缺少的译文会显示缺失，仍可查看技能 ID、参数与原始哈希。原生技能表布局已在国服 7.2.0 和测试 7.2.52 验证。测试服按整张表的结构读取，同布局新增角色、技能及天赋记录无需添加角色名单；改变字段编码或布局的构建仍须重新核验。

项目内的 `reference/AnimeGameData/7.2.0/` 存放本地 Dimbreath 对照数据，保留 `BinOutput`、`ExcelBinOutput`、`TextMap` 和原始说明文件。用下面的命令可把客户端的四张原生表与项目中的 JSON 按 ID 逐字段比对，并检查每个非零引用的目标。请将第一个路径换为实际数据包路径。

```powershell
dotnet run --project HarukaStudio.SmokeTests -c Release -- --verify-skill-chain "D:/Game/blocks/00/25539185.blk" "reference/AnimeGameData/7.2.0/ExcelBinOutput"
```

相同方式可用 `--verify-beta-skill-chain` 校验测试服技能链，用 `--verify-promotions` 校验两版的突破、武器、材料、来源和副本字段。后者会区分已存在的悬空引用与新的缺失。材料表目前只解析已核验的身份字段和图标，不保证未解析尾段的完整性；副本表只对外提供 ID 和三种文本哈希。

#### 用测试服映射找达妮卡的技能（国服 7.2.52 实例）

1. 在「映射浏览」打开 `test3_gitest.map`，搜索 `9930d6e8`，加载 Path ID 为 `536` 的条目。也可以直接打开测试客户端的 `blocks/00/25539185.blk`，再选择 `9930d6e8`。预览会显示「角色配置表 · AvatarExcelConfigData」和 171 条记录。
2. 在**预览里的「查找角色」**输入 `达妮卡`、`Danica` 或 `10000147`，点击「查看技能」。从下拉框选「元素战技 · 涤尘准锚」，或展开「固有天赋」。中文名称和说明从同一客户端的简中包读取。角色的侧栏图标字段是 `UI_AvatarIcon_Side_Danica`，默认技能组为 `14701`。同样可搜 `Anastasya` 或 `10000149` 查看技能。技能引用与哈希按整表解析，可用的简中原文依实际词典覆盖范围显示。

技能 ID 和哈希可以在三张配置表与简中分片中复核。

1. 技能组表 `111ad972`（Path ID 552）的主动槽为 `[11471,11472,0,0]`，爆发为 `11475`。在技能表 `1cb9bcab`（553）对这些 ID 读取 `nameTextMapHash` 和 `descTextMapHash`。固有天赋沿组内引用去等级表 `c768ed2e`（1606）查。
2. 以战技 `11472` 为例，名称哈希 `3429938205 % 512 = 29`，描述哈希 `2705002896 % 512 = 400`。在本版简中 Medium 卷 `blocks/01/36619619.blk`，这两个分片的索引短名分别是 `32454409`（Path ID 215）、`ba68a85b`（339）。手动导出分片时关闭「处理已加密的 MiHoYoBinData」，保留原始负载。分片号只能定位文件，具体记录还要核对自己的哈希和下一条记录边界。
3. 在仓库根目录运行下面的命令，可以一次导出三个主动技能和四个固有天赋的完整说明。脚本调用已发布的 HarukaStudio CLI 从本机包读取 14 个分片，按已核验的字节范围恢复 UTF-8。其他位置的 CLI 可用 `--cli` 指定。

```powershell
python scripts/extract_danica_7_2_52.py "D:/MiliastraUGCBeta/Genshin Impact Game Beta" --output "artifacts/beta-danika/result"
```

打开 `Danica_技能原文.txt` 阅读，或用 `Danica_TextMapCHS.json` 查看带标签的原始字符串及十进制哈希。本例固定于已验证构建和角色。其他角色需要从各自的技能组重新取哈希、确认文本分片和行边界。

#### 单文件提取 Anastasya 的技能（国服测试 7.2.52）

将 [extract_anastasya_7_2_52.py](scripts/extract_anastasya_7_2_52.py) 单独发给使用者即可。脚本使用 Python 标准库，调用完整发行目录中的 CLI，从本机四张配置表读取角色 ID、技能组、技能和天赋引用、文本哈希，再从简中 Medium 分片恢复三个主动技能与四个固有天赋的名称和说明。源码中的中文注释说明了 `14901` 等数值、字段偏移和混淆常数的来源。

```powershell
python scripts/extract_anastasya_7_2_52.py "D:/MiliastraUGCBeta/Genshin Impact Game Beta" --cli "dist/skill-chain/net11.0-windows/HarukaStudio.CLI.exe" --output "artifacts/anastasya-tutorial/result"
```

输出包括可读的 `Anastasya_技能原文.txt`、按哈希查询的 `Anastasya_TextMapCHS.json`，以及包含角色、引用、字段偏移和文本来源的 `Anastasya_解析结果.json`。运行时无需网络、参考词典或额外参数 JSON。规则限定于已验证的 `7.2.52.49468064` 文件内容，SHA-256 不匹配时拒绝输出。文本参数曾用 Nanoka 同版公开原文校准，尚未实现任意未知文本的通用解码。此脚本保留供复现早期验证；日常使用可直接在新版桌面工作台查看技能。

#### 从本机分片恢复指定的简中技能文本

国服 7.2.0 的 Medium 卷可做一次小范围复现。在工作台关闭「处理已加密的 MiHoYoBinData」，从 `blocks/01/36619619.blk` 和 `blocks/02/30482679.blk` 将简中和繁中的 512 个原始分片分别导出到两个目录。准备同版本、保留键顺序的 `TextMap_MediumCHT.json` 作繁中参照。使用 Python 3.10 或更高版本执行以下命令，路径换为实际位置。

```powershell
python scripts/recover_textmap_chs.py --chs D:/raw/CHS --cht D:/raw/CHT --reference D:/reference/TextMap_MediumCHT.json --hash 1929962560 2068254014 163571110 3421660542 --output Local_TextMapCHS.json --evidence Local_TextMap_evidence.json
```

`Local_TextMapCHS.json` 可直接导入工作台。其中包括霜袭说明、1 级伤害模板，以及 5 级的伤害与冷却模板。证据文件记录源分片及字节偏移。使用这份局部词典时，按角色 ID `10000015`、技能 ID `10074` 查找。六字节短名「霜袭」尚未从其名称记录独立恢复。换版本时应使用对应构建的数据和参照。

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

当上述本地参考目录的 `TextMap/` 同时有 `TextMapCHS.json` 和 `TextMap_MediumCHS.json` 时，从源码运行桌面项目和默认打包都会自动带上这两卷。无参数启动工作台后，状态栏显示实际加载的词典数和条目数。用 `build.ps1` 打包时，也可显式传入 `-ChineseTextMap @('TextMapCHS.json','TextMap_MediumCHS.json')` 指定其他词典。大型参考数据在本机单独保存，克隆项目后可按同一结构放置。
已有工作台正在运行时，可在命令末尾加上 `-ReleaseFolder skill-chain`，将程序和 ZIP 并列发布到 `dist/skill-chain/`。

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

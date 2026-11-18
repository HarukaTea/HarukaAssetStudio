# HarukaGIStudio 进度

## 当前状态（2026-11-19）

### 国服测试 7.2.52 · 达妮卡技能文本

桌面版 `v2026.11.19+6d6f3f` 已识别测试服角色表 `9930d6e8`（Path ID 536，原始负载 65,204 字节）。表头为 `08 5B 54 60`，结合行标记和角色 ID 定位 171 个记录边界。每行校验两种图标、描述哈希的重复字段、默认和候选技能组。与 7.2.0 共有的 169 行逐字段通过比对。达妮卡的名称、描述哈希字段偏移分别为 `0xC728`、`0xC7DD`。另一条新增角色 `10000149` 的侧栏图标为 `UI_AvatarIcon_Side_Anastasya`，技能组为 `14901`。破坏表头、行标记、ID、图标或描述重复字段以及截断样本均无法通过校验。

桌面实测从测试服映射加载一条角色表记录，通过中文名、内部名和角色 ID 均找到达妮卡。客户端简中 Medium 的分片 498（Path ID 446，正文偏移 3077，9 字节）提供名称「达妮卡」，分片 249（Path ID 170，偏移 3539，12 字节）提供描述「测试角色」。共核验角色及技能的 16 个简中字段，已可在桌面查看技能全文和来源路径。其他测试服角色支持配置字段预览，其他技能和测试服倍率仍待验证。

在最终发行包分别从映射单选 Path ID 536、直接打开 `25539185.blk` 重跑。两个入口均读到 171 行；三个主动、四个固有的名称、哈希与完整简中说明逐条通过，固有天赋的突破等级依次为 1、4、0、0。映射与直开的截图在 `artifacts/beta-danika/desktop-check/`。Release 冒烟和正式服四表逐字段回归通过。发布 ZIP 的 125 个文件与运行目录对应文件逐字节一致，其中包含 Dimbreath 7.2.0 的简中主卷和 Medium 卷。

同一发行包复验正式服 `24230448.blk`。预览中 `da686984` 有 27 个特效引用（含 `0x01F6` 的 33 字节名称），`d5a6aa5a` 有 7 个。未知条目 `4884e3a4` 显示「未识别」，默认展开的 162 个十六进制字节与原始负载一致。

`test3_gitest.map` 为 GI 类型 2，共 3,080,926 条。它指向本机 `D:/MiliastraUGCBeta/Genshin Impact Game Beta`，安装配置为 `7.2.52.49468064`。沿角色 ID 10000147、技能组 14701，原生技能表读到普攻 11471、战技 11472、爆发 11475，天赋表另有固有天赋记录 1472101、1472201、1472301、1472501。主动、固有的原生 ID 和哈希字段偏移记录在 `artifacts/beta-danika/tables/Danica_skill_fields.csv` 和 `Danica_passive_fields.csv`。

从简中 Medium 包 `01/36619619.blk` 逐项定位了 14 个名称及描述字段。先用两版共有文本校准测试服记录头的哈希变换，再用目标哈希及唯一后继记录确认起点与长度。正文按小端 8 字节字组减去该记录的常数还原，最后一组按剩余字节宽度处理。三个主动技能的描述长 364、2,195、920 字节，利用游戏通用颜色标签可独立恢复它们的字组常数。短名称等字段借同版公开文本校准，全部 14 项从本机分片解出的 UTF-8 均与公开参照一致。可复跑的离线脚本为 `scripts/extract_danica_7_2_52.py`，记录参数在相邻的 `danica_7_2_52_chs.json`，无技能正文。脚本对本机 7.2.52 成功，对同名 7.2.0 正式服包拒绝输出。[同版简中公开对照](https://static.nanoka.cc/gi/7.2.52/zh/character/10000147.json)

### 国服 7.2.0 原生角色技能链

桌面版 `v2026.11.19+a04342` 从角色所在序列化文件的 `IndexObject` 查找三张关联表。首次展开角色时解析并缓存该文件的技能数据，按当前角色和技能组读取等级与翻译。直接打开或从映射仅加载角色表均可使用。用户提供的 Dimbreath 快照为 `a311cd77d7dafbd2bedc7d3cac4e986c6125b586`，ZIP 缺少完整中央目录，已按成员的压缩长度、解压长度和 CRC32 核对四张 JSON。运行时的 ID、引用、哈希和数值均来自本机客户端。

| `blocks/00/25539185.blk` 原生表 | 索引短名 / Path ID | 与同版 JSON 对照 |
| --- | --- | --- |
| AvatarExcelConfigData | `9930d6e8` / 534 | 169 行，核对角色 ID、两种图标、名称和描述哈希、默认技能组及候选组 |
| AvatarSkillDepotExcelConfigData | `111ad972` / 550 | 171 行，四个技能槽、元素爆发、五个固有天赋组槽及突破等级 |
| AvatarSkillExcelConfigData | `1cb9bcab` / 551 | 1,176 行，所有 ID 与名称/描述哈希、407 个非空天赋组、1,116 个图标、641 个冷却时间及各自的缺省情况 |
| ProudSkillExcelConfigData | `c768ed2e` / 1582 | 6,371 行，ID、组、等级、名称和描述哈希、159,275 个浮点参数、127,420 个模板哈希 |

四表逐项一致。205 个角色技能组引用（含默认和候选）、487 个主动技能及爆发引用、407 个技能天赋组引用和 477 个固有天赋组引用均能找到目标。真实参考 JSON 位于 `artifacts/effect-boundary-verify/skill-chain-reference/`，按 README 的 `--verify-skill-chain` 命令可复跑。将参考表的一项名称哈希改动一位后，命令准确报告该行并返回非零。

现将用户整理的同版快照复制到项目的 `reference/AnimeGameData/7.2.0/`。原始目录的 `TextMap/` 和项目副本均已补入同版简中 Medium 卷。快照包含 119,803 个 `BinOutput` 文件、2,279 张 Excel 表、主卷、Medium 卷和原始 README。完整目录保存在本机并由 Git 忽略。项目副本再跑四表对照和所有非零引用检查通过。主卷有 640,563 条，Medium 有 245,654 条，凯亚名称、霜袭名称及描述、1 级伤害与冷却模板均在 Medium。

按 `BinDataAssetPath` 的路径哈希规则回算 2,279 个参考表名，并与真实 `25539185.blk` 的索引对照。2,153 个条目中有 2,063 个匹配，另 90 个保留空表名。可在 `artifacts/skill-chain/7.2.0-excel-index.csv` 按表名查短名和 Path ID，再到资源映射中打开相应条目。例：武器表 `WeaponExcelConfigData` 对应 `52de0bdd`，Path ID 2115。公开表中的武器 ID 11101、名称哈希 2410593283 能在 Medium 中查到「无锋剑」。武器原生字段布局待验证。

项目中的 `ConfigAbility_UGCAvatar_Beyd.json` 和 `ConfigAbility_UGCAvatar_Beyd_Brawl.json` 也可复核本机能力配置。它们与 `da686984` 的 27 个及 `d5a6aa5a` 的 7 个已解引用在名称、次数及各类内顺序上吻合。

项目副本与下载目录的 122,085 个文件逐一通过 SHA-256 校验，共 2,803,601,801 字节。用 `.\build.ps1 -ReleaseFolder reference-check` 验证了默认发布流程，发行目录和 ZIP 中的两卷词典均与参考目录逐字节一致。

从截图对应的 `dist/reference-check/net11.0-windows/HarukaStudio.exe` 与源码 Release 输出各自无参数冷启动，状态栏均显示「已加载 2 份简中 TextMap，共 886,217 条。」两个入口的角色预览均列出各自输出目录中的主卷、Medium 卷，并能直接显示哈希 4119662698 的「凯亚」。源码构建现由桌面项目随程序复制同一对参考词典。冷启动与预览截图位于 `artifacts/textmap-default-check/`。

凯亚 `10000015 → 1501 → 10074 → 1532`。技能名称哈希 `1067425061` 对应「霜袭」，描述哈希为 `1929962560`。1 级行 `153201` 在 `0x33C14`，前两个参数为 `1.912, 6.0`，两个模板哈希为 `2068254014, 799144430`。5 级参数为 `2.5334, 6.0`，10 级为 `3.4416, 6.0`。界面支持已在同版简中模板观察到的 `I`、`P`、`F1`、`F2`、`F1P`、`F2P` 并保留原参数。未纳入此次解析的字段包括子技能、命座及等级突破消耗。[四表参考数据](https://gitlab.com/Dimbreath/AnimeGameData2/-/tree/a311cd77d7dafbd2bedc7d3cac4e986c6125b586/ExcelBinOutput) · [公开模板格式实现](https://github.com/theBowja/genshin-db/blob/8e5badd60b5d894284ccc927a56c9683529d2592/src/helper.js#L135-L164)

**本机简中恢复。** `scripts/recover_textmap_chs.py` 用本机繁中分片及同版有序繁中词典校准不同记录位置的哈希编码，再用目标哈希和后继边界定位简中记录，根据经校验的八字节周期解出简中文字。对已定位的技能字段得到 760 条本机原文，事后与同版公开简中逐条比对，760 条一致。其中 62 条属于凯亚。霜袭说明位于 `01/36619619.blk` 的 Path ID 476、偏移 `0x1C5D`，长 174 字节；1 级伤害模板位于 Path ID 247、`0x0B45`。5 级伤害与冷却模板分别位于 Path ID 363、`0x1014` 和 Path ID 318、`0x1F89`。六字节短名称记录已定位，缺少可验证的独立解码。完整本地词库、测试服构建及跨版本字段布局仍待验证。可导入结果和逐条来源位于 `artifacts/skill-chain/local-chs/Local_Skill_CHS.json` 与 `Local_Skill_evidence.json`。

**桌面验收。** 直接打开和在 3,011,934 项 `test3.map` 中单选角色表加载，两种入口均显示霜袭 1 级 191.2%、10 级 344.16% 及 6.0 秒。旅行者切至技能组 504 可查询风涡剑（10067）。仅载入本机恢复的 62 条词典时，仍可按 ID 找到霜袭的简中说明，5 级显示 253.34% 和 6.0 秒。三份截图位于 `artifacts/skill-chain/`。Release 冒烟测试通过。旧版工作台运行期间并列发布在 `dist/skill-chain/net11.0-windows/`，ZIP 的 125 个文件已逐一与发行目录比对。ZIP SHA-256 为 `23d59de4cb7320011d89d8a18bce9ab8bc4fa1937bdf91a312aa9f329a684c37`。

直接表预览也在最终发行版中逐项验收。技能组表搜索 `1501` 返回四个技能槽和爆发 `10075`，技能表搜索 `10074` 可读到霜袭的图标及六秒冷却，等级表搜索 `153201` 可读到两个参数 `1.912, 6`。在另一个真实包 `24230448.blk` 中，`da686984` 和 `d5a6aa5a` 分别识别出 27 和 7 个特效引用，`4884e3a4` 默认展开原始字节，全部 162 字节与源数据一致。

### 国服 7.2.0 的 MiHoYoBinData 与简中 TextMap

验证环境为 Windows x64、.NET SDK 11.0.100、桌面版 `v2026.11.18+3f6001`。直接从 `YuanShen_Data/StreamingAssets/AssetBundles` 加载 BLB3，并用 3,011,934 项的 `test3.map` 验证了映射选择。探测处理原始负载和启用的 XOR 候选。特效扫描最多 256 KiB，完整 JSON 校验最多 1 MiB，十六进制最多显示 32 KiB。

| 本机包和条目 | 实测结果 |
| --- | --- |
| `00/24230448.blk` · `da686984` · Path ID 3 · 内包偏移 0 | 原始负载 20,265 字节。偏移 1 起的 17 字节特征与至少两处带标记的长度前缀共同确认能力配置。标记 `75 95 00` 后读取 `FireEffect.effectPattern`，`13 6B 00` 后读取 `AttachEffect.effectPattern`。长度字节 `0x01F6 = 33` 后恰为 `Eff_Kaeya_IceShield_Impact_Breath`。14 个 FireEffect 和 13 个 AttachEffect 的名称、重复次数和顺序与同版 `ConfigAbility_UGCAvatar_Beyd` 一致。 |
| 同包 · `d5a6aa5a` · Path ID 4 | 从真实映射加载的 8,102 字节原始负载，7 个 AttachEffect 与 `ConfigAbility_UGCAvatar_Beyd_Brawl` 一致。`0x176F` 的长度 13 截止于 `Eff_Bow_Arrow`。两条样本应用 `0x93` 后均未命中。第三条 `001c3331`（Path ID 886）验证了同类规则的 31 个引用。 |
| 同包 · `4884e3a4` · Path ID 56080 | 显示「未识别」并自动展开十六进制。实际工作台中切换两种字节来源，分别核对了全部 162 字节。 |
| `00/25539185.blk` · `9930d6e8` · Path ID 534 | 原生 `AvatarExcelConfigData`，64,384 字节。已验证 7.2.0 表头、169 行结构及三种已观察到的变长布局。每行解析 ID、`nameTextMapHash`、`descTextMapHash`、`iconName`、`sideIconName`，逐行与公开表核对，并在行内交叉核对第二份描述哈希。凯亚 ID 10000015 在 `0x0AFE`，名称哈希 4119662698 在 `0x0B12`，描述哈希 783578577 在 `0x0B9A`。工作台实测可查到「凯亚」以及「异国面容的剑斗士，西风骑士团的头脑派人物。」 |
| `01/36619619.blk` · `9dfff691` · Path ID 3 | 简中 Medium 第 0 分片，606 条独立原文、67 条别名。首个哈希 `1037903872` 位于 `0x04`。导入同版词典后可对照「艾琳」，并在 `0x10` 对照「勇猛奋斗日记（一）」。同包 `72753e39`（Path ID 128）的首哈希 2745368786 与角色表的克洛琳德名称字段一致。 |

能力配置的结论限于已核对的两类动作，完整能力树、MPFireEffect 和未确认的数值字段待解。能力配置及角色表的逻辑路径还用 `IndexObject` 短名回算核对。公开对照使用固定的国服构建 `CNRELWin7.2.0_R49411577_S49291486_D49419538`。[能力配置](https://gitlab.com/Dimbreath/AnimeGameData2/-/blob/a311cd77d7dafbd2bedc7d3cac4e986c6125b586/BinOutput/Ability/Beyond/AvatarAbilities/ConfigAbility_UGCAvatar_Beyd.json) · [同类配置](https://gitlab.com/Dimbreath/AnimeGameData2/-/blob/a311cd77d7dafbd2bedc7d3cac4e986c6125b586/BinOutput/Ability/Beyond/AvatarAbilities/ConfigAbility_UGCAvatar_Beyd_Brawl.json) · [角色表](https://gitlab.com/Dimbreath/AnimeGameData2/-/blob/a311cd77d7dafbd2bedc7d3cac4e986c6125b586/ExcelBinOutput/AvatarExcelConfigData.json) · [7.2 AssetIndex](https://github.com/14eyes/gi-asset-indexes/tree/83ec1208794f644fcdf2419ee158fd79814ff06f/mapped)

**简中查询数据。** 本次本地发行包配有 Dimbreath 同版公开主卷 640,563 条和 Medium 卷 245,654 条，共 886,217 个哈希。上述凯亚两条均来自 Medium。索引按指定语言和无符号 32 位哈希查询。JSON 仅解析明确命名的 `nameTextMapHash` 与 `descTextMapHash`。导入失败时继续使用上一份有效词典。[公开主卷](https://gitlab.com/Dimbreath/AnimeGameData2/-/blob/a311cd77d7dafbd2bedc7d3cac4e986c6125b586/TextMap/TextMapCHS.json) · [公开 Medium 卷](https://gitlab.com/Dimbreath/AnimeGameData2/-/blob/a311cd77d7dafbd2bedc7d3cac4e986c6125b586/TextMap/TextMap_MediumCHS.json)

**本机提取进度。** 扫描了数据清单的 533 包、257,616 条负载。主卷和 Medium 各 512 个简中分片，均用头尾计数识别并与实际索引路径对照。无词典时可解析两段计数及首哈希。有同版词典时，逐步用下一条哈希、UTF-8 长度及较长文本的八字节异或周期核对边界，最多预览前八条，1,024 个简中分片合计核对 8,063 个字段。另在同版本地繁中分片与公开繁中原文帮助下，从本地简中密文恢复了 2,634 条原文，事后逐条与简中公开版比对一致，其中 2,448 条与繁中原文不同。安柏的描述哈希 3898061993 对应本地简中 Path ID 81 的记录偏移 `0x0A1D`。独立核对结果在 `artifacts/textmap-7.2.0/Local_MediumCHS_verified.json`。全量本机独立解码仍待完成。SDK 的 `zh-cn.json` 和 `Readable/CHS/Book423.txt` 等游戏读物均已区分。 [同版繁中对照](https://gitlab.com/Dimbreath/AnimeGameData2/-/blob/a311cd77d7dafbd2bedc7d3cac4e986c6125b586/TextMap/TextMap_MediumCHT.json)

Release 冒烟测试通过。真实桌面验收覆盖直接打开能力配置和未知负载、映射中选中并加载能力配置，以及在原生角色表中筛选中文名和 ID。最终发行版首次启动即能显示凯亚两条译文。直接打开 `72753e39` 时显示 545 条独立原文、83 条别名、8 条哈希关联，以及 `Data/_ExcelBinOutput/TextMap_Medium/CHS/Hash/210`。其十六进制首行与包内原始字节一致。发行目录为 `dist/net11.0-windows/`，ZIP 完整性检查通过，启动器、核心 DLL、桌面 DLL 与双卷词典的 SHA-256 均与已验收目录一致。

- **二进制预览**已改为显示字节数、偏移、十六进制与 ASCII 对照。用 `test3.map` 中的 `d5a6aa5a` 实测，默认处理设置下的 8,102 个预览字节、偏移和 ASCII 均与源数据核对一致。现有冒烟测试通过，发行包位于 `dist/MiHoYoBinPreview/`。

- **映射加载与导出**已修复 `MiHoYoBinData` 先筛选后解析名称导致条目被跳过的问题。使用真实 `test3.map` 从 `24230448.blk` 选中路径 ID `56080` 的 `4884e3a4`，实测成功加载、预览并导出。关闭二进制转换时，导出的 162 字节与源数据的 SHA-256 一致。现有冒烟测试通过，修复版位于 `dist/MiHoYoBinFix/`。

- **资源映射浏览器**已重做。发行版用 113,665 条原神正式服映射验证了即时搜索、路径 ID 排序和滚动到表尾，并用两份 JSON 映射验证了差异统计、复制、正则报错、缺失源文件的重新定位和无效映射加载失败后的恢复。用真实 BLB3 样本从映射加载单个精灵并导出 34×34 PNG。现有冒烟测试通过。

- **v2026.11.18+3f6001** 已构建并重新打包。实测发行版标题栏和「关于」页版本一致。已在主窗口和资源映射浏览器验证中英文统一使用随包提供的梦源黑体简体版 W17，并核对了 ZIP 中的字体文件和原 OFL 许可证。旧发行目录被占用，本次产物在 `dist/DreamHanW17/`。桌面窗口默认最大化，还原尺寸保持为主屏幕可用区域宽高的 70%。原神样本的精灵筛选和预览通过，桌面调试日志、CLI 终端与文件日志均保持英文。现有冒烟测试通过。

- **BLB3 兼容**已移植 Anime Studio `76234e9` 的原神正式服读取路径。四个真实样本通过目录加载和 GUI 解包验证，单独验证了约 139 MB 的最大块。现有冒烟测试通过，本地发行版 CLI 从真实样本导出了 134 项原始资源。
- **多内包 BLB3**已修复。重建 `04949489.blk` 和 `12789002.blk` 的 AssetMap 后，分别有 110,009 和 3,656 条，内包偏移、类型和 PathID 与原版逐条一致。GUI 实测从前者解包 3,392 个文件，冒烟测试通过，本地发行版已更新。

- **终端语言**保持英文。CLI 便携包的帮助已验证为英文。

- **常规发行包**使用 `dist/net11.0-windows/` 和 `dist/net11.0-windows.zip`。已核对发行目录和 ZIP 的根目录只包含 `HarukaStudio.exe` 和 `HarukaStudio.CLI.exe` 两个 EXE，同时保留已有本地 Maps。构建缓存位于 `artifacts/packaging/`。

- **前端构建**已切换到 pnpm 12.18.0。已验证冻结锁文件安装、Vite 开发服务、Vue 类型检查和 GUI Release 发布。原锁中的间接类型依赖 `csstype@3.2.4` 尚未达到 pnpm 要求的最短发布时间，迁移后锁定兼容版本 `3.2.3`。
- **CLI 便携包**由 `build-cli.ps1` 生成，位于 `dist/HarukaStudio.CLI-win-x64.zip`。已从解压目录验证 CLI 帮助和交互式 Clink 启动。包内附许可证、字体和对应版本的 Clink 源码。
- **GUI 调试日志**使用 104 列 × 26 行的只读 Alacritty 窗口。已实测关闭日志窗口后主 GUI 以退出码 0 结束。Starship 已从项目启动流程和两个发行包移除。

- **桌面架构**已迁至 `HarukaStudio.Desktop`。WPF 承载单个 WebView2 窗口和系统文件对话框，Vue 管理工作台布局，资源操作继续使用现有解析和导出代码。发行包已核对无 WinForms、OpenTK 或 GLFW 文件。保留深色配色、短动效和减少动态效果支持，首次启动时尝试导入旧偏好。
- **新版桌面联测**：`02455671.blk` 加载 156 项资源，验证 `UI_RageBar` 的 34×34 精灵预览、属性、Dump 和 PNG 导出。桌面与 CLI 输出的 PNG 字节一致。`14455883.blk` 加载 180 项资源，WebGL 实际渲染 1,738 顶点和 2,276 三角面的网格。已检查导出选项、映射浏览器的打开和减少动态效果。发行版通过合成 8 秒 AudioClip 的 FMOD 播放、暂停和停止检查。
- **CLI 日志**默认输出到终端和 `bin/cli-log.txt`。已用真实样本核对常规包和便携包的输出，并验证第二次运行将上一份日志保留为 `bin/cli-log_prev.txt`。Release 构建与现有冒烟测试通过。
- **迁移前验证基线**：双入口版本曾覆盖 113,665 条映射索引的筛选和双表比较、真实场景树、热更新及 `MallPurchaseDialog` FBX 导出。该 FBX 含 56 个模型节点、2 个动画栈、6 条曲线和 12 个关键帧。
- **支持范围**为 Windows x64 上的原神正式服（`GI`，映射编号 2）。构建与使用命令见 [README](README.md)。
- **构建与打包**已用 SDK 11.0.100 验证。九个托管项目、打包脚本和 CI 配置均以 .NET 11 为目标。Release 打包、冒烟测试以及从发行目录以外启动 GUI 和 CLI 均已通过。六个随包项目原生 DLL 与仓库副本的哈希一致。
- **图像处理**已升级到 SkiaSharp 4.156.1，精灵蒙版使用 SkiaSharp 4 的路径构建器。同一 BGRA 样本在 .NET 10 和 .NET 11 下均完成裁切、翻转、PNG 编码和解码，尺寸、方向和像素颜色符合预期。
- **应用图标**已统一并重新打包到 `dist/net11.0-windows`。已核对两个发行启动器的九种图标尺寸、四个窗口的图标和「关于」页标志，并验证发行版 CLI 的 `--help`。

## 待验证

继续用真实游戏 AudioClip 验证声音输出，在新版工作台复验大型映射表比较和 FBX 动画导出，并扩大 Texture2D 格式的预览覆盖。

## 历史记录

### 升级前的 .NET 10 基线

本地旧包位于 `dist/net10.0-windows`。备份 `Backups/HarukaStudio-net10-SkiaSharp-3.119.4.zip` 包含升级前的工作区源码和旧发行包，不含 Git 历史。解压到空目录即可使用旧包或重新构建。

- HarukaStudio 已完成产品名、项目路径、程序集和原生库加载名的统一。验证了 13 个解决方案项目路径、两个发行清单里的运行时 DLL、六个原生库的实际加载、跨目录 CLI 启动和 Release 冒烟测试。保留原作者致谢和预编译 DLL 的原始版本信息。
- Windows x64 发行目录从 115,847,603 字节减至 31,638,215 字节（本次实测）。独立 PDB 从 2 个减至 0 个，DLL 从 47 个减至 44 个；未对动态加载的编解码库或 FBX 等功能做裁剪。
- 已核对重新生成的发行包：语言目录只剩 `zh-Hans`，包含命令行简体中文资源；发行版 CLI 的 `--help` 正常。
- 仅支持原神正式服（`GI`，编号 2）。GUI 不再提供格式切换，CLI 和资源映射只接受 Live。
- 八个托管项目、构建脚本和可选的 CI 配置均只面向 .NET 10。Windows x64 使用 SDK 10.0.404 完成 Release 构建、重复打包及冒烟测试。分发目录为 `dist/net10.0-windows`。
- 已验证：开发启动器打包前后哈希一致，两个发行启动器指向各自的 `bin` 目录，发行 CLI 从其他目录能启动；六个随包原生 DLL 与仓库副本一致。Live 的旧编号 2 映射和 UnityFS 样本可读，已移除的参数和映射被拒绝。
- 资源索引读取改为流式 JSON；已有条目的中文名称、PathID、额外 JSON 内容拒绝及拒绝后保留活动索引均已验证。MessagePack 更新至 3.1.12，旧二进制映射样本可读。
- 桌面端的主页、报告问题和检查更新入口已指向本仓库；静态核对地址，未打开网页或创建 Issue。
- 工具链决策：在 IDE 内开发 .NET 10 推荐 VS 2026；日常打包使用独立 .NET SDK。原生工程保留 v143；本机仅检测到 VS 2022，未在项目指定路径找到 FBX SDK 2020.3.7，未尝试 v145 重编。

### 2026-11-18 · 独立维护起点

- 本仓库在 `master` 上从当前项目快照独立起步。GitHub Actions 已在仓库设置中关闭；工作流文件保留，未安排自动恢复。
- 起点快照包含中文图形界面、批量导出命令行，以及原神正式服、Pack、CBT 1、CBT 2、CBT 3、CBT 3 Pre 六种格式。
- 起点已有的冒烟测试覆盖旧资源映射、设置迁移、命令行默认值、中文界面绑定、未压缩 UnityFS 样本和原生动画库初始化。当时整理仓库与文档时未重新运行这些测试。

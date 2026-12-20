# HarukaStudio

HarukaStudio 是一个面向 Windows 的 Unity 资源浏览与导出工具，基于 Anime Studio 和 AssetStudio 魔改而来。

目前主要支持三种资源格式：

- **原神正式服**（`GI`，默认）
- **普通 Unity**（`Normal`）
- **星布谷地**（`Planet`）

## 主要功能

- 打开标准 Unity 资源包、原神加密 `.blk`、星布谷地 `.blk` 以及分片资源。
- 浏览场景层级、筛选资源，直接预览贴图、3D 模型、音频和文本。
- 导出贴图、网格（OBJ）、带骨骼动画的 FBX、音频、着色器和原始/结构化数据。
- 生成与加载 CAB 依赖映射和资源映射（AssetMap），配合 AssetIndex 还原原神文件路径，支持跨版本对比差异。
- 提供基于 Vue 3 和 WebView2 的桌面工作台，以及适合批处理的命令行工具（CLI）。
- 通过[桌面 MCP 服务](#接入-codex-等-mcp-客户端)让 Codex 等客户端查询当前工作台、定位预览和导出资源。

## 快速上手

### 桌面版

1. 桌面版需要 Windows x64、x64 版 **.NET 11 桌面运行时**和 **Microsoft Edge WebView2 Runtime**。发行包已包含离线页面，运行时无需安装 Node.js。
2. 解压发行包后，确保 `HarukaStudio.exe` 和 `bin` 文件夹在同一个目录下，双击启动即可。
3. 顶部工具栏可以直接打开文件、文件夹或映射浏览器，选中资源即可在左侧预览，右侧查看场景树、资源列表和属性；两处分隔线都可以拖动调整。
4. 3D 模型预览支持左键旋转、右键平移、滚轮缩放，按 `Ctrl+W` 可在实体、线框和叠加模式之间切换。

**切换游戏 / 资源格式**

- 首次启动默认为 **原神正式服（`GI`）**。
- 如果要浏览普通 Unity 的 `.assets` 或 UnityFS 资源包，先在菜单里选「选项 → 资源格式 → 普通 Unity」。
- 如果要浏览星布谷地，选「选项 → 资源格式 → 星布谷地 1.0.0」，然后直接打开游戏目录 `PetitPlanet_Data/StreamingAssets/AssetBundle/blocks/` 下的 `.blk` 文件即可。
- 切换格式会清空当前已加载的工作台和映射，并记住你的选择供下次启动使用。

**其他说明**

- 桌面界面使用随包的梦源黑体简体版 W17（字体许可见 `bin/web/fonts/DreamHanSans-OFL.txt`）。
- 在选项中开启「调试终端」后，会弹出一个随包的只读 Alacritty 窗口显示英文彩色日志；手动关掉这个日志窗口会让主程序一并正常退出。

### 查看原神配置表（BinData）与中文文本

工作台内置了原神 `MiHoYoBinData` 的结构识别，直接打开 `.blk`、从映射加载，或者直接拖入已导出的原始 bin 文件（同目录放齐关联表会自动串联）都能看：

- **角色与技能**：打开角色配置表（索引短名 `9930d6e8`），按中文名、英文代号或 ID 搜索角色后，点击「查看技能」就能看主动技能、元素爆发、固有天赋以及各天赋等级的伤害倍率和冷却；旅行者支持切换技能组。
- **角色与武器突破**：在角色表或武器表（`52de0bdd`）里点击「查看突破材料」，可以按阶段查看等级上限、摩拉消耗、材料数量、获取途径和关联秘境。
- **能力配置与未知数据**：能力配置会列出已识别的特效引用；尚未识别结构的二进制数据会直接展开十六进制与 ASCII 视图，并支持切换原始字节 / XOR 字节查看。

涉及的主要原生配置表对应关系如下（直接打开 `.blk` 时程序会自动从包内索引关联，单独打开导出文件时把需要的表放在同一目录即可）：

| 内容 | 配置表名 | 索引短名 |
| --- | --- | --- |
| 角色信息与突破组 | `AvatarExcelConfigData` | `9930d6e8` |
| 角色技能组 | `AvatarSkillDepotExcelConfigData` | `111ad972` |
| 技能定义 | `AvatarSkillExcelConfigData` | `1cb9bcab` |
| 天赋与各级倍率 | `ProudSkillExcelConfigData` | `c768ed2e` |
| 武器信息与突破组 | `WeaponExcelConfigData` | `52de0bdd` |
| 角色突破消耗 | `AvatarPromoteExcelConfigData` | `e64e071f` |
| 武器突破消耗 | `WeaponPromoteExcelConfigData` | `8cc6ecc8` |
| 材料信息 | `MaterialExcelConfigData` | `b9943871` |
| 材料获取途径 | `MaterialSourceDataExcelConfigData` | `54302e8e` |
| 秘境名称 | `DungeonExcelConfigData` | `c39aec1e` |

**关于简中 TextMap 词典**

发行包**不内置**游戏文本词典，配置表字段直接从客户端读取，中文名称和描述需要自行准备同版本的 JSON 词典（格式为「十进制哈希 → 文本」的键值对）：

- **临时加载**：点菜单「映射 → 导入简中 TextMap…」，按住 `Ctrl` 可以一次选中主卷和 Medium 卷（角色名、技能名等通常在 Medium 卷里）。
- **自动加载**：在程序目录下新建 `bin/TextMap/CHS/`，把词典放进去，以后启动会自动读取。
- 没导入词典也能正常看 ID、数值、倍率和原始哈希，只是缺中文译文；预览里可以点击「简中 TextMap 来源」确认当前生效的文件。


### 接入 Codex 等 MCP 客户端

桌面端内置本机 MCP 服务。Codex 等客户端可以查询当前窗口已加载的资源、场景层级、TypeTree 结构、原神 BinData 配置表/TextMap 与资源映射差异，免导出直接读取文本与贴图预览，也可以在工作台执行筛选、定位和导出。无需另外启动 CLI。

1. 打开 `HarukaStudio.exe`，程序启动时会自动开启本机 MCP 服务（顶部菜单显示「MCP · 已开启」；若同时开了多个窗口，仅首个占用端口的窗口会自动开启）。选择 **MCP → 复制 Codex 配置**。
2. 将复制的内容粘贴到 `%USERPROFILE%\.codex\config.toml` 并保存。若已有 `[mcp_servers.haruka]`，替换该配置段，避免重名。配置含本机访问令牌，请勿提交到仓库或发给他人。
3. 保持窗口开启，新建 Codex 会话。如果客户端还未加载配置，重启 Codex。在工作台打开资源后试着说「用 haruka 看我选中了什么，再找出当前列表里的前五张 Texture2D，选中第二张让我预览。」
4. 无需手动选择导出文件夹：MCP 导出固定写入**程序所在目录下的 `MCPExport` 文件夹**（每次导出自动新建独立子目录，返回保存位置和文件清单），可在 **MCP → 打开导出目录（MCPExport）** 中直接打开查看。如需临时关闭服务，取消勾选 **MCP → 启用本机 MCP 服务** 即可。

服务使用 Streamable HTTP，地址为 `http://127.0.0.1:48679/mcp/`。同一时间只能有一个窗口启用。其他客户端可从 MCP 菜单分别复制连接地址和访问令牌，以 `Authorization: Bearer <令牌>` 请求头连接。Codex 的配置字段见[官方 MCP 指南](https://developers.openai.com/codex/mcp/)。

| 分类 | 工具 | 对桌面工作台的操作 |
| --- | --- | --- |
| **工作台与筛选** | `get_workspace` | 读取窗口标题、资源格式、加载与筛选数量、搜索词、导出授权目录、场景/TypeTree/TextMap/AssetMap 概况和前 25 条选中项。 |
| | `load_files` | 将本机指定文件或文件夹（如 `.blk`、UnityFS、`.assets`、原始 BinData）加载到工作台，支持可选 `filters` 按 `search_asset_map` 条目过滤加载。 |
| | `clear_workspace` | 清空当前已加载资源、场景层级与预览释放内存（默认保留已加载的 AssetMap 与简中 TextMap，可设 `clearMaps=true` 一并清空）。 |
| | `search_assets` | 检索当前筛选后的资源列表。`query` 匹配名称、容器或 PathID，`type` 筛选精确 Unity 类型，`selectedOnly` 限定选中项。 |
| | `get_asset_stats` | 统计已加载与当前筛选结果的 Unity 类型分布、源文件与体积汇总。 |
| | `set_asset_filter` | 修改桌面端搜索表达式、类型筛选与排序列，并同步刷新列表。 |
| | `select_asset` | 使用 `assetId` 单选资源、替换当前选区并刷新桌面预览。 |
| | `select_assets` | 批量设置选区（支持 `replace`/`add`/`remove`/`clear` 模式）。 |
| **内容与预览读取** | `get_asset_detail` | 读取完整属性信息及类型专有摘要（贴图尺寸与格式、音频时长、Mesh 顶点数/面数、GameObject 组件等）。 |
| | `read_asset_content` | 免导出直接读取文本、Shader、AnimationClip、MonoBehaviour/Material JSON、序列化 Dump 或十六进制预览（支持分页）。 |
| | `get_asset_preview_image` | 将 `Texture2D` 或 `Sprite` 渲染为 PNG（支持 RGBA 通道筛选与尺寸缩放），以 MCP 图片块直接返回。 |
| **导出** | `export_asset` | 使用 `assetId` 导出单项，支持 `Convert`（默认）、`Raw`、`Dump`、`JSON`。写入授权目录下的独立子目录。 |
| | `export_assets` | 批量导出指定 `assetIds`、当前选中项（`selected`）或筛选结果（`filtered`），支持 `Convert`/`Raw`/`Dump`/`JSON`/`XML`。 |
| | `export_scene_models` | 导出场景模型（FBX），支持指定 `nodeIds`、已勾选节点、全部模型或 `Animator`，支持合并导出与附加 `AnimationClip`。 |
| **场景与类型结构** | `get_scene_hierarchy` | 浏览或搜索场景层级树，返回稳定 `nodeId`、父子结构、勾选状态、模型标记和组件列表。 |
| | `select_scene_node` | 在「场景层级」中展开定位节点（支持 `nodeId` 或 `assetId`），并可设置节点勾选状态。 |
| | `search_type_trees` | 按类名、ClassID 或 Unity 版本检索已加载的 TypeTree，可选返回完整字段结构文本。 |
| **原神配置表与词典** | `inspect_bindata` | 运行原生 `BinDataInspector` 解析 `MiHoYoBinData`（角色/技能组/技能/天赋/武器/突破/材料/来源/副本/能力特效/JSON），支持分页与筛选。 |
| | `query_genshin_data` | 关联查询原神角色技能与各级倍率（`avatar_skills`）或角色/武器突破材料与副本来源（`avatar_promotions`/`weapon_promotions`）。 |
| | `lookup_textmap` | 按十进制哈希批量查简中 TextMap 译文，或按关键词反向检索文本哈希与译文。 |
| **资源映射浏览器** | `get_asset_map_status` | 读取已加载的主映射/对比映射信息与跨版本差异统计（新增、删除、变更、未校验）。 |
| | `search_asset_map` | 按全部/仅主映射/仅对比映射/有变更视图及多字段、类型、正则检索已加载的资源映射条目。 |

重新加载、排序或筛选后，需重新查询 `assetId`（重新加载后需重新查询 `nodeId`）。客户端不能更改导出根目录（始终限制在 `MCPExport` 下）。关闭服务或退出窗口即停止连接；访问令牌随本机用户设置保留。

## 从源码构建

### 环境要求

- **.NET 11 SDK**（构建 CLI 只需此项）
- 构建桌面端还需要 **Node.js**（20.x ≥ 20.19 或 ≥ 22.12）和 **pnpm 12.18.0**。构建脚本按 `pnpm-lock.yaml` 安装依赖，检查 TypeScript 类型并生成离线页面。
- 如需重新编译 C++ 原生库，还需 VS C++ v143 工具集；重编 `HarukaStudio.FBXNative` 另需 Autodesk FBX SDK 2020.3.7（日常开发直接使用 `HarukaStudio.Libraries` 中预编译好的 DLL 即可）

### 常用命令

```powershell
# 单独构建桌面端或 CLI
dotnet build HarukaStudio.Desktop -c Release
dotnet build HarukaStudio.CLI -c Release

# 直接从源码启动桌面工作台
dotnet run --project HarukaStudio.Desktop -c Release

# 一键打包桌面版 + CLI（输出到 dist/net11.0-windows/ 及同名 ZIP）
.\build.ps1

# 如果旧工作台正在运行导致目录被占用，可以指定一个独立子目录打包
.\build.ps1 -ReleaseFolder dev-test

# 制作免安装 CLI 便携包（输出到 dist/HarukaStudio.CLI-win-x64.zip）
.\build-cli.ps1
```

### 开发桌面界面

`HarukaStudio.Desktop` 用 WPF 承载 WebView2，负责文件对话框、资源处理和 MCP 服务。`HarukaStudio.Web` 是 Vue 3 + TypeScript 工作台，通过 WebView2 消息与当前窗口交互。模型预览使用 WebGL 2，音频使用 FMOD。

要使用 Vite 热更新，从仓库根目录打开两个 PowerShell 窗口。先在第一个窗口启动开发服务器，随后在第二个窗口运行桌面宿主。

```powershell
# 窗口一
pnpm --dir HarukaStudio.Web install --frozen-lockfile
pnpm --dir HarukaStudio.Web run dev

# 窗口二
dotnet run --project HarukaStudio.Desktop -- --web-dev
```

## 测试与验证

```powershell
# 运行 .NET 冒烟测试
dotnet run --project HarukaStudio.SmokeTests -c Release

# 单独进行前端类型检查和生产构建
pnpm --dir HarukaStudio.Web run build
```

如果你本地有真实原神客户端包和 `reference/AnimeGameData/` 对照数据，还可以用冒烟程序核对原生配置表解析是否与对照 JSON 一致：

```powershell
# 核对角色技能链（测试服改用 --verify-beta-skill-chain，突破/武器/材料链用 --verify-promotions）
dotnet run --project HarukaStudio.SmokeTests -c Release -- --verify-skill-chain "D:/Game/blocks/00/25539185.blk" "reference/AnimeGameData/7.2.0/ExcelBinOutput"
```

## 致谢与许可

HarukaStudio 承袭自 [Anime Studio](https://github.com/Escartem/AnimeStudio)（含星布谷地[上游适配 PR #147](https://github.com/Escartem/AnimeStudio/pull/147)），其更早的上游为 Razmoth 的 [Studio](https://github.com/RazTools/Studio) 与 Perfare 的 [AssetStudio](https://github.com/Perfare/AssetStudio)。

项目使用或封装了以下第三方组件：

- **Microsoft Edge WebView2、Vue 3、TypeScript 和 Vite** 用于桌面界面及其构建。
- **[ModelContextProtocol.Core](https://github.com/modelcontextprotocol/csharp-sdk)**：桌面 MCP 服务和 Streamable HTTP 传输（Apache-2.0，© Model Context Protocol a Series of LF Projects, LLC）
- **ooz**（[powzix/ooz](https://github.com/powzix/ooz) · [zao/ooz](https://github.com/zao/ooz)）：Kraken 解压
- **Autodesk FBX SDK**（[官方文档](https://aps.autodesk.com/developer/overview/fbx-sdk)）：FBX 导出，封装基于 Perfare 和 hozuki 的工作
- **3Dmigoto**（[bo3b/3Dmigoto](https://github.com/bo3b/3Dmigoto)）与 **HLSLcc**（[Unity-Technologies/HLSLcc](https://github.com/Unity-Technologies/HLSLcc)）：着色器反编译
- **ACL**（[nfrechette/acl](https://github.com/nfrechette/acl)）与 **RTM**（[nfrechette/rtm](https://github.com/nfrechette/rtm)）：动画解压，封装由 Razmoth 编写
- **FMOD Engine**（[官网](https://www.fmod.com/)）：音频预览与导出
- **梦源黑体 / Alacritty / Clink / JetBrainsMono Nerd Font**：界面字体与终端组件


项目本体遵循根目录下的 [LICENSE](LICENSE)（MIT 许可证）。FMOD 依据 Firelight 免费许可用于非商业用途，FBX SDK 遵循 Autodesk 条款，其余第三方组件分别遵循各自许可证（随发行包附带）。

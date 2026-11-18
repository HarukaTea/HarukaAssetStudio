# HarukaGIStudio 更新日志

## 2026-11-18 · 原神正式服 / .NET 11

### 运行与升级

- 新增独立的 `HarukaStudio.GUI-Web.exe`，可双击测试内置 Vue 页面，或用 `--web-dev` 测试热更新。原生 GUI 仍默认打开资源浏览器，并保留原有 Web 启动参数。
- 软件更名为 HarukaStudio，GUI 和 CLI 启动器分别为 `HarukaStudio.GUI.exe` 和 `HarukaStudio.CLI.exe`。调用旧名称的脚本需更新。新版 GUI 的用户设置路径也随程序集名变化。
- 发行包面向 Windows x64，运行整套工具需要 x64 .NET 11 桌面运行时。图像处理依赖升级到 SkiaSharp 4.156.1。

### 资源格式与映射

- 接入上游 BLB3 读取支持，可加载、解包和导出原神正式服的新版 `.blk` 资源。
- 修复串接多个 BLB3 内包的 `.blk` 只处理首包的问题。加载、解包及建表会遍历所有内包，AssetMap 会记录各内包的偏移。
- 移除 Pack、CBT 1、CBT 2、CBT 3 和 CBT 3 Pre。GUI 固定使用正式服，命令行省略 `--game` 或显式传 `--game GI` 都使用 Live。
- 正式服资源映射继续使用编号 2。旧版本设置会自动回退到 Live，旧版本参数及资源映射会被拒绝，不会按正式服误读。
- JSON 资源映射改为流式读取。二进制映射的 MessagePack 依赖更新至 3.1.12。

### 发行包与反馈

- 发行包省去了独立的 `.pdb` 调试符号，仍包含程序集 `Mono.Cecil.Pdb.dll`。OpenTK 仅引入图形预览需要的模块，已移除 OpenAL、Compute 和 Input 包。
- 恢复 Anime Studio 风格的英文界面和提示。原生 GUI、WebView 宿主、CLI 帮助、日志和便携包说明均使用英文。
- 打包时保留开发用的启动器。界面中的主页、报告问题和检查更新均指向 HarukaGIStudio。
- 图形界面和命令行的发行启动器、窗口图标及「关于」页标志统一采用融合头像与金色星徽的设计。ICO 包含 16 至 256 像素的九种尺寸。
- Windows x64 CLI 便携包内置 .NET 11、Alacritty 和 Clink。双击 `HarukaStudio.Terminal.cmd` 可查看彩色帮助和导出示例，并使用 Clink 补全与历史记录。
- 原生 GUI 的 **Enable Console** 使用 104 列 × 26 行的只读 Alacritty 窗口显示彩色日志。手动关闭日志窗口会退出主 GUI。
- 常规 Windows x64 包只携带 x64 Clink，去掉重复的 WebView2 加载器和发布时的调试符号。完整 Clink 源码改为无损压缩的 `.tar.xz`，构建同时生成标准 ZIP。

## 2026-11-18 · 独立维护基线（未发布）

以下记录独立维护起点的快照。表述中的六种格式及编号 2–7 仅适用于该历史快照。

- **格式范围**：GUI 和 CLI 默认读取原神正式服资源，也可选择 Pack 和四种历史测试格式。不再提供其他游戏适配或 UnityCN 密钥管理。
- **中文界面**：资源类型、版本选择及多处操作提示使用中文；显示名称与保存到配置或资源映射中的标识分开。
- **旧数据兼容**：保留原神资源版本编号 2–7，已有 `--game GI` 脚本可继续使用。旧设置若选中了已移除的游戏，会回退到原神正式服；其他游戏的资源映射不会被载入。

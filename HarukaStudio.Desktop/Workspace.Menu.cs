using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using Microsoft.Win32;
using Settings = HarukaStudio.Desktop.Properties.Settings;

namespace HarukaStudio.Desktop;

internal sealed partial class Workspace
{
    private sealed record Menu(string id, string label, string kind, bool enabled = true, bool @checked = false,
        bool checkable = false, Menu[] children = null, string[] options = null, string value = null, bool editable = false);

    private static Menu Action(string id, string name, bool enabled = true) => new(id, name, "action", enabled);
    private static Menu Group(string id, string name, params Menu[] children) => new(id, name, "menu", children: children);
    private static Menu Check(string id, string name, bool value, bool enabled = true) => new(id, name, "action", enabled, value, true);
    private static Menu Field(string id, string name, string value, string[] options = null, bool editable = false) =>
        new(id, name, options == null ? "text" : "select", options: options, value: value, editable: editable);
    private static Menu Separator(string id) => new(id, "", "separator");

    private AssetIndexVersionItem[] indexVersions = [];
    private string indexVersion = "无";
    private bool fetchingVersions;
    private CancellationTokenSource mapCancellation;

    private Menu[] GetMenus()
    {
        var settings = Settings.Default;
        bool loaded = !busy && Studio.exportableAssets.Count > 0;
        bool selected = loaded && selectedAssets.Count > 0;
        bool filtered = loaded && visibleAssets.Count > 0;
        var types = busy ? [] : Studio.exportableAssets.Select(x => x.Type).Distinct().OrderBy(x => x.ToString()).ToArray();
        var formats = Enum.GetValues<ExportListType>().Where(x => x != 0).Select(x =>
            Check("mapType:" + (int)x, x.ToString(), ((ExportListType)settings.assetMapType).HasFlag(x))).ToArray();
        var logs = Enum.GetValues<LoggerEvent>().Where(x => x != LoggerEvent.None && x != LoggerEvent.All).Select(x =>
            Check("logLevel:" + (int)x, UiText.LogLevelLabel(x), Logger.Flags.HasFlag(x))).ToArray();
        Menu Format(string id, string title, string code) => Group(id, title,
            Action(code + ":all", "全部资源", loaded), Action(code + ":selected", "选中的资源", selected),
            Action(code + ":filtered", "筛选结果", filtered));
        return
        [
            Group("file", "文件", Action("loadFileToolStripMenuItem", "加载文件", !busy),
                Action("loadFolderToolStripMenuItem", "加载文件夹", !busy),
                Action("extractFile", "解包文件", !busy), Action("extractFolder", "解包文件夹", !busy),
                Separator("fileDivider"), Action("reset", "重置", !busy), Action("cancel", "中止", busy), Action("exit", "退出")),
            Group("options", "选项",
                Group("game", "资源格式", GameManager.GetGameNames().Select(name =>
                {
                    var game = GameManager.GetGame(name);
                    return Check("game:" + name, UiText.GameVersion(game.Type), Studio.Game.Type == game.Type, !busy);
                }).ToArray()),
                Group("loading", "资源加载", Field("unityVersion", "指定 Unity 版本", unityVersion),
                    Check("resolve", "解析依赖项", settings.enableResolveDependencies),
                    Check("duplicates", "允许重复文件名", settings.allowDuplicates),
                    Check("bundleName", "使用资源包容器名称", settings.useBundleContainerName),
                    Check("skipContainer", "跳过容器路径解析", settings.skipContainer)),
                Action("showExpOpt", "导出选项", !busy),
                Check("displayAll", "显示所有资源", settings.displayAll),
                Check("previewEnabled", "启用预览", settings.enablePreview),
                Check("modelPreview", "启用模型预览", settings.enableModelPreview),
                Check("modelsOnly", "仅显示含模型的对象", settings.modelsOnly),
                Check("displayInfo", "显示资源信息", settings.displayInfo),
                Group("debug", "调试", Check("showErrors", "显示错误消息", showErrors),
                    Action("exportTypes", "导出类型结构", !busy && classes.Count > 0),
                    Check("console", "启用调试终端", settings.enableConsole), Action("clearConsole", "清空调试终端", logWindow != null),
                    Check("fileLogging", "启用文件日志", settings.enableFileLogging), Group("logLevels", "日志级别", logs))),
            Group("export", "导出", Action("exportAllAssetsMenuItem", "全部资源", loaded),
                Action("exportSelectedAssetsMenuItem", "选中的资源", selected),
                Action("exportFilteredAssetsMenuItem", "筛选结果", filtered), Separator("exportDivider"),
                Format("raw", "原始数据", "Raw"), Format("dump", "序列化数据", "Dump"), Format("json", "JSON", "JSON"),
                Format("xml", "将资源列表导出为 XML", "XML"), Action("sceneJson", "场景层级", !busy && sceneRoots.Count > 0),
                Separator("modelDivider"), Check("includeClips", "包含动画剪辑", includeClips),
                Check("mergeModels", "合并导出（仅限所选对象）", mergeModels),
                Action("exportAllModels", "导出全部场景对象", !busy && sceneRoots.Count > 0),
                Action("exportChecked", "导出已勾选的对象", !busy && sceneRoots.Count > 0),
                Action("exportNodes", "导出选中的节点", !busy && sceneSelection != null),
                Separator("vfxDivider"),
                Action("exportAllVfx", "导出全部 VFX 特效", !busy && sceneRoots.Count > 0),
                Action("exportCheckedVfx", "导出已勾选的 VFX 特效", !busy && sceneRoots.Count > 0),
                Action("exportNodeVfx", "导出选中节点的 VFX 特效", !busy && sceneSelection != null)),
            Group("filter", "类型筛选", new[] { Check("typeAll", "全部", allTypes) }.Concat(types.Select(x =>
                Check("type:" + x, UiText.AssetTypeLabel(x), !allTypes && filterTypes.Contains(x)))).ToArray()),
            Group("maps", "映射", Group("assetMap", "资源映射（AssetMap）", Action("buildAssetMap", "生成", !busy),
                    Group("mapTypes", "映射文件格式", formats), Action("assetBrowserToolStripMenuItem", "打开资源映射浏览器", !busy)),
                Group("cabMap", "CAB 依赖映射", Field("cabName", "映射名称", cabName, busy ? [] : AssetsHelper.GetMaps(), true),
                    Action("buildCab", "生成", !busy), Action("loadCab", "加载", !busy),
                    Action("deleteCab", "删除", !busy && ValidMapName(cabName))),
                Group("both", "资源映射和 CAB 依赖映射", Field("bothName", "映射名称", bothName),
                    Action("buildBoth", "同时生成两种映射", !busy)),
                Group("assetIndex", "资源索引（AssetIndex）", Group("toolStripMenuItem19", "从 GitHub 加载",
                        Field("indexVersion", "版本", indexVersion, ["无", .. indexVersions.Select(x => x.ToString())])),
                    Action("loadIndex", "从文件加载", !busy)) with { enabled = Studio.Game.Type.IsGI() },
                Action("importTextMap", "导入简中 TextMap…", !busy)),
            Group("mcp", mcp == null ? "MCP" : "MCP · 已开启",
                Check("mcpToggle", "启用本机 MCP 服务", mcp != null, !busy),
                Action("mcpConfig", "复制 Codex 配置", mcp != null && !busy),
                Action("mcpUrl", "复制连接地址", mcp != null && !busy),
                Action("mcpToken", "复制访问令牌", mcp != null && !busy),
                Separator("mcpDivider"),
                Action("mcpOpenExport", "打开导出目录（MCPExport）", !busy)),
            Action("about", "关于")
        ];
    }

    private void SendMenus()
    {
        if (ready) Send(new { type = "menus", menus = GetMenus(), version = Program.DisplayVersion });
    }

    private async Task InvokeMenu(string id, string value)
    {
        if (id == "exit") { window.Close(); return; }
        if (id == "cancel")
        {
            Studio.assetsManager.tokenSource.Cancel();
            mapCancellation?.Cancel();
            return;
        }
        if (busy) return;
        var settings = Settings.Default;
        switch (id)
        {
            case "mcpToggle":
            case "mcpConfig":
            case "mcpUrl":
            case "mcpToken":
            case "mcpOpenExport":
                HandleMcpMenu(id);
                return;
            case "loadFileToolStripMenuItem": await Load(PickFiles()); return;
            case "loadFolderToolStripMenuItem":
                if (PickFolder("选择文件夹") is { } folder) await Load([folder]);
                return;
            case "extractFile":
            case "extractFolder":
                await Extract(id == "extractFolder"); return;
            case "reset":
                ClearWorkspace(); AssetsHelper.Clear(); ClearMapBrowser();
                textMap = null;
                textMapRevision++;
                SetStatus("就绪"); await RunOperation(() => LoadTextMap()); return;
            case "exportAllAssetsMenuItem": await ExportSelection("all", ExportType.Convert); return;
            case "exportSelectedAssetsMenuItem": await ExportSelection("selected", ExportType.Convert); return;
            case "exportFilteredAssetsMenuItem": await ExportSelection("filtered", ExportType.Convert); return;
            case "exportAllModels":
            case "exportChecked":
            case "exportNodes":
            case "exportAnimatorClips": await ExportModels(id); return;
            case "exportAllVfx":
            case "exportCheckedVfx":
            case "exportNodeVfx": await ExportVfx(id); return;
            case "sceneJson":
            case "exportTypes": await ExportStructure(id == "sceneJson"); return;
            case "copyCell": if (!string.IsNullOrEmpty(contextCell)) Clipboard.SetText(contextCell); return;
            case "copyImage": CopyPreviewImage(); return;
            case "openSource":
                var sourcePath = contextAsset?.RawSourcePath ?? contextAsset?.SourceFile?.SourcePath;
                if (!File.Exists(sourcePath) && SplitFileStream.HasSplitParts(sourcePath)) sourcePath += ".split0";
                if (File.Exists(sourcePath))
                    Process.Start(new ProcessStartInfo("explorer.exe") { Arguments = $"/select,\"{sourcePath}\"" });
                return;
            case "goToScene":
                if (contextAsset?.TreeNode is { } node)
                {
                    sceneSelection = node;
                    for (var parent = node.Parent; parent != null; parent = parent.Parent) parent.Expanded = true;
                    SelectTab("resources", 0);
                    RebuildScene(true);
                }
                return;
            case "showExpOpt": OpenOptions(); return;
            case "assetBrowserToolStripMenuItem": OpenDialog("map"); return;
            case "about": OpenDialog("about"); return;
            case "unityVersion": unityVersion = value.Trim(); return;
            case "resolve": settings.enableResolveDependencies = !settings.enableResolveDependencies;
                Studio.assetsManager.ResolveDependencies = settings.enableResolveDependencies; break;
            case "duplicates": settings.allowDuplicates = !settings.allowDuplicates; break;
            case "bundleName": settings.useBundleContainerName = !settings.useBundleContainerName; break;
            case "skipContainer": settings.skipContainer = !settings.skipContainer; Studio.SkipContainer = settings.skipContainer; break;
            case "displayAll": settings.displayAll = !settings.displayAll; break;
            case "previewEnabled": settings.enablePreview = !settings.enablePreview; RefreshPreview(); break;
            case "modelPreview": settings.enableModelPreview = !settings.enableModelPreview; RefreshPreview(); break;
            case "modelsOnly": settings.modelsOnly = !settings.modelsOnly; FilterAssets(); break;
            case "displayInfo": settings.displayInfo = !settings.displayInfo; SendPreview(); break;
            case "includeClips": includeClips = !includeClips; return;
            case "mergeModels": mergeModels = !mergeModels; return;
            case "showErrors": showErrors = !showErrors; return;
            case "console": settings.enableConsole = !settings.enableConsole; UpdateConsole(); break;
            case "clearConsole": logWindow?.Clear(); return;
            case "fileLogging": settings.enableFileLogging = !settings.enableFileLogging; Logger.FileLogging = settings.enableFileLogging; break;
            case "typeAll": allTypes = !allTypes; filterTypes.Clear(); FilterAssets(); return;
            case "cabName":
                var requested = value.Trim();
                if (AssetsHelper.GetMaps().Contains(requested, StringComparer.OrdinalIgnoreCase))
                {
                    await RunOperation(async () =>
                    {
                        if (await Task.Run(() => AssetsHelper.LoadCABMapInternal(requested)))
                            settings.selectedCABMapName = cabName = requested;
                        else SetStatus("加载 CAB 依赖映射失败，已保留原映射。");
                    });
                }
                else
                {
                    cabName = requested;
                    AssetsHelper.Clear();
                }
                break;
            case "bothName": bothName = value.Trim(); return;
            case "buildCab":
            case "buildBoth":
            case "buildAssetMap": await BuildMap(id); return;
            case "loadCab":
                if (PickFiles("CAB 依赖映射|*.bin", false) is [var cab])
                    await RunOperation(async () =>
                    {
                        if (await Task.Run(() => AssetsHelper.LoadCABMap(cab)))
                            cabName = AssetsHelper.CurrentCABMapName;
                        else SetStatus("加载 CAB 依赖映射失败，已保留原映射。");
                    });
                return;
            case "deleteCab":
                if (ValidMapName(cabName) && Confirm($"要删除 CAB 依赖映射「{cabName}」吗？"))
                {
                    File.Delete(Path.Combine(AssetsHelper.MapName, cabName + ".bin"));
                    settings.selectedCABMapName = cabName = "";
                    AssetsHelper.Clear();
                }
                break;
            case "loadIndex":
                if (PickFiles("资源索引（JSON）|*.json", false) is [var path]) await LoadIndex(() => Task.FromResult(path), "无");
                return;
            case "importTextMap": await ImportTextMap(); return;
            case "indexVersion":
                if (indexVersions.FirstOrDefault(x => x.ToString() == value) is { } version)
                {
                    await LoadIndex(() => AIVersionManager.FetchAI(version.Version), value);
                    UpdateVersions();
                }
                return;
            default:
                var parts = id.Split(':', 2);
                if (parts.Length != 2) return;
                if (parts[0] == "game" && GameManager.GetGame(parts[1]) is { } game)
                {
                    if (game == Studio.Game) return;
                    Studio.Game = Studio.assetsManager.Game = game;
                    settings.selectedGame = (int)game.Type;
                    settings.selectedCABMapName = cabName = "";
                    AssetsHelper.Clear();
                    ResourceIndex.Clear();
                    indexVersion = "无";
                    ClearWorkspace();
                    ClearMapBrowser();
                    SetStatus("当前资源格式为" + UiText.GameVersion(game.Type) + "。");
                }
                else if (parts[0] == "type" && Enum.TryParse<ClassIDType>(parts[1], out var classType))
                {
                    if (allTypes) { filterTypes.Clear(); allTypes = false; }
                    if (!filterTypes.Add(classType)) filterTypes.Remove(classType);
                    FilterAssets();
                    return;
                }
                else if (parts[0] == "mapType" && int.TryParse(parts[1], out var mapType)) settings.assetMapType ^= mapType;
                else if (parts[0] == "logLevel" && int.TryParse(parts[1], out var logLevel))
                {
                    settings.loggerEventType ^= logLevel;
                    Logger.Flags = (LoggerEvent)settings.loggerEventType;
                }
                else if (parts[0] == "XML") await ExportSelection(parts[1], ExportType.Convert, true);
                else if (Enum.TryParse<ExportType>(parts[0], true, out var exportType)) await ExportSelection(parts[1], exportType);
                else return;
                break;
        }
        settings.Save();
    }

    private Task ExportSelection(string scope, ExportType type, bool xml = false)
    {
        var assets = scope switch
        {
            "selected" => Selection(), "filtered" => visibleAssets.ToList(), _ => Studio.exportableAssets.ToList()
        };
        if (assets.Count == 0) { SetStatus("请选择可导出的资源。"); return Task.CompletedTask; }
        if (PickFolder("选择导出文件夹", true) is not { } folder) return Task.CompletedTask;
        return RunOperation(() => xml ? Studio.ExportAssetsList(folder, assets, ExportListType.XML) :
            Studio.ExportAssets(folder, assets, type, Settings.Default.openAfterExport));
    }

    private Task ExportModels(string action)
    {
        var selected = Selection();
        var clips = (includeClips || action == "exportAnimatorClips") ? selected.Where(a => a.Type == ClassIDType.AnimationClip).ToList() : null;
        if (action == "exportAnimatorClips" && selected.FirstOrDefault(a => a.Type == ClassIDType.Animator) is { } animator)
        {
            var directory = PickFolder("选择导出文件夹", true);
            return directory == null ? Task.CompletedTask : RunOperation(() =>
                Studio.ExportAnimatorWithAnimationClip(animator, clips, Path.Combine(directory, "Animator") + Path.DirectorySeparatorChar));
        }
        if (action == "exportChecked" && mergeModels)
        {
            var roots = new List<GameObject>();
            Studio.GetSelectedParentNode(sceneRoots, roots);
            if (roots.Count == 0) { SetStatus("请勾选要导出的场景对象。"); return Task.CompletedTask; }
            var save = new SaveFileDialog { Filter = "FBX 模型|*.fbx", InitialDirectory = saveDirectory };
            return save.ShowDialog(window) == true ? RunOperation(() => Studio.ExportObjectsMergeWithAnimationClip(save.FileName, roots, clips)) : Task.CompletedTask;
        }
        if (PickFolder("选择导出文件夹", true) is not { } folder) return Task.CompletedTask;
        return action switch
        {
            "exportAllModels" => RunOperation(() => Studio.ExportSplitObjects(folder, sceneRoots)),
            "exportNodes" when sceneSelection != null => RunOperation(() => Studio.ExportNodesWithAnimationClip(folder + Path.DirectorySeparatorChar, [sceneSelection], clips)),
            _ => RunOperation(() => Studio.ExportObjectsWithAnimationClip(folder, sceneRoots, clips))
        };
    }

    private Task ExportVfx(string action)
    {
        var gameObjects = new List<GameObject>();
        var seen = new HashSet<GameObject>(ReferenceEqualityComparer.Instance);
        if (action == "exportCheckedVfx")
        {
            Studio.GetSelectedParentNode(sceneRoots, gameObjects);
            if (gameObjects.Count == 0) { SetStatus("请勾选要导出的场景对象。"); return Task.CompletedTask; }
        }
        else if (action == "exportNodeVfx")
        {
            if (sceneSelection == null) { SetStatus("请选择要导出的场景节点。"); return Task.CompletedTask; }
            if (sceneSelection is GameObjectTreeNode goNode)
                gameObjects.Add(goNode.gameObject);
            else
                CollectTopGameObjects(sceneSelection.Nodes, gameObjects, seen, requireVfx: true);
            if (gameObjects.Count == 0) { SetStatus("选中的节点不包含 VFX 特效对象。"); return Task.CompletedTask; }
        }
        else
        {
            CollectTopGameObjects(sceneRoots, gameObjects, seen, requireVfx: true);
            if (gameObjects.Count == 0) { SetStatus("当前场景中未找到包含 VFX 特效的对象。"); return Task.CompletedTask; }
        }

        if (PickFolder("选择 VFX 导出文件夹", true) is not { } folder) return Task.CompletedTask;
        return RunOperation(() => Studio.ExportVfxObjects(folder, gameObjects));
    }

    private Task ExportStructure(bool scene)
    {
        if (scene)
        {
            var dialog = new SaveFileDialog { Filter = "场景层级（JSON）|*.json", FileName = "scene.json" };
            if (dialog.ShowDialog(window) != true) return Task.CompletedTask;
            static bool IncludesModel(SceneNode node) => node is GameObjectTreeNode model && model.gameObject.m_Transform?.m_Father.IsNull == false
                ? model.gameObject.m_Animator != null : node.Nodes.Any(IncludesModel);
            static object Node(SceneNode node)
            {
                var children = new Dictionary<string, object>();
                foreach (var child in node.Nodes.Where(IncludesModel)) children.TryAdd(child.Text, Node(child));
                return children.Count == 0 ? "" : children;
            }
            var roots = new Dictionary<string, object>();
            foreach (var root in sceneRoots) roots.TryAdd(root.Text, Node(root));
            File.WriteAllText(dialog.FileName, Newtonsoft.Json.JsonConvert.SerializeObject(roots, Newtonsoft.Json.Formatting.Indented));
            SetStatus("已导出场景层级。");
        }
        else if (PickFolder("选择导出文件夹", true) is { } folder)
        {
            foreach (var (item, version) in classes)
            {
                string dir = Path.Combine(folder, Exporter.FixFileName(version));
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, Exporter.FixFileName(item.ClassId + " " + item.Text) + ".txt"), item.ToString());
            }
        }
        return Task.CompletedTask;
    }

    private async Task Extract(bool folder)
    {
        string[] paths = folder ? PickFolder("选择文件夹") is { } dir ? [dir] : [] : PickFiles();
        if (paths.Length == 0 || PickFolder("选择解包输出文件夹", true) is not { } output) return;
        await RunOperation(async () =>
        {
            var count = await Task.Run(() => folder ? Studio.ExtractFolder(paths[0], output) : Studio.ExtractFile(paths, output));
            SetStatus(Studio.assetsManager.tokenSource.IsCancellationRequested
                ? $"已中止解包，已写出 {count:N0} 个文件。" : $"已解包 {count:N0} 个文件。");
        });
    }

    private static bool ValidMapName(string name) => !string.IsNullOrWhiteSpace(name) &&
        name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && name is not "." and not "..";

    private async Task BuildMap(string command)
    {
        var name = command == "buildBoth" ? bothName : cabName;
        string output = null;
        var format = (ExportListType)Settings.Default.assetMapType;
        var formats = new (ExportListType Type, string Extension)[]
        {
            (ExportListType.MessagePack, ".map"), (ExportListType.JSON, ".json"), (ExportListType.XML, ".xml")
        }.Where(item => format.HasFlag(item.Type)).ToArray();
        if (command != "buildCab" && formats.Length == 0) { SetStatus("请至少选择一种映射文件格式。"); return; }
        if (command == "buildAssetMap")
        {
            var save = new SaveFileDialog
            {
                FileName = "assets_map", InitialDirectory = saveDirectory, DefaultExt = formats[0].Extension,
                Filter = "资源映射|" + string.Join(";", formats.Select(item => "*" + item.Extension)),
                OverwritePrompt = false // Confirm all selected formats together below.
            };
            if (save.ShowDialog(window) != true) return;
            name = Path.GetFileNameWithoutExtension(save.FileName);
            saveDirectory = output = Path.GetDirectoryName(save.FileName);
        }
        if (!ValidMapName(name)) { SetStatus("请输入有效的映射名称。"); return; }
        if (PickFolder("选择游戏文件夹") is not { } folder) return;
        if (command == "buildBoth" && (output = PickFolder("选择导出文件夹", true)) == null) return;
        var targets = new List<string>();
        if (command != "buildAssetMap") targets.Add(Path.GetFullPath(Path.Combine(AssetsHelper.MapName, name + ".bin")));
        if (output != null) targets.AddRange(formats.Select(item => Path.Combine(output, name + item.Extension)));
        var existing = targets.Where(File.Exists).ToArray();
        if (existing.Length > 0 && !Confirm("要替换以下映射文件吗？\n" + string.Join("\n", existing))) return;
        await RunOperation(async () =>
        {
            using var source = new CancellationTokenSource();
            mapCancellation = source;
            try
            {
                AssetsHelper.SetUnityVersion(unityVersion);
                var files = await Task.Run(() => Directory.GetFiles(folder, "*", SearchOption.AllDirectories));
                switch (command)
                {
                    case "buildCab": await Task.Run(() => AssetsHelper.BuildCABMap(files, name, folder, Studio.Game, source.Token)); break;
                    case "buildBoth": await AssetsHelper.BuildBoth(files, name, folder, Studio.Game, output, format, cancellationToken: source.Token); break;
                    default: await AssetsHelper.BuildAssetMap(files, name, Studio.Game, output, format, cancellationToken: source.Token); break;
                }
                if (command != "buildAssetMap") cabName = AssetsHelper.CurrentCABMapName;
            }
            catch (OperationCanceledException) when (source.IsCancellationRequested) { SetStatus("已取消生成映射。"); }
            finally { mapCancellation = null; }
        });
    }

    private async Task LoadIndexVersions()
    {
        if (fetchingVersions || busy) return;
        fetchingVersions = true;
        try { if (await AIVersionManager.FetchVersions()) UpdateVersions(); }
        finally { fetchingVersions = false; }
    }

    private void UpdateVersions()
    {
        indexVersions = AIVersionManager.GetVersions().Select(x => new AssetIndexVersionItem(x.Item1, x.Item2)).ToArray();
        SendMenus();
    }

    private Task LoadIndex(Func<Task<string>> fetch, string version) => RunOperation(async () =>
    {
        if (Studio.SkipContainer) { SetStatus("容器路径解析已停用。"); return; }
        var path = await fetch();
        if (string.IsNullOrEmpty(path)) return;
        if (!await Task.Run(() => ResourceIndex.TryLoad(path))) { SetStatus("资源索引加载失败。"); return; }
        indexVersion = version;
        Studio.UpdateContainers();
        FilterAssets();
    });

    private void OpenDialog(string view)
    {
        activeDialog = view;
        Send(new { type = "dialog", view });
    }

    private void CloseDialog()
    {
        activeDialog = "";
        Send(new { type = "dialog", view = "" });
    }
}

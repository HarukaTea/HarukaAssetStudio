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
    private string indexVersion = "None";
    private bool cabLoaded, fetchingVersions;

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
            Check("logLevel:" + (int)x, x.ToString(), Logger.Flags.HasFlag(x))).ToArray();
        Menu Format(string id, string title, string code) => Group(id, title,
            Action(code + ":all", "All assets", loaded), Action(code + ":selected", "Selected assets", selected),
            Action(code + ":filtered", "Filtered assets", filtered));
        return
        [
            Group("file", "File", Action("loadFileToolStripMenuItem", "Load file", !busy),
                Action("loadFolderToolStripMenuItem", "Load folder", !busy),
                Action("extractFile", "Extract file", !busy), Action("extractFolder", "Extract folder", !busy),
                Separator("fileDivider"), Action("reset", "Reset", !busy), Action("cancel", "Abort", busy), Action("exit", "Exit")),
            Group("options", "Options",
                Group("loading", "Asset loading", Field("unityVersion", "Specify Unity version", unityVersion),
                    Check("resolve", "Resolve dependencies", settings.enableResolveDependencies),
                    Check("duplicates", "Allow duplicates", settings.allowDuplicates),
                    Check("bundleName", "Use bundle container name", settings.useBundleContainerName),
                    Check("skipContainer", "Skip container", settings.skipContainer)),
                Action("showExpOpt", "Export options", !busy),
                Check("displayAll", "Display all assets", settings.displayAll),
                Check("previewEnabled", "Enable preview", settings.enablePreview),
                Check("modelPreview", "Enable model preview", settings.enableModelPreview),
                Check("modelsOnly", "Show models only", settings.modelsOnly),
                Check("displayInfo", "Display asset information", settings.displayInfo),
                Group("debug", "Debug", Check("showErrors", "Show error messages", showErrors),
                    Action("exportTypes", "Export class structures", !busy && classes.Count > 0),
                    Check("console", "Enable Console", settings.enableConsole), Action("clearConsole", "Clear Console", logWindow != null),
                    Check("fileLogging", "Enable file logging", settings.enableFileLogging), Group("logLevels", "Logged events", logs))),
            Group("export", "Export", Action("exportAllAssetsMenuItem", "All assets", loaded),
                Action("exportSelectedAssetsMenuItem", "Selected assets", selected),
                Action("exportFilteredAssetsMenuItem", "Filtered assets", filtered), Separator("exportDivider"),
                Format("raw", "Raw", "Raw"), Format("dump", "Dump", "Dump"), Format("json", "JSON", "JSON"),
                Format("xml", "Asset list to XML", "XML"), Action("sceneJson", "Scene hierarchy", !busy && sceneRoots.Count > 0),
                Separator("modelDivider"), Check("includeClips", "Include AnimationClips", includeClips),
                Check("mergeModels", "Merge (only selected)", mergeModels),
                Action("exportAllModels", "Export all scene objects", !busy && sceneRoots.Count > 0),
                Action("exportChecked", "Export checked objects", !busy && sceneRoots.Count > 0),
                Action("exportNodes", "Export selected nodes", !busy && sceneSelection != null)),
            Group("filter", "Filter Type", new[] { Check("typeAll", "All", allTypes) }.Concat(types.Select(x =>
                Check("type:" + x, x.ToString(), !allTypes && filterTypes.Contains(x)))).ToArray()),
            Group("maps", "Maps", Group("assetMap", "Asset Map", Action("buildAssetMap", "Build", !busy),
                    Group("mapTypes", "Map Type", formats), Action("assetBrowserToolStripMenuItem", "Open Asset Browser", !busy)),
                Group("cabMap", "CAB Map", Field("cabName", "Map name", cabName, busy ? [] : AssetsHelper.GetMaps(), true),
                    Action("buildCab", "Build", !busy), Action("loadCab", "Load", !busy),
                    Action("deleteCab", "Delete", !busy && ValidMapName(cabName))),
                Group("both", "Asset Map and CAB Map", Field("bothName", "Map name", bothName),
                    Action("buildBoth", "Build Both", !busy)),
                Group("assetIndex", "Asset Index", Group("toolStripMenuItem19", "Load from GitHub",
                        Field("indexVersion", "Version", indexVersion, ["None", .. indexVersions.Select(x => x.ToString())])),
                    Action("loadIndex", "Load from file", !busy))),
            Action("about", "About")
        ];
    }

    private void SendMenus()
    {
        if (ready) Send(new { type = "menus", menus = GetMenus(), version = typeof(Workspace).Assembly.GetName().Version.ToString(3) });
    }

    private async Task InvokeMenu(string id, string value)
    {
        if (id == "exit") { window.Close(); return; }
        if (id == "cancel")
        {
            Studio.assetsManager.tokenSource.Cancel();
            AssetsHelper.tokenSource.Cancel();
            return;
        }
        if (busy) return;
        var settings = Settings.Default;
        switch (id)
        {
            case "loadFileToolStripMenuItem": await Load(PickFiles()); return;
            case "loadFolderToolStripMenuItem":
                if (PickFolder("Select a folder") is { } folder) await Load([folder]);
                return;
            case "extractFile":
            case "extractFolder":
                await Extract(id == "extractFolder"); return;
            case "reset":
                ClearWorkspace(); AssetsHelper.Clear(); ClearMapBrowser();
                cabLoaded = false;
                SetStatus("Ready"); return;
            case "exportAllAssetsMenuItem": await ExportSelection("all", ExportType.Convert); return;
            case "exportSelectedAssetsMenuItem": await ExportSelection("selected", ExportType.Convert); return;
            case "exportFilteredAssetsMenuItem": await ExportSelection("filtered", ExportType.Convert); return;
            case "exportAllModels":
            case "exportChecked":
            case "exportNodes":
            case "exportAnimatorClips": await ExportModels(id); return;
            case "sceneJson":
            case "exportTypes": await ExportStructure(id == "sceneJson"); return;
            case "copyCell": if (!string.IsNullOrEmpty(contextCell)) Clipboard.SetText(contextCell); return;
            case "copyImage": CopyPreviewImage(); return;
            case "openSource":
                if (currentAsset?.SourceFile is { } file && File.Exists(file.originalPath ?? file.fullName))
                    Process.Start(new ProcessStartInfo("explorer.exe") { Arguments = $"/select,\"{file.originalPath ?? file.fullName}\"" });
                return;
            case "goToScene":
                if (currentAsset?.TreeNode is { } node)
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
                cabName = value.Trim();
                cabLoaded = false;
                if (AssetsHelper.GetMaps().Contains(cabName))
                {
                    await RunOperation(async () => cabLoaded = await Task.Run(() => AssetsHelper.LoadCABMapInternal(cabName)));
                    if (cabLoaded) settings.selectedCABMapName = cabName;
                }
                break;
            case "bothName": bothName = value.Trim(); return;
            case "buildCab":
            case "buildBoth":
            case "buildAssetMap": await BuildMap(id); return;
            case "loadCab":
                if (PickFiles("CAB Map|*.bin", false) is [var cab])
                    await RunOperation(async () => cabLoaded = await Task.Run(() => AssetsHelper.LoadCABMap(cab)));
                return;
            case "deleteCab":
                if (ValidMapName(cabName) && Confirm($"Delete CAB map \"{cabName}\"?"))
                {
                    File.Delete(Path.Combine(AssetsHelper.MapName, cabName + ".bin"));
                    settings.selectedCABMapName = cabName = "";
                    AssetsHelper.Clear();
                    cabLoaded = false;
                }
                break;
            case "loadIndex":
                if (PickFiles("Asset Index JSON|*.json", false) is [var path]) await LoadIndex(() => Task.FromResult(path));
                return;
            case "indexVersion":
                if (indexVersions.FirstOrDefault(x => x.ToString() == value) is { } version)
                {
                    indexVersion = value;
                    await LoadIndex(() => AIVersionManager.FetchAI(version.Version));
                    UpdateVersions();
                }
                return;
            default:
                var parts = id.Split(':', 2);
                if (parts.Length != 2) return;
                if (parts[0] == "type" && Enum.TryParse<ClassIDType>(parts[1], out var classType))
                {
                    if (allTypes) { filterTypes.Clear(); allTypes = false; }
                    if (!filterTypes.Add(classType)) filterTypes.Remove(classType);
                    FilterAssets();
                    return;
                }
                if (parts[0] == "mapType" && int.TryParse(parts[1], out var mapType)) settings.assetMapType ^= mapType;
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
        if (assets.Count == 0) { SetStatus("No exportable assets selected."); return Task.CompletedTask; }
        if (PickFolder("Select the export folder", true) is not { } folder) return Task.CompletedTask;
        return RunOperation(() => xml ? Studio.ExportAssetsList(folder, assets, ExportListType.XML) :
            Studio.ExportAssets(folder, assets, type, Settings.Default.openAfterExport));
    }

    private Task ExportModels(string action)
    {
        var selected = Selection();
        var clips = (includeClips || action == "exportAnimatorClips") ? selected.Where(a => a.Type == ClassIDType.AnimationClip).ToList() : null;
        if (action == "exportAnimatorClips" && selected.FirstOrDefault(a => a.Type == ClassIDType.Animator) is { } animator)
        {
            var directory = PickFolder("Select the export folder", true);
            return directory == null ? Task.CompletedTask : RunOperation(() =>
                Studio.ExportAnimatorWithAnimationClip(animator, clips, Path.Combine(directory, "Animator") + Path.DirectorySeparatorChar));
        }
        if (action == "exportChecked" && mergeModels)
        {
            var roots = new List<GameObject>();
            Studio.GetSelectedParentNode(sceneRoots, roots);
            if (roots.Count == 0) { SetStatus("Check the scene objects to export."); return Task.CompletedTask; }
            var save = new SaveFileDialog { Filter = "FBX model|*.fbx", InitialDirectory = saveDirectory };
            return save.ShowDialog(window) == true ? RunOperation(() => Studio.ExportObjectsMergeWithAnimationClip(save.FileName, roots, clips)) : Task.CompletedTask;
        }
        if (PickFolder("Select the export folder", true) is not { } folder) return Task.CompletedTask;
        return action switch
        {
            "exportAllModels" => RunOperation(() => Studio.ExportSplitObjects(folder, sceneRoots)),
            "exportNodes" when sceneSelection != null => RunOperation(() => Studio.ExportNodesWithAnimationClip(folder + Path.DirectorySeparatorChar, [sceneSelection], clips)),
            _ => RunOperation(() => Studio.ExportObjectsWithAnimationClip(folder, sceneRoots, clips))
        };
    }

    private Task ExportStructure(bool scene)
    {
        if (scene)
        {
            var dialog = new SaveFileDialog { Filter = "Scene Hierarchy dump|*.json", FileName = "scene.json" };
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
            SetStatus("Scene Hierarchy exported.");
        }
        else if (PickFolder("Select the export folder", true) is { } folder)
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
        string[] paths = folder ? PickFolder("Select a folder") is { } dir ? [dir] : [] : PickFiles();
        if (paths.Length == 0 || PickFolder("Select the extraction folder", true) is not { } output) return;
        await RunOperation(async () =>
        {
            var count = await Task.Run(() => folder ? Studio.ExtractFolder(paths[0], output) : Studio.ExtractFile(paths, output));
            SetStatus($"Finished extracting {count} files.");
        });
    }

    private static bool ValidMapName(string name) => !string.IsNullOrWhiteSpace(name) &&
        name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && name is not "." and not "..";

    private async Task BuildMap(string command)
    {
        var name = command == "buildBoth" ? bothName : cabName;
        string output = null;
        var format = (ExportListType)Settings.Default.assetMapType;
        if (command != "buildCab" && format == 0) { SetStatus("Select at least one map format."); return; }
        if (command == "buildAssetMap")
        {
            var save = new SaveFileDialog { FileName = "assets_map", Filter = "Asset Map|*.map", InitialDirectory = saveDirectory, OverwritePrompt = true };
            if (save.ShowDialog(window) != true) return;
            name = Path.GetFileNameWithoutExtension(save.FileName);
            saveDirectory = output = Path.GetDirectoryName(save.FileName);
        }
        if (!ValidMapName(name)) { SetStatus("Enter a valid map name."); return; }
        if (command != "buildAssetMap" && File.Exists(Path.Combine(AssetsHelper.MapName, name + ".bin")) &&
            !Confirm($"Replace the existing CAB map \"{name}\"?")) return;
        if (PickFolder("Select game folder") is not { } folder) return;
        if (command == "buildBoth" && (output = PickFolder("Select the export folder", true)) == null) return;
        await RunOperation(() => Task.Run(async () =>
        {
            AssetsHelper.SetUnityVersion(unityVersion);
            var files = Directory.GetFiles(folder, "*", SearchOption.AllDirectories);
            switch (command)
            {
                case "buildCab": AssetsHelper.BuildCABMap(files, name, folder, Studio.Game); break;
                case "buildBoth": await AssetsHelper.BuildBoth(files, name, folder, Studio.Game, output, format); break;
                default: await AssetsHelper.BuildAssetMap(files, name, Studio.Game, output, format); break;
            }
        }));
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

    private Task LoadIndex(Func<Task<string>> fetch) => RunOperation(async () =>
    {
        if (Studio.SkipContainer) { SetStatus("Container recovery is disabled."); return; }
        var path = await fetch();
        if (string.IsNullOrEmpty(path)) return;
        await Task.Run(() => ResourceIndex.FromFile(path));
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

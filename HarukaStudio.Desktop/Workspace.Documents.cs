using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using Microsoft.Win32;
using Settings = HarukaStudio.Desktop.Properties.Settings;
using static HarukaStudio.AssetsManager;

namespace HarukaStudio.Desktop;

internal sealed partial class Workspace
{
    private static readonly string[] ExplorerTabs = ["场景层级", "资源列表", "资源类型"];
    private static readonly string[] PreviewTabs = ["预览", "序列化数据"];
    private static readonly (string Name, int Width)[] AssetColumns =
        [("名称", 210), ("容器路径", 240), ("类型", 155), ("路径 ID", 140), ("大小", 85), ("资源哈希", 260)];
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);
    private readonly HashSet<int> selectedAssets = [];
    private readonly HashSet<ClassIDType> filterTypes = [];
    private List<SceneNode> sceneRoots = [];
    private (List<SceneNode> Roots, string Query, List<SceneNode> Nodes) sceneMatches;
    private List<AssetItem> visibleAssets = [];
    private readonly List<(SceneNode Node, int Depth)> sceneRows = [];
    private List<(TypeTreeItem Item, string Version)> classes = [];
    private int previewTab, resourceTab, assetRevision, sceneRevision, classRevision;
    private int selectionAnchor = -1, classSelection = -1, sortColumn = -1;
    private bool reverseSort, allTypes = true, showErrors = true, includeClips, mergeModels;
    private SceneNode sceneSelection;
    private AssetItem currentAsset;
    private AssetItem contextAsset;
    private string assetSearch = "", sceneSearch = "", unityVersion = "";
    private string openDirectory = "", saveDirectory = "";
    private string cabName = "", bothName = "", contextCell = "", activeDialog = "";

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile, TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalMemoryStatusEx(ref MemoryStatus status);

    private void ApplySettings()
    {
        var settings = Settings.Default;
        Studio.Game = GameManager.GetGame((GameType)settings.selectedGame) ?? GameManager.GetGame(GameType.GI);
        var manager = Studio.assetsManager;
        manager.Game = Studio.Game;
        manager.ResolveDependencies = settings.enableResolveDependencies;
        manager.SpecifyUnityVersion = unityVersion;
        Studio.SkipContainer = settings.skipContainer;
        MiHoYoBinData.Encrypted = settings.encrypted;
        MiHoYoBinData.Key = settings.key;
        AssetsHelper.Minimal = settings.minimalAssetMap;
        Logger.Flags = (LoggerEvent)settings.loggerEventType;
        try { TypeFlags.SetTypes(TypeFlags.ParseTypes(settings.types)); }
        catch (Newtonsoft.Json.JsonException)
        {
            TypeFlags.SetTypes(TypeFlags.ParseTypes((string)settings.Properties["types"].DefaultValue));
        }
        cabName = settings.selectedCABMapName;
    }

    private async Task HandleWorkspace(string type, JsonElement message)
    {
        switch (type)
        {
            case "ready":
                ready = true;
                SendChrome();
                SendMenus();
                SendStatus();
                if (startupPaths.Length > 0)
                {
                    var paths = startupPaths;
                    startupPaths = [];
                    await Load(paths);
                }
                break;
            case "workspaceTab":
                SelectTab(message.Text("pane"), message.Int("index"));
                break;
            case "workspaceKey":
                HandlePreviewKey(message.Int("key"));
                break;
            case "openMenu":
                if (message.Text("id") == "toolStripMenuItem19") await LoadIndexVersions();
                break;
            case "invokeMenu":
                await InvokeMenu(message.Text("id"), message.Text("value"));
                SendMenus();
                break;
            case "dialogClose":
                CloseDialog();
                break;
        }
    }

    private void SelectTab(string pane, int index)
    {
        if (pane == "preview" && index >= 0 && index < PreviewTabs.Length)
        {
            previewTab = index;
            if (previewTab == 1 && !busy) RefreshDump();
        }
        if (pane == "resources" && index >= 0 && index < ExplorerTabs.Length)
        {
            resourceTab = index;
            SendInspector();
        }
        SendChrome();
    }

    private void SendChrome() => Send(new
    {
        type = "chrome", resources = ExplorerTabs, preview = PreviewTabs, resourceTab, previewTab
    });

    private string[] PickFiles(string filter = "所有文件|*.*", bool multiple = true)
    {
        var dialog = new OpenFileDialog { Filter = filter, Multiselect = multiple, InitialDirectory = openDirectory };
        if (dialog.ShowDialog(window) != true) return [];
        openDirectory = Path.GetDirectoryName(dialog.FileName);
        return dialog.FileNames;
    }

    private string PickFolder(string title, bool output = false)
    {
        var dialog = new OpenFolderDialog { Title = title, InitialDirectory = output ? saveDirectory : openDirectory };
        if (dialog.ShowDialog(window) != true) return null;
        if (output) saveDirectory = dialog.FolderName;
        else openDirectory = dialog.FolderName;
        return dialog.FolderName;
    }

    private bool Confirm(string message) =>
        MessageBox.Show(window, message, "HarukaStudio", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;

    private static string PickDefaultCabMap(GameType gameType)
    {
        var maps = AssetsHelper.GetMaps();
        if (maps.Length == 0) return "";
        string prefix = gameType switch
        {
            GameType.GI => "GI",
            GameType.Planet => "Planet",
            _ => ""
        };
        static DateTime WriteTime(string name)
        {
            try { return File.GetLastWriteTimeUtc(Path.Combine(AssetsHelper.MapName, name + ".bin")); }
            catch { return DateTime.MinValue; }
        }
        if (!string.IsNullOrEmpty(prefix))
        {
            var preferred = maps
                .Where(m => m.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(WriteTime)
                .FirstOrDefault();
            if (!string.IsNullOrEmpty(preferred)) return preferred;
        }
        return maps.OrderByDescending(WriteTime).First();
    }

    private Task Load(string[] paths, List<AssetFilterDataItem> filter = null, bool interactive = true,
        bool? resolveDependencies = null, string cabMap = null) => paths.Length == 0 ? Task.CompletedTask :
        RunOperation(async () =>
        {
            bool previousShowErrors = showErrors;
            bool previousResolve = Studio.assetsManager.ResolveDependencies;
            if (!interactive) showErrors = false;
            try
            {
                if (paths is [var list] && Path.GetExtension(list).Equals(".txt", StringComparison.OrdinalIgnoreCase) && File.Exists(list))
                    paths = File.ReadAllLines(list).Where(path => !string.IsNullOrWhiteSpace(path)).ToArray();
                var manager = Studio.assetsManager;
                var files = await Task.Run(() => paths.SelectMany(path => Directory.Exists(path)
                    ? Directory.EnumerateFiles(path, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 })
                    : [path]).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
                var size = await Task.Run(() => files.Sum(path => File.Exists(path) ? new FileInfo(path).Length : 0));
                var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
                if (GlobalMemoryStatusEx(ref memory) && size * 8.5 > memory.AvailablePhysical)
                {
                    if (!interactive)
                        throw new InvalidOperationException("Selected files may exceed available physical memory. Load them in smaller batches.");
                    if (!Confirm("加载这些文件可能超过可用内存。要继续吗？")) return;
                }

                ClearWorkspace();
                manager.SpecifyUnityVersion = unityVersion;
                manager.Game = Studio.Game;
                manager.FilterData = new AssetFilterData { Items = filter ?? [] };
                bool effectiveResolve = resolveDependencies ?? (!string.IsNullOrWhiteSpace(cabMap) || previousResolve);
                manager.ResolveDependencies = effectiveResolve;

                if (!string.IsNullOrWhiteSpace(cabMap))
                {
                    var requested = cabMap.Trim();
                    bool loaded;
                    string loadedName;
                    if (File.Exists(requested))
                    {
                        var fullMapPath = Path.GetFullPath(requested);
                        loadedName = Path.GetFileNameWithoutExtension(fullMapPath);
                        loaded = (cabLoaded && AssetsHelper.CABMapCount > 0 &&
                                  string.Equals(AssetsHelper.CurrentCABMapName, loadedName, StringComparison.OrdinalIgnoreCase))
                            || await Task.Run(() => AssetsHelper.LoadCABMap(fullMapPath));
                    }
                    else
                    {
                        loadedName = requested.EndsWith(".bin", StringComparison.OrdinalIgnoreCase)
                            ? requested[..^4] : requested;
                        loaded = (cabLoaded && AssetsHelper.CABMapCount > 0 &&
                                  string.Equals(AssetsHelper.CurrentCABMapName, loadedName, StringComparison.OrdinalIgnoreCase))
                            || await Task.Run(() => AssetsHelper.LoadCABMapInternal(loadedName));
                    }
                    if (!loaded)
                    {
                        var avail = AssetsHelper.GetMaps();
                        throw new InvalidOperationException(avail.Length > 0
                            ? $"Failed to load CABMap '{cabMap}'. Available maps: {string.Join(", ", avail)}."
                            : $"Failed to load CABMap '{cabMap}'. No .bin CABMaps found under Maps/.");
                    }
                    cabLoaded = true;
                    cabName = loadedName;
                }
                else if (effectiveResolve && (!cabLoaded || AssetsHelper.CABMapCount == 0))
                {
                    var candidate = !string.IsNullOrWhiteSpace(cabName) ? cabName : PickDefaultCabMap(Studio.Game.Type);
                    if (!string.IsNullOrWhiteSpace(candidate))
                    {
                        cabLoaded = await Task.Run(() => AssetsHelper.LoadCABMapInternal(candidate));
                        if (cabLoaded) cabName = candidate;
                    }
                }
                else if (!string.IsNullOrWhiteSpace(cabName) && !cabLoaded)
                {
                    cabLoaded = await Task.Run(() => AssetsHelper.LoadCABMapInternal(cabName));
                }
                SetStatus("正在加载资源…");
                var result = await Task.Run(() =>
                {
                    var inputs = files.ToLookup(path => Studio.Game.Type.IsGI() && filter == null && IsRawBinFile(path));
                    var unityFiles = inputs[false].ToArray();
                    if (unityFiles.Length > 0) manager.LoadFiles(unityFiles);
                    var (name, roots) = manager.assetsFileList.Count > 0 && !manager.tokenSource.IsCancellationRequested
                        ? Studio.BuildAssetData() : ("", new List<SceneNode>());
                    var rawReports = ReadRawBinData(inputs[true].ToArray());
                    var definitions = Studio.BuildClassStructure().SelectMany(version => version.Value.Values
                        .Select(item => (item, version.Key))).ToList();
                    return (Name: name, Roots: roots, Classes: definitions, RawReports: rawReports);
                });
                if (manager.tokenSource.IsCancellationRequested)
                {
                    ClearWorkspace();
                    SetStatus("已取消加载。");
                    return;
                }
                sceneRoots = result.Roots;
                classes = result.Classes;
                rawBinReports = result.RawReports;
                Studio.exportableAssets.AddRange(rawBinReports.Keys);
                if (manager.assetsFileList.FirstOrDefault() is { } first)
                    window.Title = $"HarukaStudio {Program.DisplayVersion} - " +
                        $"{(string.IsNullOrEmpty(result.Name) ? UiText.GameVersion(Studio.Game.Type) : result.Name)} - {first.unityVersion} - {first.m_TargetPlatform}";
                if (rawBinReports.Count > 0)
                {
                    resourceTab = 1;
                    if (manager.assetsFileList.Count == 0) window.Title = $"HarukaStudio {Program.DisplayVersion} - 原始 BinData";
                    SendChrome();
                }
                FilterAssets();
                RebuildScene();
                SendTreeState("classes");
                SetStatus(rawBinReports.Count > 0
                    ? $"已加载 {manager.assetsFileList.Count:N0} 个 Unity 文件和 {rawBinReports.Count:N0} 份原始 BinData，识别 {rawBinReports.Values.Count(report => report.Recognized):N0} 份。"
                    : manager.assetsFileList.Count == 0 ? "没有可加载的 Unity 文件。" :
                    $"已加载 {manager.assetsFileList.Count:N0} 个文件，共 {Studio.exportableAssets.Count:N0} 项可导出资源。");
            }
            finally
            {
                showErrors = previousShowErrors;
                if (resolveDependencies.HasValue || !string.IsNullOrWhiteSpace(cabMap))
                    Studio.assetsManager.ResolveDependencies = previousResolve;
            }
        });

    private void ClearWorkspace()
    {
        bool hadLoaded = Studio.assetsManager.assetsFileList.Count > 0 || Studio.exportableAssets.Count > 0 || rawBinReports.Count > 0;
        window.Title = $"HarukaStudio {Program.DisplayVersion}";
        currentAsset = null;
        sceneSelection = null;
        classSelection = -1;
        sortColumn = -1;
        reverseSort = false;
        sceneRoots = [];
        sceneMatches = default;
        sceneSearch = assetSearch = "";
        classes = [];
        selectedAssets.Clear();
        filterTypes.Clear();
        allTypes = true;
        Studio.exportableAssets = [];
        rawBinReports.Clear();
        visibleAssets = [];
        Studio.assetsManager.Clear();
        Studio.assemblyLoader.Clear();
        ResetPreview();
        RefreshAssets();
        RebuildScene();
        classRevision++;
        SendTreeState("classes");
        if (hadLoaded)
        {
            System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        }
    }

    private void RefreshAssets()
    {
        assetRevision++;
        selectionAnchor = -1;
        selectedAssets.Clear();
        contextAsset = null;
        contextCell = "";
        if (currentAsset != null)
        {
            currentAsset = null;
            ResetPreview();
        }
        SendAssetState();
        SendInspector();
        SendMenus();
    }

    private void SendAssetState(int reveal = -1) => Send(new
    {
        type = "assetList", revision = assetRevision, count = visibleAssets.Count, reveal,
        columns = AssetColumns.Select(x => new { name = x.Name, width = x.Width }),
        search = assetSearch, sort = sortColumn, reverse = reverseSort
    }, "assets");

    private void FilterAssets()
    {
        Regex regex = null;
        try
        {
            if (!string.IsNullOrEmpty(assetSearch)) regex = new Regex(assetSearch, RegexOptions.IgnoreCase, RegexTimeout);
            visibleAssets = Studio.exportableAssets.Where(asset =>
                (allTypes || filterTypes.Contains(asset.Type)) &&
                (!Settings.Default.modelsOnly || asset.Type switch
                {
                    ClassIDType.GameObject => asset.Asset is GameObject obj && obj.HasModel(),
                    ClassIDType.Animator => asset.Asset is Animator animator && animator.m_GameObject.TryGetKept<GameObject>(out var obj) && obj.HasModel(),
                    _ => true
                }) &&
                (regex == null || regex.IsMatch(asset.Text) || regex.IsMatch(asset.Container) || regex.IsMatch(asset.m_PathID.ToString()))
            ).ToList();
        }
        catch (ArgumentException ex) { SetStatus("搜索表达式无效。" + ex.Message); return; }
        catch (RegexMatchTimeoutException) { SetStatus("执行搜索表达式超时。"); return; }
        SortAssets();
        RefreshAssets();
    }

    private void SortAssets()
    {
        if (sortColumn < 0) return;
        visibleAssets.Sort((a, b) =>
        {
            if (reverseSort) (a, b) = (b, a);
            return sortColumn switch
            {
                0 => string.Compare(a.Text, b.Text, StringComparison.CurrentCulture),
                1 => string.Compare(a.Container, b.Container, StringComparison.CurrentCulture),
                2 => string.Compare(a.TypeString, b.TypeString, StringComparison.CurrentCulture),
                3 => a.m_PathID.CompareTo(b.m_PathID),
                4 => a.FullSize.CompareTo(b.FullSize),
                _ => string.Compare(a.Hash, b.Hash, StringComparison.CurrentCulture)
            };
        });
    }

    private void HandleAssets(string type, JsonElement message)
    {
        if (type == "assetReady") { SendAssetState(); return; }
        if (message.Int("revision") != assetRevision || (busy && type != "assetRows")) return;
        int count = visibleAssets.Count;
        int index = message.Int("index");
        int column = message.Int("column");
        switch (type)
        {
            case "assetRows":
                int start = Math.Clamp(message.Int("start", 0), 0, count);
                int length = Math.Clamp(message.Int("length", 0), 0, Math.Min(count - start, 512));
                Send(new { type, revision = assetRevision, start, rows = Enumerable.Range(start, length).Select(i =>
                    new { cells = visibleAssets[i].Cells(), typeLabel = UiText.AssetTypeLabel(visibleAssets[i].Type), selected = selectedAssets.Contains(i) }) }, "assets");
                break;
            case "assetQuery":
                assetSearch = message.Text("text");
                break;
            case "assetSearch":
                FilterAssets();
                break;
            case "assetSort" when column >= 0 && column < AssetColumns.Length:
                reverseSort = sortColumn == column && !reverseSort;
                sortColumn = column;
                SortAssets();
                RefreshAssets();
                break;
            case "assetSelect" when index >= 0 && index < count:
                SelectAsset(index, message.Flag("extend"), message.Flag("toggle"));
                break;
            case "assetContext" when index >= 0 && index < count && column >= 0 && column < AssetColumns.Length:
                if (!selectedAssets.Contains(index)) SelectAsset(index, false, false);
                contextAsset = visibleAssets[index];
                contextCell = contextAsset.Cells()[column];
                ShowContext(message, Action("copyCell", "复制文本"), Action("exportSelectedAssetsMenuItem", "导出选中的资源"),
                    Action("goToScene", "在场景层级中定位", contextAsset.TreeNode != null), Action("openSource", "显示源文件"),
                    Action("exportAnimatorClips", "导出动画器及选中的动画剪辑", Selection().Any(x => x.Type == ClassIDType.Animator)));
                break;
            case "assetPreviewKey":
                HandlePreviewKey(message.Int("key"));
                break;
        }
    }

    private void SelectAsset(int index, bool extend, bool toggle)
    {
        SelectRow(selectedAssets, ref selectionAnchor, index, extend, toggle);
        SendInspector();
        SendMenus();
        currentAsset = selectedAssets.Contains(index) ? visibleAssets[index] :
            selectedAssets.Count == 0 ? null : visibleAssets[selectedAssets.Min()];
        RefreshPreview();
    }

    private static void SelectRow(HashSet<int> selection, ref int anchor, int index, bool extend, bool toggle)
    {
        if (!extend || anchor < 0) anchor = index;
        if (!toggle) selection.Clear();
        if (extend) selection.UnionWith(Enumerable.Range(Math.Min(anchor, index), Math.Abs(anchor - index) + 1));
        else if (!selection.Add(index)) selection.Remove(index);
    }

    private List<AssetItem> Selection() => selectedAssets.Order().Select(i => visibleAssets[i]).ToList();

    private void ShowContext(JsonElement request, params Menu[] items)
    {
        var x = request.Field("x");
        var y = request.Field("y");
        Send(new { type = "context", x = x.ValueKind == JsonValueKind.Number ? x.GetDouble() : 0,
            y = y.ValueKind == JsonValueKind.Number ? y.GetDouble() : 0, items });
    }

    private void RebuildScene(bool reveal = false)
    {
        sceneRows.Clear();
        AppendScene(sceneRoots, 0);
        PublishScene(reveal);
    }

    private void PublishScene(bool reveal)
    {
        sceneRevision++;
        SendTreeState("scene", reveal ? sceneRows.FindIndex(x => x.Node == sceneSelection) : -1);
    }

    private void AppendScene(IEnumerable<SceneNode> nodes, int depth)
    {
        foreach (var node in nodes)
        {
            sceneRows.Add((node, depth));
            if (node.Expanded) AppendScene(node.Nodes, depth + 1);
        }
    }

    private void SendTreeState(string view, int reveal = -1) => Send(new
    {
        type = "treeState", revision = view == "scene" ? sceneRevision : classRevision,
        count = view == "scene" ? sceneRows.Count : classes.Count, reveal, query = sceneSearch,
        placeholder = "搜索场景层级（Ctrl 勾选，Shift 匹配全部，Alt 选父节点）"
    }, view);

    private void HandleTree(string view, string type, JsonElement message)
    {
        bool scene = view == "scene";
        int revision = scene ? sceneRevision : classRevision;
        int count = scene ? sceneRows.Count : classes.Count;
        if (type == "treeReady") { SendTreeState(view); return; }
        if (message.Int("revision") != revision || (busy && type != "treeRows")) return;
        if (type == "treeRows")
        {
            int start = Math.Clamp(message.Int("start", 0), 0, count);
            int length = Math.Clamp(message.Int("length", 0), 0, Math.Min(512, count - start));
            Send(new { type, revision, start, rows = Enumerable.Range(start, length).Select(i => TreeRow(scene, i)) }, view);
            return;
        }
        if (type == "treePreviewKey") { HandlePreviewKey(message.Int("key")); return; }
        if (scene && type == "treeSearch")
        {
            SearchScene(message.Text("query"), message.Flag("control"), message.Flag("shift"), message.Flag("alt"));
            SendInspector();
            return;
        }
        int index = message.Int("index");
        if (index < 0 || index >= count) return;
        if (scene)
        {
            var node = sceneRows[index].Node;
            sceneSelection = type == "treeParent" && node.Parent != null ? node.Parent : node;
            if (type == "treeExpand") { node.Expanded = !node.Expanded; RebuildScene(true); }
            else
            {
                if (type == "treeCheck") CheckNode(node, !node.Checked);
                SendTreeState(view, sceneRows.FindIndex(x => x.Node == sceneSelection));
            }
        }
        else if (type == "treeSelect")
        {
            classSelection = index;
            currentAsset = null;
            RefreshPreview(classes[index].Item.ToString());
            SendTreeState(view, index);
        }
        SendInspector();
    }

    private object TreeRow(bool scene, int index)
    {
        if (scene)
        {
            var (node, depth) = sceneRows[index];
            return new { text = node.Text, depth, branch = node.Nodes.Count > 0, expanded = node.Expanded,
                @checked = node.Checked, selected = node == sceneSelection, model = node is GameObjectTreeNode model && model.gameObject.HasModel() };
        }
        var (item, version) = classes[index];
        return new { text = item.Text, classId = item.ClassId, version, selected = classSelection == index };
    }

    private static void CheckNode(SceneNode node, bool selected)
    {
        node.Checked = selected;
        foreach (var child in node.Nodes) CheckNode(child, selected);
    }

    private void SearchScene(string query, bool check, bool all, bool parents)
    {
        try
        {
            if (sceneMatches.Roots != sceneRoots || sceneMatches.Query != query)
            {
                var filter = new Regex(query, RegexOptions.IgnoreCase, RegexTimeout);
                var found = new List<SceneNode>();
                var pending = new Stack<SceneNode>();
                for (int i = sceneRoots.Count - 1; i >= 0; i--) pending.Push(sceneRoots[i]);
                while (pending.TryPop(out var node))
                {
                    if (filter.IsMatch(node.Text)) found.Add(node);
                    for (int i = node.Nodes.Count - 1; i >= 0; i--) pending.Push(node.Nodes[i]);
                }
                sceneMatches = (sceneRoots, query, found);
            }
            var matches = sceneMatches.Nodes;
            if (matches.Count == 0) { SetStatus("找不到匹配的场景节点。"); return; }
            int match = sceneSearch == query ? (matches.IndexOf(sceneSelection) + 1) % matches.Count : 0;
            sceneSearch = query;
            sceneSelection = matches[match];
            bool expanded = false;
            foreach (var node in all ? matches : [sceneSelection])
            {
                if (check) CheckNode(parents ? node.Parent ?? node : node, true);
                for (var parent = node.Parent; parent != null; parent = parent.Parent)
                {
                    if (parent.Expanded) continue;
                    parent.Expanded = true;
                    expanded = true;
                }
            }
            if (expanded) RebuildScene(true);
            else PublishScene(true);
        }
        catch (ArgumentException ex) { SetStatus("搜索表达式无效。" + ex.Message); }
        catch (RegexMatchTimeoutException) { SetStatus("执行搜索表达式超时。"); }
    }

    private void SendInspector()
    {
        var data = new Dictionary<string, string>();
        var source = new Dictionary<string, string>();
        SerializedFile file = null;
        string title = "";
        if (resourceTab == 1 && selectedAssets.Count > 1)
        {
            title = $"已选中 {selectedAssets.Count:N0} 项资源";
            data["选中数量"] = selectedAssets.Count.ToString("N0");
        }
        else if (resourceTab == 1 && selectedAssets.Count == 1)
        {
            var item = visibleAssets[selectedAssets.Min()];
            title = data["名称"] = item.Text;
            data["类型"] = UiText.AssetTypeLabel(item.Type);
            data["路径 ID"] = item.RawSourcePath == null ? item.m_PathID.ToString() : "原始负载无 Unity 路径 ID";
            data["大小"] = $"{item.FullSize:N0} 字节";
            if (!string.IsNullOrEmpty(item.Container)) source["容器路径"] = item.Container;
            if (!string.IsNullOrEmpty(item.Hash)) source["资源哈希"] = item.Hash;
            if (item.RawSourcePath != null) source["原始文件"] = item.RawSourcePath;
            file = item.SourceFile;
        }
        else if (resourceTab == 0 && sceneSelection is { } node)
        {
            title = data["名称"] = node.Text;
            data["子节点数"] = node.Nodes.Count.ToString();
            data["勾选状态"] = node.Checked ? "已勾选" : "未勾选";
            if (node.Parent != null) data["父节点"] = node.Parent.Text;
            if (node is GameObjectTreeNode model)
            {
                var obj = model.gameObject;
                data["类型"] = UiText.AssetTypeLabel(obj.type);
                data["路径 ID"] = obj.m_PathID.ToString();
                data["组件数"] = (obj.m_Components?.Count ?? 0).ToString();
                file = obj.assetsFile;
            }
        }
        else if (resourceTab == 2 && classSelection >= 0)
        {
            var (item, version) = classes[classSelection];
            title = data["名称"] = item.Text;
            data["类型 ID"] = item.ClassId;
            source["Unity 版本"] = version;
        }
        if (file != null)
        {
            if (!string.IsNullOrEmpty(file.fileName)) source["文件"] = file.fileName;
            if (!string.IsNullOrEmpty(file.unityVersion)) source["Unity 版本"] = file.unityVersion;
            source["目标平台"] = file.m_TargetPlatform.ToString();
        }
        Send(new { type = "properties", title, data, source }, "properties");
    }
}

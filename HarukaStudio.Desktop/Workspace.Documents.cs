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
    private static readonly string[] ExplorerTabs = ["Scene Hierarchy", "Asset List", "Asset Classes"];
    private static readonly string[] PreviewTabs = ["Preview", "Dump"];
    private static readonly (string Name, int Width)[] AssetColumns =
        [("Name", 210), ("Container", 240), ("Type", 100), ("PathID", 140), ("Size", 85), ("SHA256 Hash", 260)];
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);
    private readonly HashSet<int> selectedAssets = [];
    private readonly HashSet<ClassIDType> filterTypes = [];
    private List<SceneNode> sceneRoots = [];
    private List<AssetItem> visibleAssets = [];
    private readonly List<(SceneNode Node, int Depth)> sceneRows = [];
    private List<(TypeTreeItem Item, string Version)> classes = [];
    private int previewTab, resourceTab, assetRevision, sceneRevision, classRevision;
    private int selectionAnchor = -1, classSelection = -1, sortColumn = -1;
    private bool reverseSort, allTypes = true, showErrors = true, includeClips, mergeModels;
    private SceneNode sceneSelection;
    private AssetItem currentAsset;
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
        Studio.Game = GameManager.GetGame(GameType.GI);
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

    private string[] PickFiles(string filter = "All files|*.*", bool multiple = true)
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

    private Task Load(string[] paths, List<AssetFilterDataItem> filter = null) => paths.Length == 0 ? Task.CompletedTask :
        RunOperation(async () =>
        {
            if (paths is [var list] && Path.GetExtension(list).Equals(".txt", StringComparison.OrdinalIgnoreCase) && File.Exists(list))
                paths = File.ReadAllLines(list).Where(path => !string.IsNullOrWhiteSpace(path)).ToArray();
            var manager = Studio.assetsManager;
            var size = await Task.Run(() => paths.Sum(path => Directory.Exists(path)
                ? Directory.EnumerateFiles(path, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
                    .Sum(file => new FileInfo(file).Length)
                : File.Exists(path) ? new FileInfo(path).Length : 0));
            var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
            if (GlobalMemoryStatusEx(ref memory) && size * 8.5 > memory.AvailablePhysical &&
                !Confirm("Loading these files may use more than the available memory. Continue?")) return;

            ClearWorkspace();
            manager.SpecifyUnityVersion = unityVersion;
            manager.Game = Studio.Game;
            manager.FilterData = new AssetFilterData { Items = filter ?? [] };
            if (!string.IsNullOrWhiteSpace(cabName) && !cabLoaded)
                cabLoaded = await Task.Run(() => AssetsHelper.LoadCABMapInternal(cabName));
            SetStatus("Loading assets…");
            var result = await Task.Run(() =>
            {
                if (paths.Length == 1 && Directory.Exists(paths[0])) manager.LoadFolder(paths[0]);
                else manager.LoadFiles(paths);
                if (manager.assetsFileList.Count == 0 || manager.tokenSource.IsCancellationRequested)
                    return (Name: "", Roots: new List<SceneNode>(), Classes: new List<(TypeTreeItem, string)>());
                var (name, roots) = Studio.BuildAssetData();
                var definitions = Studio.BuildClassStructure().SelectMany(version => version.Value.Values
                    .Select(item => (item, version.Key))).ToList();
                return (Name: name, Roots: roots, Classes: definitions);
            });
            if (manager.tokenSource.IsCancellationRequested)
            {
                ClearWorkspace();
                SetStatus("Loading cancelled.");
                return;
            }
            sceneRoots = result.Roots;
            classes = result.Classes;
            if (manager.assetsFileList.FirstOrDefault() is { } first)
                window.Title = $"HarukaStudio v{typeof(Workspace).Assembly.GetName().Version.ToString(3)} - " +
                    $"{(string.IsNullOrEmpty(result.Name) ? Studio.Game.Name : result.Name)} - {first.unityVersion} - {first.m_TargetPlatform}";
            FilterAssets();
            RebuildScene();
            SendTreeState("classes");
            SetStatus(manager.assetsFileList.Count == 0 ? "No Unity file can be loaded." :
                $"Finished loading {manager.assetsFileList.Count:N0} files with {Studio.exportableAssets.Count:N0} exportable assets.");
        });

    private void ClearWorkspace()
    {
        currentAsset = null;
        sceneSelection = null;
        classSelection = -1;
        sortColumn = -1;
        reverseSort = false;
        sceneRoots = [];
        sceneSearch = assetSearch = "";
        classes = [];
        selectedAssets.Clear();
        filterTypes.Clear();
        allTypes = true;
        Studio.exportableAssets = [];
        visibleAssets = [];
        Studio.assetsManager.Clear();
        Studio.assemblyLoader.Clear();
        ResetPreview();
        RefreshAssets();
        RebuildScene();
        classRevision++;
        SendTreeState("classes");
    }

    private void RefreshAssets()
    {
        assetRevision++;
        selectionAnchor = -1;
        selectedAssets.Clear();
        SendAssetState();
        SendInspector();
    }

    private void SendAssetState() => Send(new
    {
        type = "assetList", revision = assetRevision, count = visibleAssets.Count,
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
                (!Settings.Default.modelsOnly || asset.Asset switch
                {
                    GameObject obj => obj.HasModel(),
                    Animator animator => animator.m_GameObject.TryGet(out var obj) && obj.HasModel(),
                    _ => true
                }) &&
                (regex == null || regex.IsMatch(asset.Text) || regex.IsMatch(asset.Container) || regex.IsMatch(asset.m_PathID.ToString()))
            ).ToList();
        }
        catch (ArgumentException ex) { SetStatus("Invalid search expression. " + ex.Message); return; }
        catch (RegexMatchTimeoutException) { SetStatus("The search expression took too long."); return; }
        SortAssets();
        RefreshAssets();
    }

    private void SortAssets()
    {
        if (sortColumn < 0) return;
        IComparable Value(AssetItem item) => sortColumn switch
        {
            0 => item.Text, 1 => item.Container, 2 => item.TypeString,
            3 => item.m_PathID, 4 => item.FullSize, _ => item.Hash
        };
        visibleAssets.Sort((a, b) => Comparer<IComparable>.Default.Compare(
            Value(reverseSort ? b : a), Value(reverseSort ? a : b)));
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
                    new { cells = visibleAssets[i].Cells(), selected = selectedAssets.Contains(i) }) }, "assets");
                break;
            case "assetQuery":
                assetSearch = message.Text("text");
                break;
            case "assetSearch":
                FilterAssets();
                SendMenus();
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
                contextCell = visibleAssets[index].Cells()[column];
                ShowContext(message, Action("copyCell", "Copy text"), Action("exportSelectedAssetsMenuItem", "Export selected assets"),
                    Action("goToScene", "Go to scene hierarchy", currentAsset?.TreeNode != null), Action("openSource", "Show original file"),
                    Action("exportAnimatorClips", "Export Animator with selected AnimationClips", Selection().Any(x => x.Type == ClassIDType.Animator)));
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
        placeholder = "Search (Ctrl to check, Shift for all, Alt for parent nodes)"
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
            var filter = new Regex(query, RegexOptions.IgnoreCase, RegexTimeout);
            IEnumerable<SceneNode> Descendants(IEnumerable<SceneNode> nodes) =>
                nodes.SelectMany(node => Descendants(node.Nodes).Prepend(node));
            var matches = Descendants(sceneRoots).Where(node => filter.IsMatch(node.Text)).ToList();
            if (matches.Count == 0) { SetStatus("No matching scene node."); return; }
            int match = sceneSearch == query ? (matches.IndexOf(sceneSelection) + 1) % matches.Count : 0;
            sceneSearch = query;
            sceneSelection = matches[match];
            foreach (var node in all ? matches : [sceneSelection])
            {
                if (check) CheckNode(parents ? node.Parent ?? node : node, true);
                for (var parent = node.Parent; parent != null; parent = parent.Parent) parent.Expanded = true;
            }
            RebuildScene(true);
        }
        catch (ArgumentException ex) { SetStatus("Invalid search expression. " + ex.Message); }
        catch (RegexMatchTimeoutException) { SetStatus("The search expression took too long."); }
    }

    private void SendInspector()
    {
        var data = new Dictionary<string, string>();
        var source = new Dictionary<string, string>();
        SerializedFile file = null;
        string title = "";
        if (resourceTab == 1 && selectedAssets.Count > 1)
        {
            title = $"{selectedAssets.Count:N0} assets selected";
            data["Selection count"] = selectedAssets.Count.ToString("N0");
        }
        else if (resourceTab == 1 && selectedAssets.Count == 1)
        {
            var item = visibleAssets[selectedAssets.Min()];
            title = data["Name"] = item.Text;
            data["Class"] = item.TypeString;
            data["Path ID"] = item.m_PathID.ToString();
            data["Size"] = $"{item.FullSize:N0} bytes";
            if (!string.IsNullOrEmpty(item.Container)) source["Container"] = item.Container;
            if (!string.IsNullOrEmpty(item.Hash)) source["Hash"] = item.Hash;
            file = item.SourceFile;
        }
        else if (resourceTab == 0 && sceneSelection is { } node)
        {
            title = data["Name"] = node.Text;
            data["Children"] = node.Nodes.Count.ToString();
            data["Checked"] = node.Checked ? "Yes" : "No";
            if (node.Parent != null) data["Parent"] = node.Parent.Text;
            if (node is GameObjectTreeNode model)
            {
                var obj = model.gameObject;
                data["Class"] = obj.type.ToString();
                data["Path ID"] = obj.m_PathID.ToString();
                data["Components"] = (obj.m_Components?.Count ?? 0).ToString();
                file = obj.assetsFile;
            }
        }
        else if (resourceTab == 2 && classSelection >= 0)
        {
            var (item, version) = classes[classSelection];
            title = data["Name"] = item.Text;
            data["Class ID"] = item.ClassId;
            source["Unity version"] = version;
        }
        if (file != null)
        {
            if (!string.IsNullOrEmpty(file.fileName)) source["File"] = file.fileName;
            if (!string.IsNullOrEmpty(file.unityVersion)) source["Unity version"] = file.unityVersion;
            source["Platform"] = file.m_TargetPlatform.ToString();
        }
        Send(new { type = "properties", title, data, source }, "properties");
    }
}

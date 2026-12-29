using System.ComponentModel;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Windows;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Settings = HarukaStudio.Desktop.Properties.Settings;
using static HarukaStudio.AssetsManager;

namespace HarukaStudio.Desktop;

internal sealed partial class Workspace
{
    private DesktopMcpServer mcp;
    private string mcpExportRoot;
    private readonly string windowId = RandomNumberGenerator.GetHexString(12);

    internal static string DefaultMcpExportRoot
    {
        get
        {
            var baseDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory));
            var processPath = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(processPath) &&
                !Path.GetFileNameWithoutExtension(processPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            {
                var processDir = Path.GetDirectoryName(Path.GetFullPath(processPath));
                if (!string.IsNullOrEmpty(processDir))
                    return Path.Combine(processDir, "MCPExport");
            }
            if (Path.GetFileName(baseDir).Equals("bin", StringComparison.OrdinalIgnoreCase) &&
                Path.GetDirectoryName(baseDir) is { } parent &&
                File.Exists(Path.Combine(parent, "HarukaStudio.exe")))
                return Path.Combine(parent, "MCPExport");
            return Path.Combine(baseDir, "MCPExport");
        }
    }

    private void StopMcp()
    {
        mcp?.Dispose();
        mcp = null;
        mcpExportRoot = null;
    }

    private void StartMcp(bool startup = false)
    {
        if (mcp != null) return;
        var settings = Settings.Default;
        if (settings.mcpToken is not { Length: 64 } || !settings.mcpToken.All(char.IsAsciiHexDigit))
        {
            settings.mcpToken = RandomNumberGenerator.GetHexString(64);
            settings.Save();
        }
        try
        {
            mcpExportRoot = DefaultMcpExportRoot;
            mcp = new DesktopMcpServer(settings.mcpToken, CreateMcpTools());
            if (!startup)
                SetStatus($"MCP 已开启 · {DesktopMcpServer.Url} · 导出目录：{mcpExportRoot}");
        }
        catch (HttpListenerException ex)
        {
            mcpExportRoot = null;
            if (startup)
                Logger.Warning($"Startup MCP server skipped (port may be in use by another window): {ex.Message}");
            else
                SetStatus($"无法启动 MCP，请检查其他窗口是否已启用或端口被占用。{ex.Message}");
        }
    }

    internal McpServerTool[] CreateMcpTools() =>
    [
        McpServerTool.Create(GetWorkspace),
        McpServerTool.Create(LoadFilesMcp),
        McpServerTool.Create(ClearWorkspaceMcp),
        McpServerTool.Create(SearchAssets),
        McpServerTool.Create(GetAssetStats),
        McpServerTool.Create(SetAssetFilter),
        McpServerTool.Create(SelectDesktopAsset),
        McpServerTool.Create(SelectDesktopAssets),
        McpServerTool.Create(GetAssetDetail),
        McpServerTool.Create(ReadAssetContent),
        McpServerTool.Create(GetAssetPreviewImage),
        McpServerTool.Create(ExportDesktopAsset),
        McpServerTool.Create(ExportDesktopAssets),
        McpServerTool.Create(GetSceneHierarchy),
        McpServerTool.Create(SelectSceneNode),
        McpServerTool.Create(ExportSceneModels),
        McpServerTool.Create(ExportVfxMcp),
        McpServerTool.Create(SearchTypeTrees),
        McpServerTool.Create(InspectBinData),
        McpServerTool.Create(QueryGenshinData),
        McpServerTool.Create(LookupTextMap),
        McpServerTool.Create(GetAssetMapStatus),
        McpServerTool.Create(SearchAssetMap)
    ];

    private void HandleMcpMenu(string id)
    {
        var settings = Settings.Default;
        if (id == "mcpToggle")
        {
            if (mcp != null)
            {
                StopMcp();
                SetStatus("已关闭本窗口的 MCP 服务。");
                return;
            }
            StartMcp(startup: false);
            return;
        }
        if (id == "mcpOpenExport")
        {
            var dir = mcpExportRoot ?? DefaultMcpExportRoot;
            Directory.CreateDirectory(dir);
            Studio.OpenFolderInExplorer(dir);
            return;
        }
        if (mcp == null) return;
        Clipboard.SetText(id switch
        {
            "mcpUrl" => DesktopMcpServer.Url,
            "mcpToken" => settings.mcpToken,
            _ => $"[mcp_servers.haruka]\r\nurl = \"{DesktopMcpServer.Url}\"\r\n" +
                 $"http_headers = {{ Authorization = \"Bearer {settings.mcpToken}\" }}\r\n"
        });
        SetStatus(id == "mcpUrl" ? "已复制 MCP 连接地址。" : id == "mcpToken" ? "已复制访问令牌，请勿分享。" :
            @"已复制 Codex 配置，请粘贴到 %USERPROFILE%\.codex\config.toml。配置含访问令牌，请勿分享。");
    }

    // Read the current list and check its revision on the same dispatcher turn as the action.
    private Task<T> OnDesktop<T>(Func<T> action, CancellationToken token, bool allowDialog = false) => window.Dispatcher.InvokeAsync(() =>
    {
        token.ThrowIfCancellationRequested();
        if (disposed || mcp == null) throw new McpException("Desktop MCP is closed.");
        if (busy || (!allowDialog && activeDialog != ""))
            throw new McpException("Desktop is busy or a dialog is open. Retry when the workspace is ready.");
        return action();
    }).Task;

    [McpServerTool(Name = "get_workspace", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Read the connected HarukaGIStudio window, active game, list filter, export directory, dependency resolution / CABMap status, scene/TypeTree/TextMap/AssetMap status, and selected asset rows (first 25).")]
    private Task<DesktopState> GetWorkspace(CancellationToken token) => OnDesktop(() =>
        new DesktopState(
            window.Title,
            Studio.Game.Name,
            Studio.exportableAssets.Count,
            visibleAssets.Count,
            assetSearch,
            selectedAssets.Count,
            selectedAssets.Order().Take(25).Select(DescribeRow).ToArray(),
            mcpExportRoot != null,
            mcpExportRoot,
            activeDialog,
            resourceTab >= 0 && resourceTab < ExplorerTabs.Length ? ExplorerTabs[resourceTab] : "",
            previewTab >= 0 && previewTab < PreviewTabs.Length ? PreviewTabs[previewTab] : "",
            sceneRoots.Count,
            classes.Count,
            textMap != null,
            textMap?.Count ?? 0,
            mainMap != null,
            otherMap != null,
            allTypes,
            allTypes ? [] : filterTypes.Select(t => t.ToString()).Order().ToArray(),
            Studio.assetsManager.ResolveDependencies,
            AssetsHelper.CABMapCount > 0,
            AssetsHelper.CurrentCABMapName,
            AssetsHelper.GetMaps()),
        token, allowDialog: true);

    [McpServerTool(Name = "load_files", Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Load local files or directories into the desktop workspace, replacing currently loaded assets. Pass source, pathId, type, archiveEntry and offset from search_asset_map as filters to load matching assets. Omitting offset matches all blocks in the source. Set resolveDependencies=true to resolve cross-file dependencies via CABMap for this load. Optionally specify cabMap by name under Maps/ or by full .bin path.")]
    private Task<DesktopLoadResult> LoadFilesMcp(string[] paths, CancellationToken token,
        LoadAssetFilter[] filters = null, bool? resolveDependencies = null, string cabMap = null) => OnDesktop(async () =>
    {
        if (activeDialog != "" && activeDialog != "map")
            throw new McpException("A desktop dialog is open. Close it before loading files.");
        if (paths == null || paths.Length == 0)
            throw new McpException("Provide at least one file or directory path.");
        if (paths.Length > 200)
            throw new McpException("Provide at most 200 paths per load_files call.");

        var resolvedPaths = new List<string>(paths.Length);
        foreach (var raw in paths)
        {
            if (string.IsNullOrWhiteSpace(raw))
                throw new McpException("Empty path is not allowed.");
            string full;
            try { full = Path.GetFullPath(raw.Trim()); }
            catch (Exception ex) { throw new McpException($"Invalid path '{raw}': {ex.Message}"); }
            if (!ImportHelper.AssetFileExists(full) && !Directory.Exists(full))
                throw new McpException($"Path does not exist: {full}");
            resolvedPaths.Add(full);
        }

        List<AssetFilterDataItem> filterItems = null;
        if (filters is { Length: > 0 })
        {
            filterItems = new List<AssetFilterDataItem>(filters.Length);
            foreach (var f in filters)
            {
                if (f == null || string.IsNullOrWhiteSpace(f.Source))
                    throw new McpException("Each filter entry must specify a source path.");
                if (f.Offset < -1) throw new McpException("Use a nonnegative block offset or omit it to match any block.");
                if (string.IsNullOrWhiteSpace(f.Type) || !Enum.TryParse<ClassIDType>(f.Type.Trim(), true, out var parsedType) ||
                    !Enum.IsDefined(parsedType))
                    throw new McpException($"Invalid or missing Unity asset type in filter: '{f.Type}'.");
                filterItems.Add(new AssetFilterDataItem
                {
                    Source = ImportHelper.GetLogicalPath(Path.GetFullPath(f.Source.Trim())),
                    PathID = f.PathId,
                    Offset = f.Offset,
                    Type = parsedType,
                    ArchiveEntry = string.IsNullOrWhiteSpace(f.ArchiveEntry) ? null : f.ArchiveEntry
                });
            }
        }

        if (activeDialog == "map") CloseDialog();

        bool effectiveResolve = resolveDependencies ?? (!string.IsNullOrWhiteSpace(cabMap) || Studio.assetsManager.ResolveDependencies);
        try
        {
            await Load(resolvedPaths.ToArray(), filterItems, interactive: false, resolveDependencies: resolveDependencies, cabMap: cabMap);
        }
        catch (InvalidOperationException ex)
        {
            throw new McpException(ex.Message);
        }

        return new DesktopLoadResult(
            window.Title,
            Studio.Game.Name,
            Studio.assetsManager.assetsFileList.Count,
            Studio.exportableAssets.Count,
            visibleAssets.Count,
            rawBinReports.Count,
            sceneRoots.Count,
            classes.Count,
            status,
            effectiveResolve,
            AssetsHelper.CABMapCount > 0,
            AssetsHelper.CurrentCABMapName);
    }, token, allowDialog: true).Unwrap();

    [McpServerTool(Name = "clear_workspace", Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Clear currently loaded assets, scene hierarchy, preview, and TypeTrees from the desktop workspace to free memory. Keeps the active game format, loaded TextMap, and loaded AssetMaps unless clearMaps=true.")]
    private Task<DesktopClearResult> ClearWorkspaceMcp(CancellationToken token, bool clearMaps = false) => OnDesktop(() =>
    {
        if (activeDialog != "" && activeDialog != "map")
            throw new McpException("A desktop dialog is open. Close it before clearing the workspace.");
        ClearWorkspace();
        if (clearMaps)
        {
            ClearMapBrowser();
            AssetsHelper.Clear();
        }
        SetStatus(clearMaps ? "已清空工作台与映射。" : "已清空工作台。");
        return new DesktopClearResult(true, clearMaps, Studio.exportableAssets.Count, visibleAssets.Count,
            sceneRoots.Count, mainMap != null, textMap != null);
    }, token, allowDialog: true);

    [McpServerTool(Name = "search_assets", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Search the desktop's current filtered asset list without changing it. Query matches name, container or PathID. Type is an exact Unity class. Limit 1-100.")]
    private Task<DesktopPage> SearchAssets(CancellationToken token, string query = "", string type = "",
        bool selectedOnly = false, int offset = 0, int limit = 25) => OnDesktop(() =>
    {
        if (offset < 0 || limit is < 1 or > 100) throw new McpException("Use offset >= 0 and limit between 1 and 100.");
        var items = new List<DesktopAsset>();
        int total = 0;
        for (int i = 0; i < visibleAssets.Count; i++)
        {
            var item = visibleAssets[i];
            if (selectedOnly && !selectedAssets.Contains(i)) continue;
            if (!string.IsNullOrEmpty(type) && !item.TypeString.Equals(type, StringComparison.OrdinalIgnoreCase)) continue;
            if (!string.IsNullOrEmpty(query) && !item.Text.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !item.Container.Contains(query, StringComparison.OrdinalIgnoreCase) && !item.m_PathID.ToString().Contains(query)) continue;
            if (total++ >= offset && items.Count < limit) items.Add(DescribeRow(i));
        }
        return new DesktopPage(total, items);
    }, token, allowDialog: true);

    [McpServerTool(Name = "get_asset_stats", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Get Unity asset type counts, total byte sizes, and source file breakdown for loaded and currently visible assets.")]
    private Task<DesktopAssetStats> GetAssetStats(CancellationToken token, int maxSources = 50) => OnDesktop(() =>
    {
        if (maxSources is < 1 or > 500) throw new McpException("Use maxSources between 1 and 500.");
        static TypeCount[] CountByType(IEnumerable<AssetItem> assets) => assets
            .GroupBy(a => a.TypeString)
            .Select(g => new TypeCount(g.Key, g.Count(), g.Sum(x => x.FullSize)))
            .OrderByDescending(x => x.Count).ThenBy(x => x.Type, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var sources = Studio.exportableAssets
            .GroupBy(a => Path.GetFileName(a.RawSourcePath ?? a.SourceFile?.SourcePath) ?? "(unknown)", StringComparer.OrdinalIgnoreCase)
            .Select(g => new SourceCount(g.Key, g.Count(), g.Sum(x => x.FullSize)))
            .OrderByDescending(x => x.Count).ThenBy(x => x.Source, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return new DesktopAssetStats(
            Studio.exportableAssets.Count,
            visibleAssets.Count,
            Studio.exportableAssets.Sum(a => a.FullSize),
            visibleAssets.Sum(a => a.FullSize),
            CountByType(Studio.exportableAssets),
            CountByType(visibleAssets),
            sources.Length,
            sources.Take(maxSources).ToArray());
    }, token, allowDialog: true);

    [McpServerTool(Name = "set_asset_filter", Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Update the desktop asset list search regex, type whitelist, and sort order. Pass empty string to clear search; pass empty types array to show all types; omit a parameter to leave it unchanged.")]
    private Task<DesktopFilterState> SetAssetFilter(CancellationToken token, string search = null, string[] types = null,
        string sortBy = null, bool? descending = null) => OnDesktop(() =>
    {
        if (search != null && search.Length > 0)
        {
            try { _ = new Regex(search, RegexOptions.IgnoreCase, RegexTimeout); }
            catch (ArgumentException ex) { throw new McpException("Invalid search regex: " + ex.Message); }
        }

        HashSet<ClassIDType> parsedTypes = null;
        if (types != null)
        {
            parsedTypes = [];
            foreach (var raw in types)
            {
                if (string.IsNullOrWhiteSpace(raw) || !Enum.TryParse<ClassIDType>(raw.Trim(), true, out var parsed))
                    throw new McpException($"Unknown Unity asset type: '{raw}'.");
                parsedTypes.Add(parsed);
            }
        }

        int? nextSort = null;
        if (sortBy != null)
        {
            nextSort = sortBy.Trim().ToLowerInvariant() switch
            {
                "" or "none" or "default" => -1,
                "name" => 0,
                "container" => 1,
                "type" => 2,
                "pathid" or "path_id" => 3,
                "size" => 4,
                "hash" => 5,
                _ => throw new McpException("Invalid sortBy. Use: none, name, container, type, pathId, size, hash.")
            };
        }

        bool filterChanged = false;
        if (search != null && search != assetSearch)
        {
            assetSearch = search;
            filterChanged = true;
        }
        if (parsedTypes != null)
        {
            filterTypes.Clear();
            if (parsedTypes.Count == 0)
            {
                allTypes = true;
            }
            else
            {
                allTypes = false;
                filterTypes.UnionWith(parsedTypes);
            }
            filterChanged = true;
        }
        if (nextSort.HasValue) sortColumn = nextSort.Value;
        if (descending.HasValue) reverseSort = descending.Value;

        if (filterChanged)
        {
            FilterAssets();
        }
        else if (nextSort.HasValue || descending.HasValue)
        {
            SortAssets();
            RefreshAssets();
        }

        return new DesktopFilterState(
            Studio.exportableAssets.Count,
            visibleAssets.Count,
            assetSearch,
            allTypes,
            allTypes ? [] : filterTypes.Select(t => t.ToString()).Order().ToArray(),
            sortColumn switch { 0 => "name", 1 => "container", 2 => "type", 3 => "pathId", 4 => "size", 5 => "hash", _ => "none" },
            reverseSort,
            visibleAssets.Take(25).Select((_, i) => DescribeRow(i)).ToArray());
    }, token);

    [McpServerTool(Name = "select_asset", Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Replace the desktop selection with one asset from get_workspace or search_assets. Reveal its row and refresh the desktop preview.")]
    private Task<DesktopAsset> SelectDesktopAsset(string assetId, CancellationToken token) => OnDesktop(() =>
    {
        int index = ResolveRow(assetId);
        SelectTab("resources", 1);
        SelectTab("preview", 0);
        SelectAsset(index, false, false);
        SendAssetState(index);
        return DescribeRow(index);
    }, token);

    [McpServerTool(Name = "select_assets", Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Update the desktop multi-selection of assets. Mode: replace (default), add, remove, or clear.")]
    private Task<DesktopSelection> SelectDesktopAssets(CancellationToken token, string[] assetIds = null, string mode = "replace") => OnDesktop(() =>
    {
        var normalized = (mode ?? "replace").Trim().ToLowerInvariant();
        if (normalized is not ("replace" or "add" or "remove" or "clear"))
            throw new McpException("Invalid mode. Use: replace, add, remove, clear.");

        var indices = new List<int>();
        if (normalized != "clear")
        {
            if (assetIds == null || assetIds.Length == 0)
                throw new McpException("Provide at least one assetId, or use mode='clear'.");
            foreach (var id in assetIds)
                indices.Add(ResolveRow(id));
        }

        SelectTab("resources", 1);
        if (normalized is "replace" or "clear")
            selectedAssets.Clear();

        if (normalized is "replace" or "add")
        {
            foreach (var index in indices) selectedAssets.Add(index);
        }
        else if (normalized == "remove")
        {
            foreach (var index in indices) selectedAssets.Remove(index);
        }

        selectionAnchor = selectedAssets.Count > 0 ? selectedAssets.Min() : -1;
        currentAsset = selectedAssets.Count > 0 ? visibleAssets[selectedAssets.Min()] : null;
        SendInspector();
        SendMenus();
        if (currentAsset != null) RefreshPreview();
        else ResetPreview();
        int reveal = indices.Count > 0 && selectedAssets.Contains(indices[0]) ? indices[0] : selectionAnchor;
        SendAssetState(reveal);

        return new DesktopSelection(selectedAssets.Count, selectedAssets.Order().Take(25).Select(DescribeRow).ToArray());
    }, token);

    private string RequireExportRoot()
    {
        if (mcpExportRoot == null)
            throw new McpException("MCP export is disabled. Enable it in the desktop MCP menu first.");
        return mcpExportRoot;
    }

    private string CreateMcpExportBatchDirectory(string prefix = "haruka")
    {
        var root = RequireExportRoot();
        Directory.CreateDirectory(root);
        var folder = Path.Combine(root, $"{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        return folder;
    }

    private static string[] CollectExportedFiles(string folder, int maxFiles, out int totalFiles)
    {
        if (!Directory.Exists(folder))
        {
            totalFiles = 0;
            return [];
        }
        var all = Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(folder, f))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        totalFiles = all.Length;
        return all.Length <= maxFiles ? all : all[..maxFiles];
    }

    private DesktopAsset DescribeRow(int index)
    {
        var item = visibleAssets[index];
        return new($"{windowId}-{assetRevision}-{index}", item.Text, item.TypeString, item.Container,
            Path.GetFileName(item.RawSourcePath ?? item.SourceFile?.SourcePath),
            item.RawSourcePath == null ? item.m_PathID.ToString() : null, item.FullSize, selectedAssets.Contains(index));
    }

    private int ResolveRow(string assetId)
    {
        var prefix = $"{windowId}-{assetRevision}-";
        if (assetId == null || !assetId.StartsWith(prefix, StringComparison.Ordinal) ||
            !int.TryParse(assetId.AsSpan(prefix.Length), out int index) || index < 0 || index >= visibleAssets.Count)
            throw new McpException("Invalid or stale assetId. Search the current desktop list again.");
        return index;
    }

    private record DesktopAsset(string AssetId, string Name, string Type, string Container, string Source, string PathId, long Size, bool Selected);
    private record DesktopState(string Title, string Game, int Loaded, int Visible, string Search, int SelectedCount,
        DesktopAsset[] Selected, bool ExportEnabled, string ExportDirectory, string ActiveDialog, string ResourceTab,
        string PreviewTab, int SceneRoots, int TypeTrees, bool TextMapLoaded, int TextMapCount,
        bool MainMapLoaded, bool OtherMapLoaded, bool AllTypes, string[] FilterTypes,
        bool ResolveDependencies, bool CabMapLoaded, string CabMapName, string[] AvailableCabMaps);
    private record DesktopPage(int Total, List<DesktopAsset> Items);
    private record TypeCount(string Type, int Count, long TotalBytes);
    private record SourceCount(string Source, int Count, long TotalBytes);
    private record DesktopAssetStats(int Loaded, int Visible, long LoadedBytes, long VisibleBytes,
        TypeCount[] LoadedTypes, TypeCount[] VisibleTypes, int TotalSources, SourceCount[] Sources);
    private record DesktopFilterState(int Loaded, int Visible, string Search, bool AllTypes, string[] FilterTypes,
        string SortBy, bool Descending, DesktopAsset[] FirstItems);
    private record DesktopSelection(int SelectedCount, DesktopAsset[] Selected);
    private record LoadAssetFilter(string Source, long PathId, string Type, string ArchiveEntry = null, long Offset = -1);
    private record DesktopLoadResult(string Title, string Game, int LoadedFiles, int LoadedAssets, int VisibleAssets,
        int RawBinDataCount, int SceneRoots, int TypeTrees, string Status,
        bool ResolveDependencies, bool CabMapLoaded, string CabMapName);
    private record DesktopClearResult(bool Cleared, bool ClearedMaps, int Loaded, int Visible, int SceneRoots,
        bool MainMapLoaded, bool TextMapLoaded);
    private record DesktopExport(string Directory, string[] Files);
}

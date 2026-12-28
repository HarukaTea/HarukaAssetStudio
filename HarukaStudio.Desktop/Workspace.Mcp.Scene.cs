using System.ComponentModel;
using System.IO;
using System.Text.RegularExpressions;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace HarukaStudio.Desktop;

internal sealed partial class Workspace
{
    private List<SceneNode> mcpIndexedSceneRoots;
    private int mcpSceneRevision;

    private string SceneNodePrefix
    {
        get
        {
            if (!ReferenceEquals(mcpIndexedSceneRoots, sceneRoots))
            {
                mcpIndexedSceneRoots = sceneRoots;
                mcpSceneRevision++;
            }
            return $"{windowId}-s{mcpSceneRevision}-";
        }
    }

    private string FindSceneNodeId(SceneNode target)
    {
        if (target == null || sceneRoots.Count == 0) return null;
        var indices = new List<int>();
        var current = target;
        while (current.Parent != null)
        {
            int childIndex = current.Parent.Nodes.IndexOf(current);
            if (childIndex < 0) return null;
            indices.Add(childIndex);
            current = current.Parent;
        }
        int rootIndex = sceneRoots.IndexOf(current);
        if (rootIndex < 0) return null;
        indices.Add(rootIndex);
        indices.Reverse();
        return SceneNodePrefix + string.Join('.', indices);
    }

    private SceneNode ResolveSceneNode(string nodeId)
    {
        var prefix = SceneNodePrefix;
        if (string.IsNullOrEmpty(nodeId) || !nodeId.StartsWith(prefix, StringComparison.Ordinal))
            throw new McpException("Invalid or stale nodeId. Query get_scene_hierarchy again.");

        var parts = nodeId[prefix.Length..].Split('.');
        if (parts.Length == 0)
            throw new McpException("Invalid nodeId format.");

        IReadOnlyList<SceneNode> level = sceneRoots;
        SceneNode node = null;
        foreach (var part in parts)
        {
            if (!int.TryParse(part, out int index) || index < 0 || index >= level.Count)
                throw new McpException("Invalid or stale nodeId. Query get_scene_hierarchy again.");
            node = level[index];
            level = node.Nodes;
        }
        return node ?? throw new McpException("Invalid nodeId.");
    }

    private static string[] DescribeComponents(GameObject go)
    {
        if (go?.m_Components == null || go.m_Components.Count == 0) return [];
        var list = new List<string>(go.m_Components.Count);
        foreach (var pptr in go.m_Components)
        {
            if (pptr.TryGet(out var comp))
            {
                if (comp is MonoBehaviour mb && mb.m_Script.TryGet(out var script) && !string.IsNullOrEmpty(script.m_ClassName))
                    list.Add($"MonoBehaviour({script.m_ClassName})");
                else
                    list.Add(comp.type.ToString());
            }
            else
            {
                list.Add($"Missing(PathID={pptr.m_PathID})");
            }
        }
        return list.ToArray();
    }

    private Dictionary<SceneNode, string> BuildVisibleAssetIdMap(HashSet<SceneNode> wanted)
    {
        var result = new Dictionary<SceneNode, string>(ReferenceEqualityComparer.Instance);
        if (wanted.Count == 0) return result;
        for (int i = 0; i < visibleAssets.Count && result.Count < wanted.Count; i++)
        {
            var treeNode = visibleAssets[i].TreeNode;
            if (treeNode != null && wanted.Contains(treeNode))
                result.TryAdd(treeNode, $"{windowId}-{assetRevision}-{i}");
        }
        return result;
    }

    private DesktopSceneNode DescribeSceneNode(SceneNode node, string nodeId, string parentNodeId, int depth, string assetId)
    {
        var goNode = node as GameObjectTreeNode;
        var go = goNode?.gameObject;
        return new DesktopSceneNode(
            nodeId,
            parentNodeId,
            node.Text,
            depth,
            node.Nodes.Count,
            node.Checked,
            node.Expanded,
            go != null,
            go?.HasModel() == true,
            go?.HasVfx() == true,
            go?.m_PathID.ToString(),
            go != null ? DescribeComponents(go) : [],
            assetId);
    }

    [McpServerTool(Name = "get_scene_hierarchy", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Browse or search the loaded Unity scene hierarchy tree. Pass parentNodeId to inspect a subtree, query to search node names (set regex=true for regex), modelsOnly to filter GameObjects with models, and maxDepth (-1 for default: 2 when browsing, unlimited when searching).")]
    private Task<DesktopScenePage> GetSceneHierarchy(CancellationToken token, string parentNodeId = null,
        string query = "", bool regex = false, bool modelsOnly = false, int maxDepth = -1, int offset = 0, int limit = 100) => OnDesktop(() =>
    {
        if (offset < 0 || limit is < 1 or > 200)
            throw new McpException("Use offset >= 0 and limit between 1 and 200.");
        if (maxDepth < -1 || maxDepth > 64)
            throw new McpException("Use maxDepth between -1 and 64.");

        Regex matcher = null;
        if (regex && !string.IsNullOrEmpty(query))
        {
            try { matcher = new Regex(query, RegexOptions.IgnoreCase, RegexTimeout); }
            catch (ArgumentException ex) { throw new McpException("Invalid regex: " + ex.Message); }
        }

        var prefix = SceneNodePrefix;
        int depthLimit = maxDepth >= 0 ? maxDepth : (string.IsNullOrEmpty(query) ? 2 : 64);

        IReadOnlyList<SceneNode> startNodes;
        string startParentId = null;
        string startPathPrefix = "";
        if (!string.IsNullOrEmpty(parentNodeId))
        {
            var parent = ResolveSceneNode(parentNodeId);
            startNodes = parent.Nodes;
            startParentId = parentNodeId;
            startPathPrefix = parentNodeId[prefix.Length..] + ".";
        }
        else
        {
            startNodes = sceneRoots;
        }

        var matches = new List<(SceneNode Node, string Id, string ParentId, int Depth)>();
        int total = 0;

        void Visit(IReadOnlyList<SceneNode> nodes, string parentId, string pathPrefix, int depth)
        {
            for (int i = 0; i < nodes.Count; i++)
            {
                var node = nodes[i];
                string path = pathPrefix + i;
                string id = prefix + path;
                bool matchesModel = !modelsOnly || (node is GameObjectTreeNode m && m.gameObject.HasModel());
                bool matchesQuery = string.IsNullOrEmpty(query) || (matcher != null
                    ? matcher.IsMatch(node.Text)
                    : node.Text.Contains(query, StringComparison.OrdinalIgnoreCase));

                if (matchesModel && matchesQuery)
                {
                    if (total++ >= offset && matches.Count < limit)
                        matches.Add((node, id, parentId, depth));
                }

                if (depth < depthLimit && node.Nodes.Count > 0)
                    Visit(node.Nodes, id, path + ".", depth + 1);
            }
        }

        Visit(startNodes, startParentId, startPathPrefix, 0);
        var wanted = new HashSet<SceneNode>(matches.Select(m => m.Node), ReferenceEqualityComparer.Instance);
        var assetIds = BuildVisibleAssetIdMap(wanted);
        var items = matches.Select(m => DescribeSceneNode(m.Node, m.Id, m.ParentId, m.Depth, assetIds.GetValueOrDefault(m.Node))).ToList();
        return new DesktopScenePage(sceneRoots.Count, total, items);
    }, token, allowDialog: true);

    [McpServerTool(Name = "select_scene_node", Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Locate, expand, and select a node in the desktop Scene Hierarchy tab by nodeId or assetId, and optionally set its checked state (cascading to children).")]
    private Task<DesktopSceneNode> SelectSceneNode(CancellationToken token, string nodeId = null, string assetId = null,
        bool? isChecked = null, bool expand = true) => OnDesktop(() =>
    {
        if (string.IsNullOrEmpty(nodeId) && string.IsNullOrEmpty(assetId))
            throw new McpException("Provide either nodeId or assetId.");

        SceneNode node;
        if (!string.IsNullOrEmpty(nodeId))
        {
            node = ResolveSceneNode(nodeId);
        }
        else
        {
            var item = visibleAssets[ResolveRow(assetId)];
            node = item.TreeNode ?? throw new McpException("This asset has no corresponding node in the Scene Hierarchy.");
        }

        for (var parent = node.Parent; parent != null; parent = parent.Parent)
            parent.Expanded = true;
        if (expand && node.Nodes.Count > 0)
            node.Expanded = true;
        if (isChecked.HasValue)
            CheckNode(node, isChecked.Value);

        sceneSelection = node;
        SelectTab("resources", 0);
        RebuildScene(true);
        SendInspector();
        SendMenus();

        string resolvedId = FindSceneNodeId(node);
        string parentId = node.Parent != null ? FindSceneNodeId(node.Parent) : null;
        int depth = 0;
        for (var p = node.Parent; p != null; p = p.Parent) depth++;
        var assetIds = BuildVisibleAssetIdMap([node]);
        return DescribeSceneNode(node, resolvedId, parentId, depth, assetIds.GetValueOrDefault(node));
    }, token);

    [McpServerTool(Name = "export_scene_models", Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Export 3D models as FBX into a new subdirectory under the MCP export folder (defaults to <app>/MCPExport). Scope: nodes (with nodeIds), checked, all, or animator (with animatorAssetId). Optionally merge GameObjects or attach AnimationClips.")]
    private Task<DesktopBatchExport> ExportSceneModels(CancellationToken token, string scope = "nodes",
        string[] nodeIds = null, string animatorAssetId = null, string[] animationAssetIds = null,
        bool includeSelectedAnimations = false, bool merge = false, string mergedName = "merged_model") => OnDesktop(async () =>
    {
        var normalized = (scope ?? "nodes").Trim().ToLowerInvariant();
        if (normalized is not ("nodes" or "checked" or "all" or "animator"))
            throw new McpException("Invalid scope. Use: nodes, checked, all, animator.");

        List<AssetItem> clips = null;
        if (animationAssetIds is { Length: > 0 })
        {
            clips = [];
            var seen = new HashSet<int>();
            foreach (var id in animationAssetIds)
            {
                int idx = ResolveRow(id);
                var item = visibleAssets[idx];
                if (item.Type != ClassIDType.AnimationClip)
                    throw new McpException($"Asset '{item.Text}' is {item.TypeString}, expected AnimationClip.");
                if (seen.Add(idx)) clips.Add(item);
            }
        }
        else if (includeSelectedAnimations)
        {
            clips = Selection().Where(a => a.Type == ClassIDType.AnimationClip).ToList();
            if (clips.Count == 0) clips = null;
        }

        AssetItem animatorItem = null;
        var gameObjects = new List<GameObject>();
        if (normalized == "animator")
        {
            if (string.IsNullOrEmpty(animatorAssetId))
                throw new McpException("Provide animatorAssetId when scope='animator'.");
            animatorItem = visibleAssets[ResolveRow(animatorAssetId)];
            if (animatorItem.Type != ClassIDType.Animator)
                throw new McpException($"Asset '{animatorItem.Text}' is {animatorItem.TypeString}, expected Animator.");
        }
        else if (normalized == "nodes")
        {
            if (nodeIds == null || nodeIds.Length == 0)
                throw new McpException("Provide at least one nodeId when scope='nodes'.");
            var seen = new HashSet<GameObject>(ReferenceEqualityComparer.Instance);
            foreach (var id in nodeIds)
            {
                var node = ResolveSceneNode(id);
                if (node is GameObjectTreeNode goNode)
                {
                    if (seen.Add(goNode.gameObject)) gameObjects.Add(goNode.gameObject);
                }
                else
                {
                    CollectTopGameObjects(node.Nodes, gameObjects, seen);
                }
            }
            if (gameObjects.Count == 0)
                throw new McpException("The specified scene nodes contain no exportable GameObjects.");
        }
        else if (normalized == "checked")
        {
            Studio.GetSelectedParentNode(sceneRoots, gameObjects);
            if (gameObjects.Count == 0)
                throw new McpException("No scene GameObjects are checked.");
        }
        else
        {
            var seen = new HashSet<GameObject>(ReferenceEqualityComparer.Instance);
            CollectTopGameObjects(sceneRoots, gameObjects, seen, requireModel: true);
            if (gameObjects.Count == 0)
                throw new McpException("No scene GameObjects with models were found.");
        }

        var folder = CreateMcpExportBatchDirectory("haruka-models");
        int requested = normalized == "animator" ? 1 : gameObjects.Count;
        int exported = 0;

        await RunOperation(() => Task.Run(() =>
        {
            Progress.Reset();
            if (normalized == "animator")
            {
                var targetDir = Path.Combine(folder, "Animator") + Path.DirectorySeparatorChar;
                Directory.CreateDirectory(targetDir);
                if (Exporter.ExportAnimator(animatorItem, targetDir, clips))
                    exported = 1;
                Progress.Report(1, 1);
                return;
            }

            if (merge)
            {
                string safeName = Exporter.FixFileName(string.IsNullOrWhiteSpace(mergedName) ? "merged_model" : mergedName.Trim());
                if (safeName.TrimEnd(' ', '.').Length == 0) safeName = "merged_model";
                string fbxPath = Path.Combine(folder, safeName + ".fbx");
                Exporter.ExportGameObjectMerge(gameObjects, fbxPath, clips);
                if (File.Exists(fbxPath)) exported = gameObjects.Count;
                Progress.Report(1, 1);
                return;
            }

            for (int i = 0; i < gameObjects.Count; i++)
            {
                if (Studio.assetsManager.tokenSource.IsCancellationRequested) break;
                var go = gameObjects[i];
                string safeName = Exporter.FixFileName(string.IsNullOrWhiteSpace(go.m_Name) ? $"GameObject_{go.m_PathID}" : go.m_Name);
                if (safeName.TrimEnd(' ', '.').Length == 0) safeName = $"GameObject_{go.m_PathID}";
                string subDir = UniqueSubdirectory(folder, safeName);
                Directory.CreateDirectory(subDir);
                try
                {
                    if (Exporter.ExportGameObject(go, subDir + Path.DirectorySeparatorChar, clips))
                        exported++;
                    else
                        TryDeleteEmptyDirectory(subDir);
                }
                catch (Exception ex)
                {
                    Logger.Error($"MCP export GameObject {go.m_Name} failed: {ex.Message}");
                    TryDeleteEmptyDirectory(subDir);
                }
                Progress.Report(i + 1, gameObjects.Count);
            }
        }));

        var files = CollectExportedFiles(folder, 500, out int totalFiles);
        if (totalFiles == 0)
        {
            TryDeleteEmptyDirectory(folder);
            throw new McpException("Model export cancelled or produced no files.");
        }
        return new DesktopBatchExport(folder, requested, exported, totalFiles, files);
    }, token).Unwrap();

    [McpServerTool(Name = "export_vfx", ReadOnly = false, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Export Unity VFX prefabs (ParticleSystem, ParticleSystemRenderer, TrailRenderer, LineRenderer, meshes, materials, and WebP textures) as genshin-vfx/1 packages into the MCP export directory. scope: 'nodes' (default, requires nodeIds), 'checked', or 'all' (every top-level VFX GameObject).")]
    private Task<DesktopVfxExport> ExportVfxMcp(CancellationToken token, string scope = "nodes",
        string[] nodeIds = null, int maxTextureDim = 512) => OnDesktop(async () =>
    {
        if (sceneRoots.Count == 0)
            throw new McpException("No scene hierarchy is loaded.");
        if (maxTextureDim < 0 || maxTextureDim > 4096)
            throw new McpException("maxTextureDim must be between 0 (unscaled) and 4096.");

        var normalized = (scope ?? "nodes").Trim().ToLowerInvariant();
        if (normalized is not ("nodes" or "checked" or "all"))
            throw new McpException("Unsupported scope. Use 'nodes', 'checked', or 'all'.");

        var gameObjects = new List<GameObject>();
        var seen = new HashSet<GameObject>(ReferenceEqualityComparer.Instance);
        if (normalized == "nodes")
        {
            if (nodeIds == null || nodeIds.Length == 0)
                throw new McpException("Provide at least one nodeId when scope='nodes'.");
            foreach (var id in nodeIds)
            {
                var node = ResolveSceneNode(id);
                if (node is GameObjectTreeNode goNode)
                {
                    if (seen.Add(goNode.gameObject)) gameObjects.Add(goNode.gameObject);
                }
                else
                {
                    CollectTopGameObjects(node.Nodes, gameObjects, seen, requireVfx: true);
                }
            }
            if (gameObjects.Count == 0)
                throw new McpException("The specified scene nodes contain no VFX GameObjects.");
        }
        else if (normalized == "checked")
        {
            Studio.GetSelectedParentNode(sceneRoots, gameObjects);
            if (gameObjects.Count == 0)
                throw new McpException("No scene GameObjects are checked.");
        }
        else
        {
            CollectTopGameObjects(sceneRoots, gameObjects, seen, requireVfx: true);
            if (gameObjects.Count == 0)
                throw new McpException("No scene GameObjects with VFX components were found.");
        }

        var folder = CreateMcpExportBatchDirectory("haruka-vfx");
        var exporter = new VfxPackageExporter(folder, maxTextureDim);
        var results = new List<VfxExportResult>();

        await RunOperation(() => Task.Run(() =>
        {
            Progress.Reset();
            for (int i = 0; i < gameObjects.Count; i++)
            {
                if (Studio.assetsManager.tokenSource.IsCancellationRequested) break;
                var go = gameObjects[i];
                try
                {
                    var res = Exporter.ExportGameObjectVfx(go, exporter, allowOverwrite: true);
                    if (res != null) results.Add(res);
                }
                catch (Exception ex)
                {
                    Logger.Error($"MCP export VFX {go.m_Name} failed: {ex.Message}");
                }
                Progress.Report(i + 1, gameObjects.Count);
            }
        }));

        var files = CollectExportedFiles(folder, 500, out int totalFiles);
        if (results.Count == 0)
        {
            TryDeleteEmptyDirectory(folder);
            throw new McpException("VFX export cancelled or produced no packages.");
        }
        return new DesktopVfxExport(folder, gameObjects.Count, results.Count,
            exporter.ExportedTextures, exporter.ExportedMeshes,
            exporter.MissingTextures, exporter.MissingMeshes,
            totalFiles, files);
    }, token).Unwrap();

    [McpServerTool(Name = "search_type_trees", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Search loaded Unity TypeTree class definitions by class name, ClassID, or Unity version. Set includeStructure=true to return full TypeTree field text (default limit 10, max 10; otherwise default 25, max 100).")]
    private Task<DesktopTypeTreePage> SearchTypeTrees(CancellationToken token, string query = "",
        bool includeStructure = false, int offset = 0, int? limit = null) => OnDesktop(() =>
    {
        int maxLimit = includeStructure ? 10 : 100;
        int resolvedLimit = limit ?? (includeStructure ? 10 : 25);
        if (offset < 0 || resolvedLimit < 1 || resolvedLimit > maxLimit)
            throw new McpException($"Use offset >= 0 and limit between 1 and {maxLimit}{(includeStructure ? " when includeStructure=true" : "")}.");

        var items = new List<DesktopTypeTreeInfo>();
        int total = 0;
        for (int i = 0; i < classes.Count; i++)
        {
            var (item, version) = classes[i];
            if (!string.IsNullOrEmpty(query) &&
                !item.Text.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !item.ClassId.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !version.Contains(query, StringComparison.OrdinalIgnoreCase))
                continue;
            if (total++ >= offset && items.Count < resolvedLimit)
                items.Add(new DesktopTypeTreeInfo(item.ClassId, item.Text, version, includeStructure ? item.ToString() : null));
        }
        return new DesktopTypeTreePage(classes.Count, total, items);
    }, token, allowDialog: true);

    private static void CollectTopGameObjects(IReadOnlyList<SceneNode> nodes, List<GameObject> output,
        HashSet<GameObject> seen, bool requireModel = false, bool requireVfx = false)
    {
        foreach (var node in nodes)
        {
            if (node is GameObjectTreeNode goNode)
            {
                bool matches = (!requireModel || goNode.gameObject.HasModel()) &&
                               (!requireVfx || goNode.gameObject.HasVfx());
                if (matches)
                {
                    if (seen.Add(goNode.gameObject)) output.Add(goNode.gameObject);
                    continue;
                }
            }
            if (node.Nodes.Count > 0)
                CollectTopGameObjects(node.Nodes, output, seen, requireModel, requireVfx);
        }
    }

    private static string UniqueSubdirectory(string root, string name)
    {
        var path = Path.Combine(root, name);
        if (!Directory.Exists(path)) return path;
        for (int i = 1; i < int.MaxValue; i++)
        {
            var candidate = Path.Combine(root, $"{name} ({i})");
            if (!Directory.Exists(candidate)) return candidate;
        }
        return Path.Combine(root, Guid.NewGuid().ToString("N"));
    }

    private record DesktopSceneNode(string NodeId, string ParentNodeId, string Name, int Depth, int ChildCount,
        bool Checked, bool Expanded, bool IsGameObject, bool HasModel, bool HasVfx, string PathId, string[] Components, string AssetId);
    private record DesktopScenePage(int RootCount, int Total, List<DesktopSceneNode> Items);
    private record DesktopVfxExport(string ExportDirectory, int RequestedCount, int ExportedEffects,
        int ExportedTextures, int ExportedMeshes, int MissingTextures, int MissingMeshes,
        int TotalFiles, string[] Files);
    private record DesktopTypeTreeInfo(string ClassId, string Name, string UnityVersion, string Structure);
    private record DesktopTypeTreePage(int LoadedCount, int Total, List<DesktopTypeTreeInfo> Items);
}

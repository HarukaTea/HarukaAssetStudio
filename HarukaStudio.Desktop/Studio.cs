using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using static HarukaStudio.Desktop.Exporter;
using static HarukaStudio.AssetsManager;

namespace HarukaStudio.Desktop
{
    internal enum ExportFilter
    {
        All,
        Selected,
        Filtered
    }

    internal static class Studio
    {
        public static Game Game;
        public static bool SkipContainer = false;
        public static AssetsManager assetsManager = new AssetsManager();
        public static AssemblyLoader assemblyLoader = new AssemblyLoader();
        public static List<AssetItem> exportableAssets = new List<AssetItem>();
        internal static Action<string> StatusStripUpdate = x => { };

        public static int ExtractFolder(string path, string savePath)
        {
            int extractedCount = 0;
            Progress.Reset();
            var files = ImportHelper.ProcessingSplitFiles(Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).ToList());
            for (int i = 0; i < files.Length; i++)
            {
                if (assetsManager.tokenSource.IsCancellationRequested) break;
                var file = files[i];
                var fileSavePath = Path.Combine(savePath, Path.GetRelativePath(path, Path.GetDirectoryName(file)));
                extractedCount += ExtractFile(file, fileSavePath);
                Progress.Report(i + 1, files.Length);
            }
            return extractedCount;
        }

        public static int ExtractFile(string[] fileNames, string savePath)
        {
            fileNames = ImportHelper.ProcessingSplitFiles(fileNames.ToList());
            int extractedCount = 0;
            Progress.Reset();
            for (var i = 0; i < fileNames.Length; i++)
            {
                if (assetsManager.tokenSource.IsCancellationRequested) break;
                var fileName = fileNames[i];
                extractedCount += ExtractFile(fileName, savePath);
                Progress.Report(i + 1, fileNames.Length);
            }
            return extractedCount;
        }

        public static int ExtractFile(string fileName, string savePath)
        {

            int extractedCount = 0;
            using var reader = new FileReader(fileName);
            if (reader.FileType == FileType.BundleFile)
                extractedCount += ExtractBundleFile(reader, savePath);
            else if (reader.FileType == FileType.WebFile)
                extractedCount += ExtractWebDataFile(reader, savePath);
            else if ((Game is Blk && reader.FileType == FileType.BlkFile) ||
                     MihoyoBlockFile.CanLoad(reader.FileType, Game))
                extractedCount += ExtractBlockFile(reader, savePath);
            return extractedCount;
        }
        private static int ExtractBundleFile(FileReader reader, string savePath)
        {
            StatusStripUpdate($"正在解压 {reader.FileName}…");
            try
            {
                var bundleFile = new BundleFile(reader, Game);
                reader.Dispose();
                if (bundleFile.fileList != null && bundleFile.fileList.Count > 0)
                {
                    var extractPath = Path.Combine(savePath, reader.FileName + "_unpacked");
                    return StreamFile.ExtractAll(extractPath, bundleFile.fileList, assetsManager.tokenSource.Token);
                }
            }
            catch (NotSupportedException error)
            {
                reader.Dispose();
                Logger.Error(error.Message);
            }
            return 0;
        }

        private static int ExtractBlockMembers(FileReader reader, string savePath, bool useOuterFolder)
        {
            using (reader)
            {
                StatusStripUpdate($"正在解压 {reader.FileName}…");
                try
                {
                    var files = new MihoyoBlockFile(reader).fileList;
                    var extractPath = useOuterFolder && reader.Remaining == 0
                        ? savePath
                        : Path.Combine(savePath, reader.FileName + "_unpacked");
                    return StreamFile.ExtractAll(extractPath, files, assetsManager.tokenSource.Token);
                }
                catch (Exception error) when (error is IOException or InvalidDataException or OverflowException)
                {
                    Logger.Error($"Error extracting {reader.FileType} {reader.FullPath}", error);
                    return 0;
                }
            }
        }

        private static int ExtractWebDataFile(FileReader reader, string savePath)
        {
            StatusStripUpdate($"正在解压 {reader.FileName}…");
            var webFile = new WebFile(reader);
            reader.Dispose();
            if (webFile.fileList != null && webFile.fileList.Count > 0)
            {
                var extractPath = Path.Combine(savePath, reader.FileName + "_unpacked");
                return StreamFile.ExtractAll(extractPath, webFile.fileList, assetsManager.tokenSource.Token);
            }
            return 0;
        }

        private static int ExtractBlockFile(FileReader reader, string savePath)
        {
            using var source = reader;
            int total = 0;
            StatusStripUpdate($"正在解压 {reader.FileName}…");
            try
            {
                var direct = MihoyoBlockFile.IsContainer(reader.FileType);
                using var stream = direct
                    ? new OffsetStream(reader.BaseStream, reader.Position)
                    : BlkUtils.Decrypt(reader, (Blk)Game);
                do
                {
                    if (assetsManager.tokenSource.IsCancellationRequested) break;
                    stream.Offset = stream.AbsolutePosition;
                    var dummyPath = Path.Combine(reader.FullPath, stream.AbsolutePosition.ToString("X8"));
                    using var subReader = new FileReader(dummyPath, stream, true);
                    var subSavePath = Path.Combine(savePath, reader.FileName + "_unpacked");
                    switch (subReader.FileType)
                    {
                        case FileType.BundleFile:
                            total += ExtractBundleFile(subReader, subSavePath);
                            break;
                        case FileType.MhyFile:
                            total += ExtractMhyFile(subReader, subSavePath);
                            break;
                        case var type when MihoyoBlockFile.CanLoad(type, Game):
                            total += ExtractBlockMembers(subReader, subSavePath, direct && stream.Offset == 0);
                            break;
                    }
                    if (stream.AbsolutePosition <= stream.Offset)
                        break;
                } while (stream.Remaining > 0);
            }
            catch (InvalidCastException)
            {
                Logger.Error($"Game type mismatch, Expected {nameof(Blk)} but got {Game.Name} ({Game.GetType().Name}) !!");
            }
            return total;
        }

        private static int ExtractMhyFile(FileReader reader, string savePath)
        {
            StatusStripUpdate($"正在解压 {reader.FileName}…");
            try
            {
                var mhy0File = new MhyFile(reader, (Mhy)Game);
                reader.Dispose();
                if (mhy0File.fileList != null && mhy0File.fileList.Count > 0)
                {
                    var extractPath = Path.Combine(savePath, reader.FileName + "_unpacked");
                    return StreamFile.ExtractAll(extractPath, mhy0File.fileList, assetsManager.tokenSource.Token);
                }
            }
            catch (InvalidCastException)
            {
                Logger.Error($"Game type mismatch, Expected {nameof(Mhy)} but got {Game.Name} ({Game.GetType().Name}) !!");
            }
            return 0;
        }

        public static void UpdateContainers()
        {
            if (exportableAssets.Count > 0)
            {
                Logger.Info("Updating Containers...");
                foreach (var asset in exportableAssets)
                {
                    var original = asset.IndexSource ?? (Container: asset.Container, Name: asset.Text);
                    if (!int.TryParse(original.Container, out var hash) ||
                        !uint.TryParse(Path.GetFileNameWithoutExtension(asset.SourceFile?.originalPath), out var block)) continue;
                    asset.IndexSource = original;
                    var path = ResourceIndex.GetContainer(block, unchecked((uint)hash));
                    asset.Container = string.IsNullOrEmpty(path) ? original.Container : path;
                    if (asset.Type == ClassIDType.MiHoYoBinData)
                        asset.Text = string.IsNullOrEmpty(path) ? original.Name : Path.GetFileNameWithoutExtension(path);
                }
                Logger.Info("Update complete.");
            }
        }

        public static (string, List<SceneNode>) BuildAssetData()
        {
            StatusStripUpdate("正在生成资源列表…");

            int i = 0;
            string productName = null;
            var objectCount = assetsManager.assetsFileList.Sum(x => x.m_Objects.Count);
            var assetItemByKey = new Dictionary<(SerializedFile File, long PathID), AssetItem>(objectCount);
            var mihoyoBinDataNames = new Dictionary<(SerializedFile File, long PathID), (string Name, int? Hash)>();
            var containers = new List<(PPtr<Object>, string)>();
            Progress.Reset();
            Logger.Info($"Loading {objectCount} objects from {assetsManager.assetsFileList.Count} files.");
            var useBundleName = Properties.Settings.Default.useBundleContainerName;
            static (string Path, long Offset) BundleLocation(SerializedFile file) =>
                (file.originalPath ?? file.fullName, file.offset);
            var bundleNames = new Dictionary<(string Path, long Offset), string>();

            var matchesInfo = assetsManager.FilterData.CreateInfoMatcher();
            // AssetMap stores the name from IndexObject, which MiHoYoBinData itself lacks.
            foreach (var indexObject in assetsManager.assetsFileList.SelectMany(file => file.Objects.OfType<IndexObject>()))
            {
                foreach (var (name, index) in indexObject.AssetMap)
                {
                    if (assetsManager.tokenSource.IsCancellationRequested)
                    {
                        Logger.Info("Processing asset names has been cancelled !!");
                        return (string.Empty, []);
                    }
                    if (index.Object.TryResolveTarget(out var targetFile, out var targetPathID) &&
                        targetFile.TryGetObjectInfo(targetPathID, out var targetInfo) &&
                        SerializedFile.ResolveClassID(targetInfo.classID) == ClassIDType.MiHoYoBinData)
                    {
                        var key = (targetFile, targetPathID);
                        mihoyoBinDataNames[key] = int.TryParse(name, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hash)
                            ? (name, hash) : ($"BinFile #{targetPathID}", mihoyoBinDataNames.GetValueOrDefault(key).Hash);
                    }
                }
            }

            foreach (var assetsFile in assetsManager.assetsFileList)
            {
                foreach (var info in assetsFile.m_Objects)
                {
                    if (assetsManager.tokenSource.IsCancellationRequested)
                    {
                        Logger.Info("Building asset list has been cancelled !!");
                        return (string.Empty, Array.Empty<SceneNode>().ToList());
                    }

                    var type = SerializedFile.ResolveClassID(info.classID);
                    var selected = matchesInfo(assetsFile, type, info.m_PathID);
                    if (type is not (ClassIDType.AssetBundle or ClassIDType.ResourceManager) && !selected)
                    {
                        Progress.Report(++i, objectCount);
                        continue;
                    }

                    var summary = assetsFile.ReadObjectSummary(info);
                    var assetItem = new AssetItem(assetsFile, summary);
                    assetItemByKey[(assetsFile, info.m_PathID)] = assetItem;
                    assetItem.UniqueID = "#" + i;
                    var exportable = false;
                    switch (type)
                    {
                        case ClassIDType.Texture2D:
                            exportable = ClassIDType.Texture2D.CanExport();
                            break;
                        case ClassIDType.AudioClip:
                            exportable = ClassIDType.AudioClip.CanExport();
                            break;
                        case ClassIDType.VideoClip:
                            exportable = ClassIDType.VideoClip.CanExport();
                            break;
                        case ClassIDType.PlayerSettings:
                            if (assetsFile.TryGetKeptObject(info.m_PathID, out var psObj) && psObj is PlayerSettings m_PlayerSettings)
                                productName = m_PlayerSettings.productName;
                            exportable = ClassIDType.PlayerSettings.CanExport();
                            break;
                        case ClassIDType.AssetBundle:
                            if (assetsFile.TryGetKeptObject(info.m_PathID, out var abObj) && abObj is AssetBundle m_AssetBundle)
                            {
                                var bundleName = m_AssetBundle.Name;
                                if (useBundleName && !string.IsNullOrEmpty(bundleName))
                                {
                                    // Without an explicit preload link, only an unambiguous owner can name the asset.
                                    var location = BundleLocation(assetsFile);
                                    if (!bundleNames.TryAdd(location, bundleName) && bundleNames[location] != bundleName)
                                        bundleNames[location] = null;
                                }
                                if (!SkipContainer)
                                {
                                    foreach (var m_Container in m_AssetBundle.m_Container)
                                    {
                                        var preloadIndex = m_Container.Value.preloadIndex;
                                        var preloadSize = m_Container.Value.preloadSize;
                                        var preloadEnd = preloadIndex + preloadSize;

                                        switch (preloadIndex)
                                        {
                                            case int n when n < 0:
                                                Logger.Warning($"preloadIndex {preloadIndex} is out of preloadTable range");
                                                break;
                                            default:
                                                string containerName = useBundleName && !string.IsNullOrEmpty(bundleName) && int.TryParse(m_Container.Key, out _)
                                                    ? bundleName : m_Container.Key;
                                                for (int k = preloadIndex; k < preloadEnd; k++)
                                                {
                                                    try
                                                    {
                                                        containers.Add((m_AssetBundle.m_PreloadTable[k], containerName));
                                                    }
                                                    catch
                                                    {
                                                        Logger.Info($"Failed to add container {m_Container.Key}");
                                                    }
                                                }
                                                break;
                                        }
                                    }
                                }
                            }
                            exportable = ClassIDType.AssetBundle.CanExport();
                            break;
                        case ClassIDType.IndexObject:
                            exportable = ClassIDType.IndexObject.CanExport();
                            break;
                        case ClassIDType.ResourceManager:
                            if (assetsFile.TryGetKeptObject(info.m_PathID, out var rmObj) && rmObj is ResourceManager m_ResourceManager)
                            {
                                foreach (var m_Container in m_ResourceManager.m_Container)
                                {
                                    containers.Add((m_Container.Value, m_Container.Key));
                                }
                            }
                            exportable = ClassIDType.ResourceManager.CanExport();
                            break;
                        case ClassIDType.Mesh when ClassIDType.Mesh.CanExport():
                        case ClassIDType.TextAsset when ClassIDType.TextAsset.CanExport():
                        case ClassIDType.AnimationClip when ClassIDType.AnimationClip.CanExport():
                        case ClassIDType.Font when ClassIDType.Font.CanExport():
                        case ClassIDType.MovieTexture when ClassIDType.MovieTexture.CanExport():
                        case ClassIDType.Sprite when ClassIDType.Sprite.CanExport():
                        case ClassIDType.Material when ClassIDType.Material.CanExport():
                        case ClassIDType.MiHoYoBinData when ClassIDType.MiHoYoBinData.CanExport():
                        case ClassIDType.Shader when ClassIDType.Shader.CanExport():
                        case ClassIDType.Animator when ClassIDType.Animator.CanExport():
                        case ClassIDType.MonoBehaviour when ClassIDType.MonoBehaviour.CanExport():
                            exportable = true;
                            break;
                    }
                    if (assetItem.Text == "")
                    {
                        assetItem.Text = assetItem.TypeString + assetItem.UniqueID;
                    }
                    if (selected && (Properties.Settings.Default.displayAll || exportable))
                    {
                        exportableAssets.Add(assetItem);
                    }
                    Progress.Report(++i, objectCount);
                }
            }
            foreach (var (key, indexed) in mihoyoBinDataNames)
            {
                if (assetsManager.tokenSource.IsCancellationRequested)
                {
                    Logger.Info("Processing asset names has been cancelled !!");
                    return (string.Empty, Array.Empty<SceneNode>().ToList());
                }
                if (assetItemByKey.TryGetValue(key, out var assetItem))
                {
                    assetItem.Text = indexed.Name;
                    if (indexed.Hash is int hash)
                        assetItem.Container = bundleNames.GetValueOrDefault(BundleLocation(key.File)) ?? hash.ToString();
                }
            }
            if (!SkipContainer)
            {
                foreach ((var pptr, var container) in containers)
                {
                    if (assetsManager.tokenSource.IsCancellationRequested)
                    {
                        Logger.Info("Processing containers been cancelled !!");
                        return (string.Empty, Array.Empty<SceneNode>().ToList());
                    }
                    if (pptr.TryResolveTarget(out var targetFile, out var targetPathID) &&
                        assetItemByKey.TryGetValue((targetFile, targetPathID), out var item))
                    {
                        item.Container = container;
                    }
                }
                containers.Clear();
                if (Game.Type.IsGI())
                {
                    UpdateContainers();
                }
            }
            StatusStripUpdate("正在构建场景层级…");

            var treeNodeCollection = new List<SceneNode>();
            var treeNodeDictionary = new Dictionary<GameObject, GameObjectTreeNode>();
            int j = 0;
            Progress.Reset();
            var files = assetsManager.assetsFileList.GroupBy(x => x.originalPath ?? string.Empty).OrderBy(x => x.Key).ToDictionary(x => x.Key, x => x.ToList());
            foreach (var (file, assetsFiles) in files)
            {
                var fileNode = !string.IsNullOrEmpty(file) ? new SceneNode(Path.GetFileName(file)) : null; //RootNode

                foreach (var assetsFile in assetsFiles)
                {
                    var assetsFileNode = new SceneNode(assetsFile.fileName);

                    foreach (var obj in assetsFile.Objects)
                    {
                        if (assetsManager.tokenSource.IsCancellationRequested)
                        {
                            Logger.Info("Building tree structure been cancelled !!");
                            return (string.Empty, Array.Empty<SceneNode>().ToList());
                        }

                        if (obj is GameObject m_GameObject)
                        {
                            if (!treeNodeDictionary.TryGetValue(m_GameObject, out var currentNode))
                            {
                                currentNode = new GameObjectTreeNode(m_GameObject);
                                treeNodeDictionary.Add(m_GameObject, currentNode);
                            }

                            foreach (var pptr in m_GameObject.m_Components)
                            {
                                if (pptr.TryResolveTarget(out var compFile, out var compPathID) &&
                                    assetItemByKey.TryGetValue((compFile, compPathID), out var compItem))
                                {
                                    compItem.TreeNode = currentNode;
                                }

                                if (pptr.TryGetKept<Component>(out var m_Component))
                                {
                                    if (m_Component is MeshFilter m_MeshFilter)
                                    {
                                        if (m_MeshFilter.m_Mesh.TryResolveTarget(out var meshFile, out var meshPathID) &&
                                            assetItemByKey.TryGetValue((meshFile, meshPathID), out var meshItem))
                                        {
                                            meshItem.TreeNode = currentNode;
                                        }
                                    }
                                    else if (m_Component is SkinnedMeshRenderer m_SkinnedMeshRenderer)
                                    {
                                        if (m_SkinnedMeshRenderer.m_Mesh.TryResolveTarget(out var meshFile, out var meshPathID) &&
                                            assetItemByKey.TryGetValue((meshFile, meshPathID), out var meshItem))
                                        {
                                            meshItem.TreeNode = currentNode;
                                        }
                                    }
                                }
                            }

                            var parentNode = assetsFileNode;

                            if (m_GameObject.m_Transform != null)
                            {
                                if (m_GameObject.m_Transform.m_Father.TryGetKept<Transform>(out var m_Father))
                                {
                                    if (m_Father.m_GameObject.TryGetKept<GameObject>(out var parentGameObject))
                                    {
                                        if (!treeNodeDictionary.TryGetValue(parentGameObject, out var parentGameObjectNode))
                                        {
                                            parentGameObjectNode = new GameObjectTreeNode(parentGameObject);
                                            treeNodeDictionary.Add(parentGameObject, parentGameObjectNode);
                                        }
                                        parentNode = parentGameObjectNode;
                                    }
                                }
                            }

                            parentNode.Add(currentNode);
                        }
                    }

                    // TODO: need to do proper cleaning of list to only include filtered assets when required

                    if (assetsFileNode.Nodes.Count > 0)
                    {
                        if (fileNode == null)
                        {
                            treeNodeCollection.Add(assetsFileNode);
                        }
                        else
                        {
                            fileNode.Add(assetsFileNode);
                        }
                    }
                }

                if (fileNode?.Nodes.Count > 0)
                {
                    treeNodeCollection.Add(fileNode);
                }

                Progress.Report(++j, files.Count);
            }
            treeNodeDictionary.Clear();

            assetItemByKey.Clear();

            return (productName, treeNodeCollection);
        }

        public static Dictionary<string, SortedDictionary<int, TypeTreeItem>> BuildClassStructure()
        {
            var typeMap = new Dictionary<string, SortedDictionary<int, TypeTreeItem>>();
            foreach (var assetsFile in assetsManager.assetsFileList)
            {
                if (assetsManager.tokenSource.IsCancellationRequested)
                {
                    Logger.Info("Processing class structure been cancelled !!");
                    return new Dictionary<string, SortedDictionary<int, TypeTreeItem>>();
                }
                if (typeMap.TryGetValue(assetsFile.unityVersion, out var curVer))
                {
                    foreach (var type in assetsFile.m_Types.Where(x => x.m_Type != null))
                    {
                        var key = type.classID;
                        if (type.m_ScriptTypeIndex >= 0)
                        {
                            key = -1 - type.m_ScriptTypeIndex;
                        }
                        curVer[key] = new TypeTreeItem(key, type.m_Type);
                    }
                }
                else
                {
                    var items = new SortedDictionary<int, TypeTreeItem>();
                    foreach (var type in assetsFile.m_Types.Where(x => x.m_Type != null))
                    {
                        var key = type.classID;
                        if (type.m_ScriptTypeIndex >= 0)
                        {
                            key = -1 - type.m_ScriptTypeIndex;
                        }
                        items[key] = new TypeTreeItem(key, type.m_Type);
                    }
                    typeMap.Add(assetsFile.unityVersion, items);
                }
            }

            return typeMap;
        }

        public static Task<int> ExportAssets(string savePath, List<AssetItem> toExportAssets, ExportType exportType, bool openAfterExport,
            AssetGroupOption? grouping = null)
        {
            var cancellation = assetsManager.tokenSource.Token;
            return Task.Run(() =>
            {
                Thread.CurrentThread.CurrentCulture = new CultureInfo("en-US");

                int toExportCount = toExportAssets.Count;
                int exportedCount = 0;
                int i = 0;
                Progress.Reset();
                foreach (var asset in toExportAssets)
                {
                    if (cancellation.IsCancellationRequested) break;
                    string exportPath;
                    switch (grouping ?? (AssetGroupOption)Properties.Settings.Default.assetGroupOption)
                    {
                        case AssetGroupOption.ByType: //type name
                            exportPath = Path.Combine(savePath, asset.TypeString);
                            break;
                        case AssetGroupOption.ByContainer: //container path
                            if (!string.IsNullOrEmpty(asset.Container))
                            {
                                exportPath = SafePath.CombineContainerDirectory(savePath, asset.Container);
                            }
                            else
                            {
                                exportPath = savePath;
                            }
                            break;
                        case AssetGroupOption.BySource: //source file
                            exportPath = asset.RawSourcePath != null
                                ? Path.Combine(savePath, SafePath.SanitizeFileName(Path.GetFileName(asset.RawSourcePath)) + "_export")
                                : asset.SourceFile.GetSourceExportDirectory(savePath);
                            break;
                        default:
                            exportPath = savePath;
                            break;
                    }
                    exportPath += Path.DirectorySeparatorChar;
                    StatusStripUpdate($"[{exportedCount}/{toExportCount}] 正在导出{UiText.AssetTypeLabel(asset.Type)}：{asset.Text}");
                    if (cancellation.IsCancellationRequested) break;
                    try
                    {

                        switch (exportType)
                        {
                            case ExportType.Raw:
                                if (ExportRawFile(asset, exportPath))
                                {
                                    exportedCount++;
                                }
                                break;
                            case ExportType.Dump:
                                if (ExportDumpFile(asset, exportPath))
                                {
                                    exportedCount++;
                                }
                                break;
                            case ExportType.Convert:
                                if (ExportConvertFile(asset, exportPath))
                                {
                                    exportedCount++;
                                }
                                break;
                            case ExportType.JSON:
                                if (ExportJSONFile(asset, exportPath))
                                {
                                    exportedCount++;
                                }
                                break;
                        }
                    }
                    catch (Exception ex)
                    {
                        Logger.Error($"Error exporting {UiText.AssetType(asset.Type)}: {asset.Text}\r\n{ex.Message}\r\n{ex.StackTrace}");
                    }

                    Progress.Report(++i, toExportCount);
                }

                if (cancellation.IsCancellationRequested)
                {
                    StatusStripUpdate($"已中止导出。已导出 {exportedCount:N0} / {toExportCount:N0} 项。");
                    return exportedCount;
                }
                var statusText = exportedCount == 0 ? "没有导出资源。" : $"已导出 {exportedCount:N0} 项资源。";

                if (toExportCount > exportedCount)
                {
                    statusText += $"已跳过 {toExportCount - exportedCount:N0} 项无法导出或已存在的资源。";
                }

                StatusStripUpdate(statusText);

                if (openAfterExport && exportedCount > 0)
                {
                    OpenFolderInExplorer(savePath);
                }
                return exportedCount;
            });
        }

        public static Task ExportAssetsList(string savePath, List<AssetItem> toExportAssets, ExportListType exportListType)
        {
            return Task.Run(() =>
            {
                Thread.CurrentThread.CurrentCulture = new CultureInfo("en-US");

                Progress.Reset();

                switch (exportListType)
                {
                    case ExportListType.XML:
                        var filename = Path.Combine(savePath, "assets.xml");
                        var settings = new XmlWriterSettings() { Indent = true };
                        using (XmlWriter writer = XmlWriter.Create(filename, settings))
                        {
                            writer.WriteStartDocument();
                            writer.WriteStartElement("Assets");
                            writer.WriteAttributeString("filename", filename);
                            writer.WriteAttributeString("createdAt", DateTime.UtcNow.ToString("s"));
                            writer.WriteAttributeString("gameType", Game.Type.ToString());
                            foreach (var asset in toExportAssets)
                            {
                                writer.WriteStartElement("Asset");
                                writer.WriteElementString("Name", asset.Text);
                                writer.WriteElementString("Container", asset.Container);
                                writer.WriteStartElement("Type");
                                writer.WriteAttributeString("id", ((int)asset.Type).ToString());
                                writer.WriteValue(asset.TypeString);
                                writer.WriteEndElement();
                                writer.WriteElementString("PathID", asset.m_PathID.ToString());
                                writer.WriteElementString("Source", asset.RawSourcePath ?? asset.SourceFile.SourcePath);
                                if (asset.SourceFile?.ArchiveEntry != null) writer.WriteElementString("ArchiveEntry", asset.SourceFile.ArchiveEntry);
                                if (asset.SourceFile != null) writer.WriteElementString("Offset", XmlConvert.ToString(asset.SourceFile.offset));
                                writer.WriteElementString("Size", asset.FullSize.ToString());
                                writer.WriteEndElement();
                            }
                            writer.WriteEndElement();
                            writer.WriteEndDocument();
                        }
                        break;
                }

                var statusText = $"已导出资源列表，共 {toExportAssets.Count:N0} 项。";

                StatusStripUpdate(statusText);

                if (Properties.Settings.Default.openAfterExport && toExportAssets.Count() > 0)
                {
                    OpenFolderInExplorer(savePath);
                }
            });
        }

        public static Task ExportSplitObjects(string savePath, IReadOnlyList<SceneNode> nodes)
        {
            return Task.Run(() =>
            {
                var exportNodes = GetNodes(nodes);
                var count = exportNodes.Cast<SceneNode>().Sum(x => x.Nodes.Count);
                int k = 0;
                Progress.Reset();
                foreach (SceneNode node in exportNodes)
                {
                    //遍历一级子节点
                    foreach (GameObjectTreeNode j in node.Nodes)
                    {
                        //收集所有子节点
                        var gameObjects = new List<GameObject>();
                        CollectNode(j, gameObjects);
                        //跳过一些不需要导出的object
                        if (gameObjects.All(x => x.m_SkinnedMeshRenderer == null && x.m_MeshFilter == null))
                        {
                            Progress.Report(++k, count);
                            continue;
                        }
                        //处理非法文件名
                        var filename = FixFileName(j.Text);
                        if (node.Parent != null) 
                        {
                            filename = Path.Combine(FixFileName(node.Parent.Text), filename);
                        }
                        //每个文件存放在单独的文件夹
                        var targetPath = $"{savePath}{filename}{Path.DirectorySeparatorChar}";
                        //重名文件处理
                        for (int i = 1; ; i++)
                        {
                            if (Directory.Exists(targetPath))
                            {
                                targetPath = $"{savePath}{filename} ({i}){Path.DirectorySeparatorChar}";
                            }
                            else
                            {
                                break;
                            }
                        }
                        Directory.CreateDirectory(targetPath);
                        //导出FBX
                        StatusStripUpdate($"正在导出 {filename}.fbx");
                        try
                        {
                            ExportGameObject(j.gameObject, targetPath);
                        }
                        catch (Exception ex)
                        {
                            Logger.Error($"Export GameObject:{j.Text} error\r\n{ex.Message}\r\n{ex.StackTrace}");
                        }

                        Progress.Report(++k, count);
                        StatusStripUpdate($"已导出 {filename}.fbx");
                    }
                }
                if (Properties.Settings.Default.openAfterExport)
                {
                    OpenFolderInExplorer(savePath);
                }
                StatusStripUpdate("已完成");

                IEnumerable<SceneNode> GetNodes(IReadOnlyList<SceneNode> nodes)
                {
                    foreach(SceneNode node in nodes)
                    {
                        var subNodes = node.Nodes.OfType<SceneNode>().ToArray();
                        if (subNodes.Length == 0)
                        {
                            yield return node;
                        }
                        else
                        {
                            foreach (SceneNode subNode in subNodes)
                            {
                                yield return subNode;
                            }
                        }
                    }
                }
            });
        }

        private static void CollectNode(GameObjectTreeNode node, List<GameObject> gameObjects)
        {
            gameObjects.Add(node.gameObject);
            foreach (GameObjectTreeNode i in node.Nodes)
            {
                CollectNode(i, gameObjects);
            }
        }

        public static Task ExportAnimatorWithAnimationClip(AssetItem animator, List<AssetItem> animationList, string exportPath)
        {
            return Task.Run(() =>
            {
                Progress.Reset();
                StatusStripUpdate($"正在导出 {animator.Text}");
                try
                {
                    ExportAnimator(animator, exportPath, animationList);
                    if (Properties.Settings.Default.openAfterExport)
                    {
                        OpenFolderInExplorer(exportPath);
                    }
                    Progress.Report(1, 1);
                    StatusStripUpdate($"已导出 {animator.Text}");
                }
                catch (Exception ex)
                {
                    Logger.Error($"Export Animator:{animator.Text} error\r\n{ex.Message}\r\n{ex.StackTrace}");
                    StatusStripUpdate("导出失败。");
                }
            });
        }

        public static Task ExportObjectsWithAnimationClip(string exportPath, IReadOnlyList<SceneNode> nodes, List<AssetItem> animationList = null)
        {
            return Task.Run(() =>
            {
                var gameObjects = new List<GameObject>();
                GetSelectedParentNode(nodes, gameObjects);
                if (gameObjects.Count > 0)
                {
                    var count = gameObjects.Count;
                    int i = 0;
                    Progress.Reset();
                    foreach (var gameObject in gameObjects)
                    {
                        StatusStripUpdate($"正在导出 {gameObject.m_Name}");
                        try
                        {
                            var subExportPath = Path.Combine(exportPath, FixFileName(gameObject.m_Name)) + Path.DirectorySeparatorChar;
                            ExportGameObject(gameObject, subExportPath, animationList);
                            StatusStripUpdate($"已导出 {gameObject.m_Name}");
                        }
                        catch (Exception ex)
                        {
                            Logger.Error($"Export GameObject:{gameObject.m_Name} error\r\n{ex.Message}\r\n{ex.StackTrace}");
                            StatusStripUpdate("导出失败。");
                        }

                        Progress.Report(++i, count);
                    }
                    if (Properties.Settings.Default.openAfterExport)
                    {
                        OpenFolderInExplorer(exportPath);
                    }
                }
                else
                {
                    StatusStripUpdate("请勾选要导出的场景对象。");
                }
            });
        }

        public static Task ExportObjectsMergeWithAnimationClip(string exportPath, List<GameObject> gameObjects, List<AssetItem> animationList = null)
        {
            return Task.Run(() =>
            {
                var name = Path.GetFileName(exportPath);
                Progress.Reset();
                StatusStripUpdate($"正在导出 {name}");
                try
                {
                    ExportGameObjectMerge(gameObjects, exportPath, animationList);
                    Progress.Report(1, 1);
                    StatusStripUpdate($"已导出 {name}");
                }
                catch (Exception ex)
                {
                    Logger.Error($"Export Model:{name} error\r\n{ex.Message}\r\n{ex.StackTrace}");
                    StatusStripUpdate("导出失败。");
                }
                if (Properties.Settings.Default.openAfterExport)
                {
                    OpenFolderInExplorer(Path.GetDirectoryName(exportPath));
                }
            });
        }

        public static Task ExportNodesWithAnimationClip(string exportPath, List<SceneNode> nodes, List<AssetItem> animationList = null)
        {
            return Task.Run(() =>
            {
                int i = 0;
                Progress.Reset();
                foreach (var node in nodes)
                {
                    var name = node.Text;
                    StatusStripUpdate($"正在导出 {name}");
                    var gameObjects = new List<GameObject>();
                    GetSelectedParentNode(node.Nodes, gameObjects);
                    if (gameObjects.Count > 0)
                    {
                        var safeNodeName = FixFileName(node.Text);
                        var subExportPath = Path.Combine(exportPath, safeNodeName, safeNodeName + ".fbx");
                        try
                        {
                            ExportGameObjectMerge(gameObjects, subExportPath, animationList);
                            Progress.Report(++i, nodes.Count);
                            StatusStripUpdate($"已导出 {name}");
                        }
                        catch (Exception ex)
                        {
                            Logger.Error($"Export Model:{name} error\r\n{ex.Message}\r\n{ex.StackTrace}");
                            StatusStripUpdate("导出失败。");
                        }
                    }
                    else
                    {
                        StatusStripUpdate("选中的节点没有可导出的对象。");
                    }
                }
                if (Properties.Settings.Default.openAfterExport)
                {
                    OpenFolderInExplorer(exportPath);
                }
            });
        }

        public static Task<int> ExportVfxObjects(string exportPath, IReadOnlyList<GameObject> gameObjects)
        {
            return Task.Run(() =>
            {
                if (gameObjects == null || gameObjects.Count == 0)
                {
                    StatusStripUpdate("没有可导出的 VFX 对象。");
                    return 0;
                }

                var exporter = new VfxPackageExporter(exportPath);
                Progress.Reset();
                int exported = 0;
                for (int i = 0; i < gameObjects.Count; i++)
                {
                    if (assetsManager.tokenSource.IsCancellationRequested) break;
                    var go = gameObjects[i];
                    StatusStripUpdate($"[{i + 1}/{gameObjects.Count}] 正在导出 VFX：{go.m_Name}");
                    try
                    {
                        var result = Exporter.ExportGameObjectVfx(go, exporter, allowOverwrite: true);
                        if (result != null) exported++;
                    }
                    catch (Exception ex)
                    {
                        Logger.Error($"Export VFX {go.m_Name} error\r\n{ex.Message}\r\n{ex.StackTrace}");
                    }
                    Progress.Report(i + 1, gameObjects.Count);
                }

                StatusStripUpdate($"已导出 {exported:N0} 个 VFX 特效（贴图 {exporter.ExportedTextures:N0}，网格 {exporter.ExportedMeshes:N0}）。");
                if (exported > 0 && Properties.Settings.Default.openAfterExport)
                {
                    OpenFolderInExplorer(exportPath);
                }
                return exported;
            });
        }

        public static void GetSelectedParentNode(IReadOnlyList<SceneNode> nodes, List<GameObject> gameObjects)
        {
            foreach (SceneNode i in nodes)
            {
                if (i is GameObjectTreeNode gameObjectTreeNode && i.Checked)
                {
                    gameObjects.Add(gameObjectTreeNode.gameObject);
                }
                else
                {
                    GetSelectedParentNode(i.Nodes, gameObjects);
                }
            }
        }

        public static TypeTree MonoBehaviourToTypeTree(MonoBehaviour m_MonoBehaviour)
        {
            if (!assemblyLoader.Loaded)
            {
                var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "选择程序集文件夹" };
                if (System.Windows.Application.Current.Dispatcher.Invoke(() => dialog.ShowDialog()) == true)
                {
                    assemblyLoader.Load(dialog.FolderName);
                }
                else
                {
                    assemblyLoader.Loaded = true;
                }
            }
            return m_MonoBehaviour.ConvertToTypeTree(assemblyLoader);
        }

        public static string DumpAsset(Object obj)
        {
            var str = obj.Dump();
            if (str == null && obj is MonoBehaviour m_MonoBehaviour)
            {
                var type = MonoBehaviourToTypeTree(m_MonoBehaviour);
                str = m_MonoBehaviour.Dump(type);
            }
            if (string.IsNullOrEmpty(str))
            {
                var settings = new JsonSerializerSettings();
                settings.Converters.Add(new StringEnumConverter());
                str = JsonConvert.SerializeObject(obj, Newtonsoft.Json.Formatting.Indented, settings);
            }
            return str;
        }

        public static void OpenFolderInExplorer(string path)
        {
            var info = new ProcessStartInfo(path);
            info.UseShellExecute = true;
            Process.Start(info);
        }
    }
}

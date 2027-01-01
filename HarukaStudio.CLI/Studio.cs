using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using System.Collections.Generic;
using static HarukaStudio.CLI.Exporter;
using System.Globalization;

namespace HarukaStudio.CLI
{
    [Flags]
    public enum MapOpType
    {
        None,
        Load,
        CABMap,
        AssetMap = 4,
        Both = 8,
        All = Both | Load,
    }

    internal static class Studio
    {
        public static Game Game;
        public static bool SkipContainer = false;
        public static AssetsManager assetsManager = new AssetsManager() { ResolveDependencies = false };
        public static AssemblyLoader assemblyLoader = new AssemblyLoader();
        public static List<AssetItem> exportableAssets = new List<AssetItem>();

        public static List<string> PathStrings { get; set; } = new List<string>();
        public static List<string> VOStrings { get; set; } = new List<string>();
        public static List<string> EventStrings { get; set; } = new List<string>();

        public static int ExtractFolder(string path, string savePath)
        {
            int extractedCount = 0;
            var files = ImportHelper.ProcessingSplitFiles(Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).ToList());
            for (int i = 0; i < files.Length; i++)
            {
                var file = files[i];
                var fileSavePath = Path.Combine(savePath, Path.GetRelativePath(path, Path.GetDirectoryName(file)));
                extractedCount += ExtractFile(file, fileSavePath);
            }
            return extractedCount;
        }

        public static int ExtractFile(string[] fileNames, string savePath)
        {
            fileNames = ImportHelper.ProcessingSplitFiles(fileNames.ToList());
            int extractedCount = 0;
            for (var i = 0; i < fileNames.Length; i++)
            {
                var fileName = fileNames[i];
                extractedCount += ExtractFile(fileName, savePath);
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
            else if (reader.FileType == FileType.BlkFile)
                extractedCount += ExtractBlkFile(reader, savePath);
            return extractedCount;
        }

        private static int ExtractBundleFile(FileReader reader, string savePath)
        {
            Logger.Info($"Decompressing {reader.FileName} ...");
            try
            {
                var bundleFile = new BundleFile(reader, Game);
                reader.Dispose();
                if (bundleFile.fileList.Count > 0)
                {
                    var extractPath = Path.Combine(savePath, reader.FileName + "_unpacked");
                    return StreamFile.ExtractAll(extractPath, bundleFile.fileList);
                }
            }
            catch (NotSupportedException error)
            {
                reader.Dispose();
                Logger.Error(error.Message);
            }
            return 0;
        }

        private static int ExtractWebDataFile(FileReader reader, string savePath)
        {
            Logger.Info($"Decompressing {reader.FileName} ...");
            var webFile = new WebFile(reader);
            reader.Dispose();
            if (webFile.fileList.Count > 0)
            {
                var extractPath = Path.Combine(savePath, reader.FileName + "_unpacked");
                return StreamFile.ExtractAll(extractPath, webFile.fileList);
            }
            return 0;
        }

        private static int ExtractBlkFile(FileReader reader, string savePath)
        {
            int total = 0;
            Logger.Info($"Decompressing {reader.FileName} ...");
            try
            {
                using var stream = BlkUtils.Decrypt(reader, (Blk)Game);
                do
                {
                    stream.Offset = stream.AbsolutePosition;
                    var dummyPath = Path.Combine(reader.FullPath, stream.AbsolutePosition.ToString("X8"));
                    var subReader = new FileReader(dummyPath, stream, true);
                    var subSavePath = Path.Combine(savePath, reader.FileName + "_unpacked");
                    switch (subReader.FileType)
                    {
                        case FileType.BundleFile:
                            total += ExtractBundleFile(subReader, subSavePath);
                            break;
                        case FileType.MhyFile:
                            total += ExtractMhyFile(subReader, subSavePath);
                            break;
                    }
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
            Logger.Info($"Decompressing {reader.FileName} ...");
            try
            {
                var mhy0File = new MhyFile(reader, (Mhy)Game);
                reader.Dispose();
                if (mhy0File.fileList.Count > 0)
                {
                    var extractPath = Path.Combine(savePath, reader.FileName + "_unpacked");
                    return StreamFile.ExtractAll(extractPath, mhy0File.fileList);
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
                    if (int.TryParse(asset.Container, out var value))
                    {
                        var last = unchecked((uint)value);
                        var name = Path.GetFileNameWithoutExtension(asset.SourceFile.originalPath);
                        if (uint.TryParse(name, out var id))
                        {
                            var path = ResourceIndex.GetContainer(id, last);
                            if (!string.IsNullOrEmpty(path))
                            {
                                asset.Container = path;
                                if (asset.Type == ClassIDType.MiHoYoBinData)
                                {
                                    asset.Text = Path.GetFileNameWithoutExtension(path);
                                }
                            }
                        }
                    }
                }
                Logger.Info("Updated !!");
            }
        }

        public static void BuildAssetData(ClassIDType[] typeFilters, IReadOnlySet<ClassIDType> exportOnly, Options options,
            string requestedSource, ref int i)
        {
            var assetItemByKey = new Dictionary<(SerializedFile File, long PathID), AssetItem>();
            var mihoyoBinDataNames = new List<(PPtr<Object>, string)>();
            var containers = new ContainerReferences();
            var matchesMap = assetsManager.FilterData.Items.Count > 0 ? assetsManager.FilterData.CreateInfoMatcher() : null;
            foreach (var assetsFile in assetsManager.assetsFileList)
            {
                // A CAB dependency can supply references and container paths. Only the current
                // input (including all of its archive members) supplies top-level exports.
                bool selected = requestedSource == null ||
                    string.Equals(assetsFile.SourcePath, requestedSource, StringComparison.OrdinalIgnoreCase);
                foreach (var info in assetsFile.m_Objects)
                {
                    var type = SerializedFile.ResolveClassID(info.classID);
                    CollectAssetReferences(assetsFile, info, type, mihoyoBinDataNames, containers);
                    if (!selected) continue;
                    int index = i++;
                    if (options.ExportVfx && type != ClassIDType.GameObject) continue;
                    if (!type.CanExport()) continue;
                    if (!typeFilters.IsNullOrEmpty() && !typeFilters.Contains(type)) continue;
                    if (matchesMap != null && !matchesMap(assetsFile, type, info.m_PathID)) continue;

                    var rawOnly = exportOnly.Contains(type);
                    var summary = assetsFile.ReadObjectSummary(info, rawOnly || options.AssetExportType == ExportType.Raw);
                    var item = new AssetItem(assetsFile, summary) { UniqueID = "#" + index, ExportRawOnly = rawOnly };
                    if (item.Text == "") item.Text = item.TypeString + item.UniqueID;
                    assetItemByKey[(assetsFile, info.m_PathID)] = item;
                    exportableAssets.Add(item);
                }
            }
            foreach ((var pptr, var name) in mihoyoBinDataNames)
            {
                if (pptr.TryResolveTarget(out var targetFile, out var targetPathID) &&
                    targetFile.TryGetObjectInfo(targetPathID, out var targetInfo) &&
                    SerializedFile.ResolveClassID(targetInfo.classID) == ClassIDType.MiHoYoBinData &&
                    assetItemByKey.TryGetValue((targetFile, targetPathID), out var assetItem))
                {
                    if (int.TryParse(name, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hash))
                    {
                        assetItem.Text = name;
                        assetItem.Container = hash.ToString();
                    }
                    else assetItem.Text = $"BinFile #{assetItem.m_PathID}";
                }
            }
            if (!SkipContainer)
            {
                foreach (var (key, container) in containers.Resolve())
                {
                    if (assetItemByKey.TryGetValue(key, out var assetItem))
                    {
                        assetItem.Container = container;
                    }
                }
                if (Game.Type.IsGI())
                {
                    UpdateContainers();
                }
            }

            // Map entries have already been filtered by their stored names and containers.
            if (matchesMap != null) return;
            exportableAssets.RemoveAll(item =>
                (!options.NameFilter.IsNullOrEmpty() && !options.NameFilter.Any(r => r.IsMatch(item.Text))) ||
                (!options.ContainerFilter.IsNullOrEmpty() && !options.ContainerFilter.Any(r => r.IsMatch(item.Container))));
        }

        private static void CollectAssetReferences(SerializedFile assetsFile, ObjectInfo info, ClassIDType type,
            List<(PPtr<Object>, string)> mihoyoBinDataNames, ContainerReferences containers)
        {
            // Container and index data are needed even when their own types are parse-only.
            switch (type)
            {
                case ClassIDType.AssetBundle:
                    if (assetsFile.TryGetKeptObject(info.m_PathID, out var abObj) && abObj is AssetBundle m_AssetBundle)
                    {
                        containers.Add(m_AssetBundle);
                    }
                    break;
                case ClassIDType.IndexObject:
                    if (assetsFile.TryGetKeptObject(info.m_PathID, out var idxObj) && idxObj is IndexObject m_IndexObject)
                    {
                        foreach (var index in m_IndexObject.AssetMap)
                        {
                            mihoyoBinDataNames.Add((index.Value.Object, index.Key));
                        }
                    }
                    break;
                case ClassIDType.ResourceManager:
                    if (assetsFile.TryGetKeptObject(info.m_PathID, out var rmObj) && rmObj is ResourceManager m_ResourceManager)
                    {
                        containers.Add(m_ResourceManager);
                    }
                    break;
            }
        }

        public static void ExportAssets(string savePath, List<AssetItem> toExportAssets, AssetGroupOption assetGroupOption, ExportType exportType)
        {
            int toExportCount = toExportAssets.Count;
            int exportedCount = 0;
            foreach (var asset in toExportAssets)
            {
                string exportPath;
                switch (assetGroupOption)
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
                            exportPath = Path.Combine(savePath, asset.TypeString);
                        }
                        break;
                    case AssetGroupOption.BySource: //source file
                        exportPath = asset.SourceFile.GetSourceExportDirectory(savePath);
                        break;
                    default:
                        exportPath = savePath;
                        break;
                }
                exportPath += Path.DirectorySeparatorChar;
                Logger.Info($"[{exportedCount}/{toExportCount}] Exporting {asset.TypeString}: {asset.Text}");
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
                    Logger.Error($"Export {asset.Type}:{asset.Text} error\r\n{ex.Message}\r\n{ex.StackTrace}");
                }
            }

            var statusText = exportedCount == 0 ? "Nothing exported." : $"Finished exporting {exportedCount} assets.";

            if (toExportCount > exportedCount)
            {
                statusText += $" {toExportCount - exportedCount} assets skipped (not extractable or files already exist)";
            }

            Logger.Info(statusText);
        }

        public static void ExportAssetsMap(string savePath, List<AssetEntry> toExportAssets, string exportListName, ExportListType exportListType)
        {
            string filename;
            switch (exportListType)
            {
                case ExportListType.XML:
                    filename = Path.Combine(savePath, $"{exportListName}.xml");
                    AssetsHelper.SaveXmlAssetList(filename, Game.Type, toExportAssets.Select(entry => (entry, (long?)null)));
                    break;
                case ExportListType.JSON:
                    filename = Path.Combine(savePath, $"{exportListName}.json");
                    using (StreamWriter file = File.CreateText(filename))
                    {
                        JsonSerializer serializer = new JsonSerializer() { Formatting = Newtonsoft.Json.Formatting.Indented };
                        serializer.Converters.Add(new StringEnumConverter());
                        serializer.Serialize(file, toExportAssets);
                    }
                    break;
            }

            var statusText = $"Finished exporting asset list with {toExportAssets.Count()} items.";

            Logger.Info(statusText);

            Logger.Info($"AssetMap build successfully !!");
        }

        public static TypeTree MonoBehaviourToTypeTree(MonoBehaviour m_MonoBehaviour)
        {
            return m_MonoBehaviour.ConvertToTypeTree(assemblyLoader);
        }
    }
}

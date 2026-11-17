using System;
using System.Buffers;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Globalization;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Text;
using MessagePack;
using System.Threading.Tasks;

namespace AnimeStudio
{
    public static class AssetsHelper
    {
        public const string MapName = "Maps";

        public static bool Minimal = true;
        public static CancellationTokenSource tokenSource = new CancellationTokenSource();

        private static string BaseFolder = "";
        private static Dictionary<string, Entry> CABMap = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        private static Dictionary<string, HashSet<long>> Offsets = new Dictionary<string, HashSet<long>>();
        private static AssetsManager assetsManager = new AssetsManager() { Silent = true, SkipProcess = true, ResolveDependencies = false };


        public record Entry
        {
            public string Path { get; set; }
            public long Offset { get; set; }
            public List<string> Dependencies { get; set; }
        }

        public static void SetUnityVersion(string version)
        {
            assetsManager.SpecifyUnityVersion = version;
        }

        public static string[] GetMaps()
        {
            Directory.CreateDirectory(MapName);
            var files = Directory.GetFiles(MapName, "*.bin", SearchOption.TopDirectoryOnly);
            var mapNames = files.Select(Path.GetFileNameWithoutExtension).ToArray();
            Logger.Verbose($"在索引文件夹中找到 {mapNames.Length} 份 CAB 依赖索引。");
            return mapNames;
        }

        public static void Clear()
        {
            CABMap.Clear();
            Offsets.Clear();
            BaseFolder = string.Empty;
            assetsManager.SpecifyUnityVersion = string.Empty;

            tokenSource.Dispose();
            tokenSource = new CancellationTokenSource();

            Logger.Verbose("资源索引缓存已清空。");
        }

        public static void ClearOffsets()
        {
            Offsets.Clear();
            Logger.Verbose("已清空缓存的偏移量。");
        }

        public static bool TryGet(string path, out long[] offsets)
        {
            if (Offsets.TryGetValue(path, out var list) && list.Count > 0)
            {
                Logger.Verbose($"找到路径 {path} 的 {list.Count} 个偏移量。");
                offsets = list.ToArray();
                return true;
            }
            offsets = Array.Empty<long>();
            return false;
        }

        public static void AddCABOffsetsFast(HashSet<string> paths, HashSet<string> cabs)
        {
            Queue<string> work = new Queue<string>(cabs);
            while (work.Count > 0)
            {
                var cab = work.Dequeue();
                if (CABMap.TryGetValue(cab, out var entry))
                {
                    var fullPath = Path.Combine(BaseFolder, entry.Path);
                    Logger.Verbose($"在 {fullPath} 中找到 {cab}。");
                    if (!paths.Contains(fullPath))
                    {
                        Offsets.TryAdd(fullPath, new HashSet<long>());
                        Offsets[fullPath].Add(entry.Offset);
                        Logger.Verbose($"已缓存 {fullPath} 的偏移量 {entry.Offset}。");
                    }
                    foreach (var dep in entry.Dependencies)
                    {
                        if (!cabs.Contains(dep))
                        {
                            cabs.Add(dep);
                            work.Enqueue(dep);
                        }
                    }
                }
            }
        }

        public static bool FindCAB(string path, out HashSet<string> cabs)
        {
            var relativePath = Path.GetRelativePath(BaseFolder, path);
            cabs = CABMap.AsParallel().Where(x => x.Value.Path.Equals(relativePath, StringComparison.OrdinalIgnoreCase)).Select(x => x.Key).Distinct().ToHashSet(StringComparer.OrdinalIgnoreCase);
            Logger.Verbose($"找到属于 {relativePath} 的 {cabs.Count} 个 CAB 条目。");
            return cabs.Count != 0;
        }

        public static string[] ProcessFiles(string[] files_list)
        {
            HashSet<string> files = new HashSet<string>(files_list, StringComparer.OrdinalIgnoreCase);
            foreach (var file in files)
            {
                Offsets.TryAdd(file, new HashSet<long>());
                Logger.Verbose($"已将 {file} 加入偏移量缓存。");
                if (FindCAB(file, out var cabs))
                {
                    AddCABOffsetsFast(files, cabs);
                }
            }
            Logger.Verbose($"依赖解析完成：完整加载 {files.Count} 个原始文件，另有 {Offsets.Count - files.Count} 个依赖文件将按缓存偏移量加载。");
            return Offsets.Keys.ToArray();
        }

        public static string[] ProcessDependencies(string[] files)
        {
            if (CABMap.Count == 0)
            {
                Logger.Warning("尚未生成 CAB 依赖索引，已跳过依赖解析。");
            }
            else
            {
                Logger.Info("正在解析依赖资源…");
                files = ProcessFiles(files);
            }
            return files;
        }

        public static void BuildCABMap(string[] files, string mapName, string baseFolder, Game game)
        {
            Logger.Info("正在生成 CAB 依赖索引…");
            try
            {
                CABMap.Clear();
                Progress.Reset();
                var collision = 0;
                BaseFolder = baseFolder;
                assetsManager.Game = game;
                ForEachLoadedBundle(files, file => BuildCABMap(file, ref collision));

                DumpCABMap(mapName);

                Logger.Info($"CAB 依赖索引生成成功，发现 {collision} 处冲突。");
            }
            catch (Exception e)
            {
                Logger.Warning($"CAB 依赖索引生成失败：{e}");
            }
        }

        /// <summary>
        /// Walk input files and invoke <paramref name="process"/> each time a bundle has been
        /// loaded. For multi-bundle blocks (multi-bundle .block) this fires once per inner bundle
        /// so callers can flush map entries and release streams before the next bundle loads.
        /// </summary>
        private static void ForEachLoadedBundle(string[] files, Action<string> process)
        {
            var path = Path.GetDirectoryName(Path.GetFullPath(files[0]));
            // Merge splits once for the whole batch — not once per file inside AssetsManager.LoadFiles.
            ImportHelper.MergeSplitAssets(path);
            var toReadFile = ImportHelper.ProcessingSplitFiles(files.ToList());

            var filesList = new List<string>(toReadFile);
            for (int i = 0; i < filesList.Count; i++)
            {
                var file = filesList[i];
                var processedViaCallback = false;

                assetsManager.AfterBundleLoaded = () =>
                {
                    // Always run for any loaded content. Resource-only bundles previously
                    // skipped this path, so their streams (and the shared decompressed
                    // block buffer they pin via zero-copy views) accumulated across every
                    // inner bundle in a large container.
                    if (assetsManager.assetsFileList.Count == 0
                        && assetsManager.ResourceFileCount == 0)
                    {
                        return;
                    }
                    processedViaCallback = true;
                    if (assetsManager.assetsFileList.Count > 0)
                    {
                        process(file);
                    }
                    // Free CAB/resource streams before the next bundle in this block loads.
                    // Keep assetsFileListHash so duplicate CAB names in later bundles are skipped.
                    assetsManager.ClearLoadedAssets();
                    // Drop interned Container/Source strings from the bundle we just flushed.
                    // A single multi-bundle .block can contain 100+ bundles; without this the cache grows
                    // for the entire outer file and pins multi-GB of unique path strings.
                    StringCache.Clear();
                    // Multi-bundle blocks decompress LOH buffers per inner bundle. Without an
                    // explicit gen-2 collection those buffers stay alive until a later GC,
                    // and memory usage grows across hundreds of inner bundles.
                    GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false, compacting: false);
                };

                try
                {
                    assetsManager.LoadFiles(new[] { file }, mergeSplitAssets: false);
                }
                finally
                {
                    assetsManager.AfterBundleLoaded = null;
                }

                // Non-bundle assets files never trip AfterBundleLoaded — process once here.
                if (!processedViaCallback && assetsManager.assetsFileList.Count > 0)
                {
                    process(file);
                    processedViaCallback = true;
                }

                var msg = processedViaCallback
                    ? $"已处理 {Path.GetFileName(file)}"
                    : $"未找到资源，已跳过 {Path.GetFileName(file)}";
                Logger.Info($"[{i + 1}/{filesList.Count}] {msg}");
                Progress.Report(i + 1, filesList.Count);
                assetsManager.Clear();

                // Drop interned Source/Container strings from already-flushed entries so the
                // cache cannot grow without bound across multi-thousand-file resource dumps.
                StringCache.Clear();

                // Large multi-bundle blocks (multi-bundle .block) allocate many LOH streams per file.
                // A periodic gen-2 collection keeps the working set from ratcheting up across
                // thousands of files until the OS OOM-kills the process.
                if ((i + 1) % 32 == 0)
                {
                    GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false, compacting: false);
                }
            }
        }

        private static void BuildCABMap(string file, ref int collision)
        {
            var relativePath = Path.GetRelativePath(BaseFolder, file);
            foreach (var assetsFile in assetsManager.assetsFileList)
            {
                if (tokenSource.IsCancellationRequested)
                {
                    Logger.Info("已取消生成 CAB 依赖索引。");
                    return;
                }
                var entry = new Entry()
                {
                    Path = relativePath,
                    Offset = assetsFile.offset,
                    Dependencies = assetsFile.m_Externals.Select(x => x.fileName).ToList()
                };

                if (CABMap.ContainsKey(assetsFile.fileName))
                {
                    collision++;
                    continue;
                }
                CABMap.Add(assetsFile.fileName, entry);
            }
        }

        private static void DumpCABMap(string mapName)
        {
            CABMap = CABMap.OrderBy(pair => pair.Key).ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
            var outputFile = Path.Combine(MapName, $"{mapName}.bin");

            Directory.CreateDirectory(Path.GetDirectoryName(outputFile));

            using (var binaryFile = File.OpenWrite(outputFile))
            using (var writer = new BinaryWriter(binaryFile))
            {
                writer.Write(BaseFolder);
                writer.Write(CABMap.Count);
                foreach (var kv in CABMap)
                {
                    writer.Write(kv.Key);
                    writer.Write(kv.Value.Path);
                    writer.Write(kv.Value.Offset);
                    writer.Write(kv.Value.Dependencies.Count);
                    foreach (var cab in kv.Value.Dependencies)
                    {
                        writer.Write(cab);
                    }
                }
            }
        }

        public static bool LoadCABMapInternal(string mapName)
        {
            Logger.Info($"正在加载 {mapName}…");
            try
            {
                CABMap.Clear();
                using var fs = File.OpenRead(Path.Combine(MapName, $"{mapName}.bin"));
                using var reader = new BinaryReader(fs);
                ParseCABMap(reader);
                Logger.Verbose($"已初始化 CAB 依赖索引，共 {CABMap.Count} 个条目。");
                Logger.Info($"已加载 {mapName}。");
            }
            catch (Exception e)
            {
                Logger.Warning($"无法加载 {mapName}：{e}");
                return false;
            }

            return true;
        }

        public static bool LoadCABMap(string path)
        {
            var mapName = Path.GetFileNameWithoutExtension(path);
            Logger.Info($"正在加载 {mapName}…");
            try
            {
                CABMap.Clear();
                using var fs = File.OpenRead(path);
                using var reader = new BinaryReader(fs);
                ParseCABMap(reader);
                Logger.Verbose($"已初始化 CAB 依赖索引，共 {CABMap.Count} 个条目。");
                Logger.Info($"已加载 {mapName}。");
            }
            catch (Exception e)
            {
                Logger.Warning($"无法加载 {mapName}：{e}");
                return false;
            }

            return true;
        }

        private static void ParseCABMap(BinaryReader reader)
        {
            BaseFolder = reader.ReadString();
            var count = reader.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                var cab = reader.ReadString();
                var path = reader.ReadString();
                var offset = reader.ReadInt64();
                var depCount = reader.ReadInt32();
                var dependencies = new List<string>();
                for (int j = 0; j < depCount; j++)
                {
                    dependencies.Add(reader.ReadString());
                }
                var entry = new Entry()
                {
                    Path = path,
                    Offset = offset,
                    Dependencies = dependencies
                };
                CABMap.Add(cab, entry);
            }
        } 

        public static async Task BuildAssetMap(string[] files, string mapName, Game game, string savePath, ExportListType exportListType, ClassIDType[] typeFilters = null, Regex[] nameFilters = null, Regex[] containerFilters = null)
        {
            Logger.Info("正在生成资源索引…");
            try
            {
                Progress.Reset();
                assetsManager.Game = game;

                // Genshin needs a full in-memory list so containers can be rewritten after the scan.
                // Other supported formats can stream entries without rewriting containers.
                if (game.Type.IsGISubGroup() || exportListType.HasFlag(ExportListType.JSON))
                {
                    var assets = new List<AssetEntry>();
                    ForEachLoadedBundle(files, file => BuildAssetMap(file, assets, typeFilters, nameFilters, containerFilters));
                    UpdateContainers(assets, game);
                    await ExportAssetsMap(assets, game, mapName, savePath, exportListType);
                }
                else
                {
                    await Task.Run(() => BuildAssetMapStreaming(files, mapName, game, savePath, exportListType, typeFilters, nameFilters, containerFilters));
                }
            }
            catch(Exception e)
            {
                Logger.Warning($"资源索引生成失败：{e}");
            }

        }

        /// <summary>
        /// Stream asset-map entries to disk while scanning so we never hold tens of millions of
        /// AssetEntry objects in RAM (a cause of excessive memory use for full-directory map builds).
        /// </summary>
        private static void BuildAssetMapStreaming(string[] files, string mapName, Game game, string savePath, ExportListType exportListType, ClassIDType[] typeFilters, Regex[] nameFilters, Regex[] containerFilters)
        {
            Thread.CurrentThread.CurrentCulture = new CultureInfo("en-US");
            Directory.CreateDirectory(savePath);

            var entryCount = 0L;
            var mpOptions = MessagePackSerializerOptions.Standard;
            string tempEntriesPath = null;
            FileStream tempEntries = null;
            XmlWriter xmlWriter = null;
            string xmlPath = null;
            string mapPath = null;

            try
            {
                if (exportListType.HasFlag(ExportListType.MessagePack))
                {
                    tempEntriesPath = Path.Combine(Path.GetTempPath(), $"animestudio-map-{Guid.NewGuid():N}.tmp");
                    tempEntries = new FileStream(tempEntriesPath, FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 64, FileOptions.SequentialScan);
                    mapPath = Path.Combine(savePath, $"{mapName}.map");
                }
                if (exportListType.HasFlag(ExportListType.XML))
                {
                    xmlPath = Path.Combine(savePath, $"{mapName}.xml");
                    xmlWriter = XmlWriter.Create(xmlPath, new XmlWriterSettings { Indent = true });
                    xmlWriter.WriteStartDocument();
                    xmlWriter.WriteStartElement("Assets");
                    xmlWriter.WriteAttributeString("filename", xmlPath);
                    xmlWriter.WriteAttributeString("createdAt", DateTime.UtcNow.ToString("s"));
                }
                if (exportListType.Equals(ExportListType.None))
                {
                    Logger.Info("未选择索引导出格式，仅统计资源数量。");
                }

                var batch = new List<AssetEntry>(256);
                ForEachLoadedBundle(files, file =>
                {
                    batch.Clear();
                    BuildAssetMap(file, batch, typeFilters, nameFilters, containerFilters);
                    foreach (var asset in batch)
                    {
                        entryCount++;
                        if (tempEntries != null)
                        {
                            MessagePackSerializer.Serialize(tempEntries, asset, mpOptions);
                        }
                        if (xmlWriter != null)
                        {
                            xmlWriter.WriteStartElement("Asset");
                            xmlWriter.WriteElementString("Name", asset.Name);
                            xmlWriter.WriteElementString("Container", asset.Container);
                            xmlWriter.WriteStartElement("Type");
                            xmlWriter.WriteAttributeString("id", ((int)asset.Type).ToString());
                            xmlWriter.WriteValue(asset.Type.ToString());
                            xmlWriter.WriteEndElement();
                            xmlWriter.WriteElementString("PathID", asset.PathID.ToString());
                            xmlWriter.WriteElementString("Source", asset.Source);
                            xmlWriter.WriteEndElement();
                        }
                    }
                });

                if (xmlWriter != null)
                {
                    xmlWriter.WriteEndElement();
                    xmlWriter.WriteEndDocument();
                    xmlWriter.Flush();
                }

                if (tempEntries != null)
                {
                    tempEntries.Flush();
                    tempEntries.Dispose();
                    tempEntries = null;

                    // Assemble final MessagePack AssetMap = [GameType, AssetEntries[]]
                    // Uncompressed payload; MessagePack's Lz4BlockArray reader still accepts it.
                    using var output = new FileStream(mapPath, FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 64);
                    var header = new ArrayBufferWriter<byte>(16);
                    var writer = new MessagePackWriter(header);
                    writer.WriteArrayHeader(2);
                    writer.Write((int)game.Type);
                    if (entryCount > int.MaxValue)
                    {
                        throw new InvalidOperationException($"资源索引包含 {entryCount} 个条目，超出 MessagePack 数组的数量限制。");
                    }
                    writer.WriteArrayHeader((int)entryCount);
                    writer.Flush();
                    output.Write(header.WrittenSpan);

                    using (var input = new FileStream(tempEntriesPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 64, FileOptions.SequentialScan | FileOptions.DeleteOnClose))
                    {
                        input.CopyTo(output);
                    }
                    tempEntriesPath = null; // DeleteOnClose handled it
                }

                if (!exportListType.Equals(ExportListType.None))
                {
                    Logger.Info($"资源索引生成完成，共 {entryCount} 个资源。");
                }
            }
            finally
            {
                xmlWriter?.Dispose();
                tempEntries?.Dispose();
                if (tempEntriesPath != null && File.Exists(tempEntriesPath))
                {
                    try { File.Delete(tempEntriesPath); } catch { /* best-effort */ }
                }
            }
        }

        private static void BuildAssetMap(string file, List<AssetEntry> assets, ClassIDType[] typeFilters = null, Regex[] nameFilters = null, Regex[] containerFilters = null)
        {
            var matches = new List<AssetEntry>();
            var containers = new List<(PPtr<Object>, string)>();
            var mihoyoBinDataNames = new List<(PPtr<Object>, string)>();
            var objectAssetItemDic = new Dictionary<Object, AssetEntry>();
            var animators = new List<(PPtr<Object>, AssetEntry)>();
            foreach (var assetsFile in assetsManager.assetsFileList)
            {
                foreach (var objInfo in assetsFile.m_Objects)
                {
                    if (tokenSource.IsCancellationRequested)
                    {
                        Logger.Info("已取消生成资源索引。");
                        return;
                    }
                    var objectReader = new ObjectReader(assetsFile.reader, assetsFile, objInfo, assetsManager.Game);
                    var obj = new Object(objectReader);
                    // Keep a stable reference for hashing — some branches below set obj = null
                    // (AssetBundle / IndexObject) while the entry may still be exportable.
                    var hashSource = obj;
                    var asset = new AssetEntry()
                    {
                        Source = file,
                        PathID = objectReader.m_PathID,
                        Type = objectReader.type,
                        Container = "",
                        Offset = assetsFile.offset
                    };

                    var exportable = false;
                    try
                    {
                        switch (objectReader.type)
                        {
                            case ClassIDType.AssetBundle when ClassIDType.AssetBundle.CanParse():
                                var assetBundle = new AssetBundle(objectReader);
                                foreach (var m_Container in assetBundle.m_Container)
                                {
                                    var preloadIndex = m_Container.Value.preloadIndex;
                                    var preloadSize = m_Container.Value.preloadSize;
                                    var preloadEnd = preloadIndex + preloadSize;

                                    string container = m_Container.Key;
                                    for (int k = preloadIndex; k < preloadEnd; k++)
                                    {
                                        containers.Add((assetBundle.m_PreloadTable[k], container));
                                    }
                                }

                                obj = null;
                                asset.Name = assetBundle.m_Name;
                                exportable = ClassIDType.AssetBundle.CanExport();
                                break;
                            case ClassIDType.GameObject when ClassIDType.GameObject.CanParse():
                                var gameObject = new GameObject(objectReader);
                                obj = gameObject;
                                asset.Name = gameObject.m_Name;
                                exportable = ClassIDType.GameObject.CanExport();
                                break;
                            case ClassIDType.Shader when ClassIDType.Shader.CanParse():
                                asset.Name = objectReader.ReadAlignedString();
                                if (string.IsNullOrEmpty(asset.Name))
                                {
                                    // Do NOT run full SerializedShader parsing during map builds.
                                    // Individual shaders can exceed 100MB; the nested parse allocates
                                    // multi-GB of temporary structures and is what OOMs map builds
                                    // around multi-bundle blocks (e.g. after file ~3580).
                                    asset.Name = $"Shader #{objectReader.m_PathID}";
                                }

                                exportable = ClassIDType.Shader.CanExport();
                                break;
                            case ClassIDType.Animator when ClassIDType.Animator.CanParse():
                                var component = new PPtr<Object>(objectReader);
                                animators.Add((component, asset));
                                asset.Name = objectReader.type.ToString();
                                exportable = ClassIDType.Animator.CanExport();
                                break;
                            case ClassIDType.MiHoYoBinData when ClassIDType.MiHoYoBinData.CanParse():
                                var MiHoYoBinData = new MiHoYoBinData(objectReader);
                                obj = MiHoYoBinData;
                                asset.Name = objectReader.type.ToString();
                                exportable = ClassIDType.MiHoYoBinData.CanExport();
                                break;
                            case ClassIDType.IndexObject when ClassIDType.IndexObject.CanParse():
                                var indexObject = new IndexObject(objectReader);
                                obj = null;
                                foreach (var index in indexObject.AssetMap)
                                {
                                    mihoyoBinDataNames.Add((index.Value.Object, index.Key));
                                }
                                asset.Name = "IndexObject";
                                exportable = ClassIDType.IndexObject.CanExport();
                                break;
                            case ClassIDType.Font when ClassIDType.Font.CanExport():
                            case ClassIDType.Material when ClassIDType.Material.CanExport():
                            case ClassIDType.Texture when ClassIDType.Texture.CanExport():
                            case ClassIDType.Mesh when ClassIDType.Mesh.CanExport():
                            case ClassIDType.Sprite when ClassIDType.Sprite.CanExport():
                            case ClassIDType.TextAsset when ClassIDType.TextAsset.CanExport():
                            case ClassIDType.Texture2D when ClassIDType.Texture2D.CanExport():
                            case ClassIDType.VideoClip when ClassIDType.VideoClip.CanExport():
                            case ClassIDType.AudioClip when ClassIDType.AudioClip.CanExport():
                            case ClassIDType.AnimationClip when ClassIDType.AnimationClip.CanExport():
                                asset.Name = objectReader.ReadAlignedString();
                                exportable = true;
                                break;
                            case ClassIDType.MonoBehaviour when ClassIDType.MonoBehaviour.CanParse():
                                var monoBehaviour = new MonoBehaviour(objectReader);
                                asset.Name = String.IsNullOrWhiteSpace(monoBehaviour.Name) ? objectReader.type.ToString() : monoBehaviour.Name;
                                exportable = true;
                                break;
                            default:
                                asset.Name = objectReader.type.ToString();
                                exportable = !Minimal;
                                break;
                        }
                    }
                    catch (Exception e)
                    {
                        var sb = new StringBuilder();
                        sb.AppendLine("无法加载对象")
                            .AppendLine($"资源文件：{assetsFile.fileName}")
                            .AppendLine($"源路径：{assetsFile.originalPath}")
                            .AppendLine($"资源类型：{objectReader.type}")
                            .AppendLine($"路径 ID：{objectReader.m_PathID}")
                            .Append(e);
                        Logger.Error(sb.ToString());
                    }
                    if (obj != null)
                    {
                        objectAssetItemDic.Add(obj, asset);
                        assetsFile.AddObject(obj);
                    }
                    if (exportable)
                    {
                        // Hash only exportable entries. Skip multi-dozen-MB blobs (large
                        // shaders/meshes): streaming hash is correct but pointless for map
                        // identity when the raw payload dwarfs the rest of the entry.
                        const uint largeHashSkip = 16u * 1024 * 1024;
                        asset.Hash = hashSource.byteSize >= largeHashSkip
                            ? $"size:{hashSource.byteSize:x}"
                            : hashSource.GetHash();
                        matches.Add(asset);
                    }
                }
            }
            foreach ((var pptr, var asset) in animators)
            {
                if (pptr.TryGet<GameObject>(out var gameObject))
                {
                    asset.Name = gameObject.m_Name;
                }
            }
            foreach ((var pptr, var name) in mihoyoBinDataNames)
            {
                if (pptr.TryGet<MiHoYoBinData>(out var miHoYoBinData))
                {
                    var asset = objectAssetItemDic[miHoYoBinData];
                    if (int.TryParse(name, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hash))
                    {
                        asset.Name = name;
                        asset.Container = hash.ToString();
                    }
                    else asset.Name = $"BinFile #{asset.PathID}";
                }
            }
            foreach ((var pptr, var container) in containers)
            {
                if (pptr.TryGet(out var obj))
                {
                    objectAssetItemDic[obj].Container = container;
                }
            }

            assets.AddRange(matches.Where(x =>
            {
                var isMatchRegex = nameFilters.IsNullOrEmpty() || nameFilters.Any(y => y.IsMatch(x.Name));
                var isFilteredType = typeFilters.IsNullOrEmpty() || typeFilters.Contains(x.Type);
                var isContainerMatch = containerFilters.IsNullOrEmpty() || containerFilters.Any(y => y.IsMatch(x.Container));
                return isMatchRegex && isFilteredType && isContainerMatch;
            }));
        }

        public static string[] ParseAssetMap(string mapName, ExportListType mapType, ClassIDType[] typeFilter, Regex[] nameFilter, Regex[] containerFilter)
        {
            var matches = new HashSet<string>();

            switch (mapType)
            {
                case ExportListType.MessagePack:
                    {
                        using var stream = File.OpenRead(mapName);
                        var assetMap = MessagePackSerializer.Deserialize<AssetMap>(stream, MessagePackSerializerOptions.Standard.WithCompression(MessagePackCompression.Lz4BlockArray));
                        if (assetMap == null || !assetMap.GameType.IsGIGroup() || assetMap.AssetEntries == null)
                            throw new InvalidDataException("此资源索引不属于受支持的原神版本。");
                        foreach(var entry in assetMap.AssetEntries)
                        {
                            var isNameMatch = nameFilter.Length == 0 || nameFilter.Any(x => x.IsMatch(entry.Name));
                            var isContainerMatch = containerFilter.Length == 0 || containerFilter.Any(x => x.IsMatch(entry.Container));
                            var isTypeMatch = typeFilter.Length == 0 || typeFilter.Any(x => x == entry.Type);
                            if (isNameMatch && isContainerMatch && isTypeMatch)
                            {
                                matches.Add(entry.Source);
                            }
                        }
                    }

                    break;
                case ExportListType.XML:
                    {
                        using var stream = File.OpenRead(mapName);
                        using var reader = XmlReader.Create(stream);
                        reader.ReadToFollowing("Assets");
                        reader.ReadToFollowing("Asset");
                        do
                        {
                            reader.ReadToFollowing("Name");
                            var name = reader.ReadInnerXml();

                            var isNameMatch = nameFilter.Length == 0 || nameFilter.Any(x => x.IsMatch(name));

                            reader.ReadToFollowing("Container");
                            var container = reader.ReadInnerXml();

                            var isContainerMatch = containerFilter.Length == 0 || containerFilter.Any(x => x.IsMatch(container));

                            reader.ReadToFollowing("Type");
                            var type = reader.ReadInnerXml();

                            var isTypeMatch = typeFilter.Length == 0 || typeFilter.Any(x => x.ToString().Equals(type, StringComparison.OrdinalIgnoreCase));

                            reader.ReadToFollowing("PathID");
                            var pathID = reader.ReadInnerXml();

                            reader.ReadToFollowing("Source");
                            var source = reader.ReadInnerXml();

                            if (isNameMatch && isContainerMatch && isTypeMatch)
                            {
                                matches.Add(source);
                            }

                            reader.ReadEndElement();
                        } while (reader.ReadToNextSibling("Asset"));
                    }

                    break;
                case ExportListType.JSON:
                    {
                        using var stream = File.OpenRead(mapName);
                        using var file = new StreamReader(stream);
                        using var reader = new JsonTextReader(file);

                        var serializer = new JsonSerializer() { Formatting = Newtonsoft.Json.Formatting.Indented };
                        serializer.Converters.Add(new StringEnumConverter());

                        var entries = serializer.Deserialize<List<AssetEntry>>(reader);
                        foreach (var entry in entries)
                        {
                            var isNameMatch = nameFilter.Length == 0 || nameFilter.Any(x => x.IsMatch(entry.Name));
                            var isContainerMatch = containerFilter.Length == 0 || containerFilter.Any(x => x.IsMatch(entry.Container));
                            var isTypeMatch = typeFilter.Length == 0 || typeFilter.Any(x => x == entry.Type);
                            if (isNameMatch && isContainerMatch && isTypeMatch)
                            {
                                matches.Add(entry.Source);
                            }
                        }
                    }

                    break;
            }

            return matches.ToArray();
        }

        private static void UpdateContainers(List<AssetEntry> assets, Game game)
        {
            if (game.Type.IsGISubGroup() && assets.Count > 0)
            {
                Logger.Info("正在更新容器路径…");
                foreach (var asset in assets)
                {
                    if (int.TryParse(asset.Container, out var value))
                    {
                        var last = unchecked((uint)value);
                        var name = Path.GetFileNameWithoutExtension(asset.Source);
                        if (uint.TryParse(name, out var id))
                        {
                            var path = ResourceIndex.GetContainer(id, last);
                            if (!string.IsNullOrEmpty(path))
                            {
                                asset.Container = path;
                                if (asset.Type == ClassIDType.MiHoYoBinData)
                                {
                                    asset.Name = Path.GetFileNameWithoutExtension(path);
                                }
                            }
                        }
                    }
                }
                Logger.Info("更新完成。");
            }
        }

        private static Task ExportAssetsMap(List<AssetEntry> toExportAssets, Game game, string name, string savePath, ExportListType exportListType)
        {
            return Task.Run(() =>
            {
                Thread.CurrentThread.CurrentCulture = new CultureInfo("en-US");

                Progress.Reset();

                string filename = string.Empty;
                if (exportListType.Equals(ExportListType.None))
                {
                    Logger.Info($"未选择索引导出格式，已跳过。");
                }
                else
                {
                    if (exportListType.HasFlag(ExportListType.XML))
                    {
                        filename = Path.Combine(savePath, $"{name}.xml");
                        var xmlSettings = new XmlWriterSettings() { Indent = true };
                        using XmlWriter writer = XmlWriter.Create(filename, xmlSettings);
                        writer.WriteStartDocument();
                        writer.WriteStartElement("Assets");
                        writer.WriteAttributeString("filename", filename);
                        writer.WriteAttributeString("createdAt", DateTime.UtcNow.ToString("s"));
                        foreach (var asset in toExportAssets)
                        {
                            writer.WriteStartElement("Asset");
                            writer.WriteElementString("Name", asset.Name);
                            writer.WriteElementString("Container", asset.Container);
                            writer.WriteStartElement("Type");
                            writer.WriteAttributeString("id", ((int)asset.Type).ToString());
                            writer.WriteValue(asset.Type.ToString());
                            writer.WriteEndElement();
                            writer.WriteElementString("PathID", asset.PathID.ToString());
                            writer.WriteElementString("Source", asset.Source);
                            writer.WriteEndElement();
                        }
                        writer.WriteEndElement();
                        writer.WriteEndDocument();
                    }
                    if (exportListType.HasFlag(ExportListType.JSON))
                    {
                        filename = Path.Combine(savePath, $"{name}.json");
                        using StreamWriter file = File.CreateText(filename);
                        var serializer = new JsonSerializer() { Formatting = Newtonsoft.Json.Formatting.Indented };
                        serializer.Converters.Add(new StringEnumConverter());
                        serializer.Serialize(file, new
                        {
                            GameType = game.Type,
                            AssetEntries = toExportAssets
                        });
                    }
                    if (exportListType.HasFlag(ExportListType.MessagePack))
                    {
                        filename = Path.Combine(savePath, $"{name}.map");
                        using var file = File.Create(filename);
                        var assetMap = new AssetMap
                        {
                            GameType = game.Type,
                            AssetEntries = toExportAssets
                        };
                        MessagePackSerializer.Serialize(file, assetMap, MessagePackSerializerOptions.Standard.WithCompression(MessagePackCompression.Lz4BlockArray));
                    }

                    Logger.Info($"资源索引生成完成，共 {toExportAssets.Count} 个资源。");
                }
            });
        }
        public static async Task BuildBoth(string[] files, string mapName, string baseFolder, Game game, string savePath, ExportListType exportListType, ClassIDType[] typeFilters = null, Regex[] nameFilters = null, Regex[] containerFilters = null)
        {
            Logger.Info($"正在生成资源索引与 CAB 依赖索引…");
            try
            {
                CABMap.Clear();
                Progress.Reset();
                var collision = 0;
                BaseFolder = baseFolder;
                assetsManager.Game = game;

                if (game.Type.IsGISubGroup() || exportListType.HasFlag(ExportListType.JSON))
                {
                    var assets = new List<AssetEntry>();
                    ForEachLoadedBundle(files, file =>
                    {
                        BuildCABMap(file, ref collision);
                        BuildAssetMap(file, assets, typeFilters, nameFilters, containerFilters);
                    });
                    UpdateContainers(assets, game);
                    DumpCABMap(mapName);
                    Logger.Info($"索引生成成功，发现 {collision} 处冲突。");
                    await ExportAssetsMap(assets, game, mapName, savePath, exportListType);
                }
                else
                {
                    // Stream asset entries while still collecting CAB map in memory (small).
                    await Task.Run(() =>
                    {
                        Thread.CurrentThread.CurrentCulture = new CultureInfo("en-US");
                        Directory.CreateDirectory(savePath);

                        var entryCount = 0L;
                        var mpOptions = MessagePackSerializerOptions.Standard;
                        string tempEntriesPath = null;
                        FileStream tempEntries = null;
                        XmlWriter xmlWriter = null;
                        string mapPath = null;

                        try
                        {
                            if (exportListType.HasFlag(ExportListType.MessagePack))
                            {
                                tempEntriesPath = Path.Combine(Path.GetTempPath(), $"animestudio-map-{Guid.NewGuid():N}.tmp");
                                tempEntries = new FileStream(tempEntriesPath, FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 64, FileOptions.SequentialScan);
                                mapPath = Path.Combine(savePath, $"{mapName}.map");
                            }
                            if (exportListType.HasFlag(ExportListType.XML))
                            {
                                var xmlPath = Path.Combine(savePath, $"{mapName}.xml");
                                xmlWriter = XmlWriter.Create(xmlPath, new XmlWriterSettings { Indent = true });
                                xmlWriter.WriteStartDocument();
                                xmlWriter.WriteStartElement("Assets");
                                xmlWriter.WriteAttributeString("filename", xmlPath);
                                xmlWriter.WriteAttributeString("createdAt", DateTime.UtcNow.ToString("s"));
                            }

                            var batch = new List<AssetEntry>(256);
                            ForEachLoadedBundle(files, file =>
                            {
                                BuildCABMap(file, ref collision);
                                batch.Clear();
                                BuildAssetMap(file, batch, typeFilters, nameFilters, containerFilters);
                                foreach (var asset in batch)
                                {
                                    entryCount++;
                                    if (tempEntries != null)
                                    {
                                        MessagePackSerializer.Serialize(tempEntries, asset, mpOptions);
                                    }
                                    if (xmlWriter != null)
                                    {
                                        xmlWriter.WriteStartElement("Asset");
                                        xmlWriter.WriteElementString("Name", asset.Name);
                                        xmlWriter.WriteElementString("Container", asset.Container);
                                        xmlWriter.WriteStartElement("Type");
                                        xmlWriter.WriteAttributeString("id", ((int)asset.Type).ToString());
                                        xmlWriter.WriteValue(asset.Type.ToString());
                                        xmlWriter.WriteEndElement();
                                        xmlWriter.WriteElementString("PathID", asset.PathID.ToString());
                                        xmlWriter.WriteElementString("Source", asset.Source);
                                        xmlWriter.WriteEndElement();
                                    }
                                }
                            });

                            DumpCABMap(mapName);

                            if (xmlWriter != null)
                            {
                                xmlWriter.WriteEndElement();
                                xmlWriter.WriteEndDocument();
                                xmlWriter.Flush();
                            }

                            if (tempEntries != null)
                            {
                                tempEntries.Flush();
                                tempEntries.Dispose();
                                tempEntries = null;

                                using var output = new FileStream(mapPath, FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 64);
                                var header = new ArrayBufferWriter<byte>(16);
                                var writer = new MessagePackWriter(header);
                                writer.WriteArrayHeader(2);
                                writer.Write((int)game.Type);
                                if (entryCount > int.MaxValue)
                                {
                                    throw new InvalidOperationException($"资源索引包含 {entryCount} 个条目，超出 MessagePack 数组的数量限制。");
                                }
                                writer.WriteArrayHeader((int)entryCount);
                                writer.Flush();
                                output.Write(header.WrittenSpan);

                                using (var input = new FileStream(tempEntriesPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 64, FileOptions.SequentialScan | FileOptions.DeleteOnClose))
                                {
                                    input.CopyTo(output);
                                }
                                tempEntriesPath = null;
                            }

                            Logger.Info($"索引生成成功，发现 {collision} 处冲突。");
                            if (!exportListType.Equals(ExportListType.None))
                            {
                                Logger.Info($"资源索引生成完成，共 {entryCount} 个资源。");
                            }
                        }
                        finally
                        {
                            xmlWriter?.Dispose();
                            tempEntries?.Dispose();
                            if (tempEntriesPath != null && File.Exists(tempEntriesPath))
                            {
                                try { File.Delete(tempEntriesPath); } catch { /* best-effort */ }
                            }
                        }
                    });
                }
            }
            catch (Exception e)
            {
                Logger.Warning($"索引生成失败：{e}");
            }
        }
    }
}

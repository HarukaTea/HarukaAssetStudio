using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Globalization;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using System.Text;
using MessagePack;
using System.Threading.Tasks;

namespace HarukaStudio
{
    public static class AssetsHelper
    {
        public const string MapName = "Maps";

        public static bool Minimal = true;
        public static int CABMapCount => CABMap.Count;
        private static FileInfo cabMapSource;
        public static string CurrentCABMapName => Path.GetFileNameWithoutExtension(cabMapSource?.Name) ?? string.Empty;

        private static Dictionary<string, Entry> CABMap = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        private static Lazy<ILookup<string, string>> cabNamesByPath = IndexCABPaths(CABMap);
        private static readonly Dictionary<string, HashSet<long>> Offsets = new(StringComparer.OrdinalIgnoreCase);
        private static AssetsManager assetsManager = new AssetsManager() { Silent = true, SkipProcess = true, ResolveDependencies = false };
        private static readonly Lock mapBuildLock = new();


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
            Logger.Verbose($"Found {mapNames.Length} CABMaps under Maps folder");
            return mapNames;
        }

        public static void Clear()
        {
            SetCABMap(null, string.Empty, new(StringComparer.OrdinalIgnoreCase));
            assetsManager.SpecifyUnityVersion = string.Empty;

            Logger.Verbose("Cleared AssetsHelper successfully !!");
        }

        public static void ClearOffsets()
        {
            Offsets.Clear();
            Logger.Verbose("Cleared cached offsets");
        }

        // CAB offsets refer to the full stream. Legacy maps and selections may
        // identify that stream by any one of its physical .splitN files.
        private static string CabSourcePath(string path) => ImportHelper.GetLogicalPath(Path.GetFullPath(path));

        public static bool TryGet(string path, out long[] offsets)
        {
            if (Offsets.Count > 0 && Offsets.TryGetValue(CabSourcePath(path), out var list) && list.Count > 0)
            {
                Logger.Verbose($"Found {list.Count} offsets for {path}.");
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
                    var fullPath = entry.Path;
                    Logger.Verbose($"Found {cab} in {fullPath}.");
                    if (!paths.Contains(fullPath))
                    {
                        if (!Offsets.TryGetValue(fullPath, out var offsets))
                            Offsets.Add(fullPath, offsets = new());
                        offsets.Add(entry.Offset);
                        Logger.Verbose($"Added {fullPath} to Offsets, at offset {entry.Offset}");
                    }
                    foreach (var dep in entry.Dependencies)
                    {
                        if (cabs.Add(dep)) work.Enqueue(dep);
                    }
                }
            }
        }

        public static bool FindCAB(string path, out HashSet<string> cabs)
        {
            if (CABMap.Count == 0)
            {
                cabs = new(StringComparer.OrdinalIgnoreCase);
                return false;
            }
            var fullPath = CabSourcePath(path);
            cabs = cabNamesByPath.Value[fullPath].ToHashSet(StringComparer.OrdinalIgnoreCase);
            Logger.Verbose($"Found {cabs.Count} CAB entries for {fullPath}.");
            return cabs.Count != 0;
        }

        public static string[] ProcessFiles(string[] files_list)
        {
            // Explicit inputs must always load in full, even if they were dependencies in a prior batch.
            Offsets.Clear();
            var files = files_list.Select(CabSourcePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var cabs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in files)
            {
                Offsets.Add(file, new());
                if (FindCAB(file, out var roots)) cabs.UnionWith(roots);
            }
            AddCABOffsetsFast(files, cabs);
            Logger.Verbose($"Loading {files.Count} original files in full and {Offsets.Count - files.Count} dependencies from cached offsets.");
            return Offsets.Keys.ToArray();
        }

        public static string[] ProcessDependencies(string[] files)
        {
            if (CABMap.Count == 0)
            {
                Logger.Warning("CABMap is not build, skip resolving dependencies...");
            }
            else
            {
                Logger.Info("Resolving Dependencies...");
                files = ProcessFiles(files);
            }
            return files;
        }

        public static void BuildCABMap(string[] files, string mapName, string baseFolder, Game game, CancellationToken cancellationToken = default)
            => BuildMaps(files, mapName, baseFolder, game, null, ExportListType.None, null, null, null, cancellationToken);

        /// <summary>
        /// Walk input files and invoke <paramref name="process"/> each time a bundle has been
        /// loaded. For multi-bundle blocks (multi-bundle .block) this fires once per inner bundle
        /// so callers can flush map entries and release streams before the next bundle loads.
        /// </summary>
        private static void ForEachLoadedBundle(string[] files, Action<string> process, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (files.Length == 0) return;
            var toReadFile = ImportHelper.ProcessingSplitFiles(files.ToList());

            var filesList = new List<string>(toReadFile);
            for (int i = 0; i < filesList.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var file = filesList[i];
                var processedViaCallback = false;
                int errorsBeforeScan = Logger.CurrentThreadErrors;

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
                    assetsManager.ClearLoadedAssets();
                    // Multi-bundle blocks decompress LOH buffers per inner bundle. Without an
                    // explicit gen-2 collection those buffers stay alive until a later GC,
                    // and memory usage grows across hundreds of inner bundles.
                    GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false, compacting: false);
                };

                try
                {
                    using var registration = cancellationToken.Register(assetsManager.tokenSource.Cancel);
                    assetsManager.LoadFiles(new[] { file }, mergeSplitAssets: false);
                }
                finally
                {
                    assetsManager.AfterBundleLoaded = null;
                }

                // Process loose files and complete archives after all sibling references are available.
                if (!cancellationToken.IsCancellationRequested && assetsManager.assetsFileList.Count > 0)
                {
                    process(file);
                    processedViaCallback = true;
                }

                cancellationToken.ThrowIfCancellationRequested();
                if (Logger.CurrentThreadErrors != errorsBeforeScan)
                    throw new InvalidDataException($"Failed to build map while reading {file}.");
                var msg = processedViaCallback
                    ? $"Processed {Path.GetFileName(file)}"
                    : $"Removed {Path.GetFileName(file)}, no assets found";
                Logger.Info($"[{i + 1}/{filesList.Count}] {msg}");
                Progress.Report(i + 1, filesList.Count);
                assetsManager.Clear();

                // Large multi-bundle blocks (multi-bundle .block) allocate many LOH streams per file.
                // A periodic gen-2 collection keeps the working set from ratcheting up across
                // thousands of files until the OS OOM-kills the process.
                if ((i + 1) % 32 == 0)
                {
                    GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false, compacting: false);
                }
            }
        }

        private static void WriteCABMap(Stream output, string baseFolder, Dictionary<string, Entry> entries)
        {
            using var writer = new BinaryWriter(output);
            writer.Write(baseFolder);
            writer.Write(entries.Count);
            foreach (var (name, entry) in entries.OrderBy(pair => pair.Key))
            {
                writer.Write(name);
                writer.Write(entry.Path);
                writer.Write(entry.Offset);
                writer.Write(entry.Dependencies.Count);
                foreach (var dependency in entry.Dependencies) writer.Write(dependency);
            }
        }

        public static bool LoadCABMapInternal(string mapName) =>
            LoadCABMap(Path.Combine(MapName, $"{mapName}.bin"));

        public static bool EnsureCABMap(string nameOrPath)
        {
            if (string.IsNullOrWhiteSpace(nameOrPath)) return false;
            var path = nameOrPath.Trim();
            if (Path.GetFileName(path) == path && !File.Exists(path))
            {
                if (!path.EndsWith(".bin", StringComparison.OrdinalIgnoreCase)) path += ".bin";
                path = Path.Combine(MapName, path);
            }
            return LoadCABMap(path, reuse: true);
        }

        public static bool LoadCABMap(string path) => LoadCABMap(path, reuse: false);

        private static bool LoadCABMap(string path, bool reuse)
        {
            try
            {
                var source = new FileInfo(path);
                using var fs = source.OpenRead();
                if (reuse && cabMapSource != null &&
                    string.Equals(source.FullName, cabMapSource.FullName, StringComparison.OrdinalIgnoreCase) &&
                    source.Length == cabMapSource.Length && source.LastWriteTimeUtc == cabMapSource.LastWriteTimeUtc)
                    return true;

                Logger.Info($"Loading {source.Name}...");
                using var reader = new BinaryReader(fs);
                ParseCABMap(reader, source);
                Logger.Info($"Loaded {source.Name} with {CABMap.Count} entries.");
                return true;
            }
            catch (Exception e)
            {
                Logger.Warning($"{path} was not loaded, {e}");
                return false;
            }
        }

        private static Lazy<ILookup<string, string>> IndexCABPaths(Dictionary<string, Entry> entries)
            => new(() => entries.ToLookup(pair => pair.Value.Path,
                pair => pair.Key, StringComparer.OrdinalIgnoreCase));

        private static void SetCABMap(FileInfo source, string baseFolder, Dictionary<string, Entry> entries)
        {
            // The on-disk map can contain relative or absolute paths. Resolve each distinct
            // spelling once, before publishing the new map or discarding the previous offsets.
            if (source != null)
            {
                var root = Path.GetFullPath(baseFolder);
                var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var entry in entries.Values)
                {
                    if (string.IsNullOrWhiteSpace(entry.Path))
                        throw new InvalidDataException("Missing file path in CABMap.");
                    if (!paths.TryGetValue(entry.Path, out var fullPath))
                        paths[entry.Path] = fullPath = ImportHelper.GetLogicalPath(Path.GetFullPath(entry.Path, root));
                    entry.Path = fullPath;
                }
            }
            // Capture the file metadata now, before a later load can replace the same path.
            source?.Refresh();
            cabMapSource = source;
            CABMap = entries;
            cabNamesByPath = IndexCABPaths(entries);
            Offsets.Clear();
        }

        private static void ParseCABMap(BinaryReader reader, FileInfo source)
        {
            var baseFolder = reader.ReadString();
            var entries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
            var count = reader.ReadInt32();
            if (count < 0) throw new InvalidDataException("Invalid CAB entry count.");
            for (int i = 0; i < count; i++)
            {
                var cab = reader.ReadString();
                var path = reader.ReadString();
                var offset = reader.ReadInt64();
                var depCount = reader.ReadInt32();
                if (offset < 0 || depCount < 0)
                    throw new InvalidDataException($"Invalid offset or dependency count for {cab}.");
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
                entries.Add(cab, entry);
            }
            if (reader.BaseStream.Position != reader.BaseStream.Length)
                throw new InvalidDataException("Unexpected trailing data in CABMap.");
            SetCABMap(source, baseFolder, entries);
        } 

        public static Task BuildAssetMap(string[] files, string mapName, Game game, string savePath, ExportListType exportListType, ClassIDType[] typeFilters = null, Regex[] nameFilters = null, Regex[] containerFilters = null, CancellationToken cancellationToken = default)
            => Task.Run(() => BuildMaps(files, mapName, null, game, savePath, exportListType, typeFilters, nameFilters, containerFilters, cancellationToken), cancellationToken);

        public static Task BuildBoth(string[] files, string mapName, string baseFolder, Game game, string savePath, ExportListType exportListType, ClassIDType[] typeFilters = null, Regex[] nameFilters = null, Regex[] containerFilters = null, CancellationToken cancellationToken = default)
            => Task.Run(() => BuildMaps(files, mapName, baseFolder, game, savePath, exportListType, typeFilters, nameFilters, containerFilters, cancellationToken), cancellationToken);

        private static void BuildMaps(string[] files, string mapName, string baseFolder, Game game, string savePath, ExportListType formats,
            ClassIDType[] typeFilters, Regex[] nameFilters, Regex[] containerFilters, CancellationToken cancellationToken)
        {
            using var build = mapBuildLock.EnterScope();
            cancellationToken.ThrowIfCancellationRequested();
            const ExportListType supported = ExportListType.XML | ExportListType.JSON | ExportListType.MessagePack;
            if (savePath != null && (formats == ExportListType.None || (formats & ~supported) != 0))
                throw new ArgumentException("Select at least one supported AssetMap format.", nameof(formats));
            var cabs = baseFolder == null ? null : new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
            var assets = savePath == null ? null : new List<AssetEntry>();
            int collisions = 0;
            assetsManager.Game = game;
            assetsManager.WaitForArchiveSiblings = assets != null;
            Progress.Reset();
            try
            {
                ForEachLoadedBundle(files, file =>
                {
                    if (cancellationToken.IsCancellationRequested) return;
                    if (cabs != null)
                    {
                        var path = Path.GetRelativePath(baseFolder, file);
                        foreach (var cab in assetsManager.assetsFileList)
                        {
                            var entry = new Entry { Path = path, Offset = cab.offset, Dependencies = cab.m_Externals.Select(x => x.fileName).ToList() };
                            if (!cabs.TryAdd(cab.fileName, entry)) collisions++;
                        }
                    }
                    if (assets != null)
                        BuildAssetMap(file, assets, typeFilters, nameFilters, containerFilters, cancellationToken);
                }, cancellationToken);
            }
            finally
            {
                assetsManager.WaitForArchiveSiblings = false;
                assetsManager.Clear();
            }
            cancellationToken.ThrowIfCancellationRequested();

            var pending = new List<(string Temporary, string Destination)>();
            void Stage(string path, Action<Stream> write)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var directory = Path.GetDirectoryName(Path.GetFullPath(path));
                Directory.CreateDirectory(directory);
                var temporary = Path.Combine(directory, Path.GetRandomFileName());
                using var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                pending.Add((temporary, path));
                write(stream);
            }

            try
            {
                var cabPath = Path.Combine(MapName, mapName + ".bin");
                if (cabs != null)
                    Stage(cabPath, stream => WriteCABMap(stream, baseFolder, cabs));
                var map = new AssetMap { GameType = game.Type, AssetEntries = assets };
                if (formats.HasFlag(ExportListType.XML))
                {
                    var path = Path.Combine(savePath, mapName + ".xml");
                    Stage(path, stream => WriteXmlMap(stream, path, map, cancellationToken));
                }
                if (formats.HasFlag(ExportListType.JSON))
                {
                    Stage(Path.Combine(savePath, mapName + ".json"), stream =>
                    {
                        using var writer = new StreamWriter(stream);
                        var serializer = new JsonSerializer { Formatting = Newtonsoft.Json.Formatting.Indented };
                        serializer.Converters.Add(new StringEnumConverter());
                        serializer.Serialize(writer, map);
                    });
                }
                if (formats.HasFlag(ExportListType.MessagePack))
                    Stage(Path.Combine(savePath, mapName + ".map"), stream => MessagePackSerializer.Serialize(stream, map,
                        MessagePackSerializerOptions.Standard.WithCompression(MessagePackCompression.Lz4BlockArray), cancellationToken));

                cancellationToken.ThrowIfCancellationRequested();
                PublishMaps(pending, cancellationToken);
                if (cabs != null)
                {
                    SetCABMap(new FileInfo(cabPath), baseFolder, cabs);
                    Logger.Info($"Built the CABMap with {cabs.Count} entries and {collisions} collisions.");
                }
                if (assets != null) Logger.Info($"Built the AssetMap with {assets.Count} assets.");
            }
            finally
            {
                foreach (var (temporary, _) in pending) File.Delete(temporary);
            }
        }

        private static void PublishMaps(List<(string Temporary, string Destination)> pending, CancellationToken cancellationToken)
        {
            // CLI and desktop may publish the same output set concurrently.
            using var mutex = new Mutex(false, @"Local\HarukaGIStudio.MapPublication");
            try { mutex.WaitOne(); }
            catch (AbandonedMutexException) { /* This thread now owns the mutex. */ }
            var published = new Stack<(string Destination, string Backup)>(pending.Count);
            try
            {
                try
                {
                    foreach (var (temporary, destination) in pending)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        string backup = null;
                        if (File.Exists(destination))
                        {
                            backup = temporary + ".previous";
                            File.Replace(temporary, destination, backup);
                        }
                        else File.Move(temporary, destination);
                        published.Push((destination, backup));
                    }
                }
                catch
                {
                    foreach (var (destination, backup) in published)
                    {
                        try
                        {
                            if (backup == null) File.Delete(destination);
                            else File.Move(backup, destination, true);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            Logger.Error($"Could not roll back {destination}. Backup: {backup}", ex);
                        }
                    }
                    throw;
                }
                foreach (var (_, backup) in published)
                {
                    if (backup == null) continue;
                    try { File.Delete(backup); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    { Logger.Warning($"Could not remove map backup {backup}: {ex.Message}"); }
                }
            }
            finally { mutex.ReleaseMutex(); }
        }

        private static void BuildAssetMap(string file, List<AssetEntry> assets, ClassIDType[] typeFilters, Regex[] nameFilters, Regex[] containerFilters, CancellationToken cancellationToken)
        {
            using var paths = StringCache.BeginScope();
            var matches = new List<(AssetEntry Entry, Object Source)>();
            var containers = new ContainerReferences();
            var mihoyoBinDataNames = new List<(PPtr<Object>, string)>();
            var entriesByObject = new Dictionary<(SerializedFile File, long PathID), AssetEntry>();
            var animators = new List<(PPtr<Object>, AssetEntry)>();
            bool Selected(ClassIDType type) => typeFilters.IsNullOrEmpty() || typeFilters.Contains(type);
            foreach (var assetsFile in assetsManager.assetsFileList)
            {
                foreach (var objInfo in assetsFile.m_Objects)
                {
                    if (cancellationToken.IsCancellationRequested) return;
                    var type = SerializedFile.ResolveClassID(objInfo.classID);
                    // Containers and indexes supply metadata for other entries. Animator targets
                    // can be resolved on demand after all serialized files have been registered.
                    if (!Selected(type) && type is not (ClassIDType.AssetBundle or ClassIDType.ResourceManager)
                        && !(type == ClassIDType.IndexObject && Selected(ClassIDType.MiHoYoBinData))) continue;

                    var objectReader = new ObjectReader(assetsFile.reader, assetsFile, objInfo, assetsManager.Game);
                    var hashSource = new Object(objectReader);
                    var asset = new AssetEntry()
                    {
                        Source = file,
                        ArchiveEntry = assetsFile.ArchiveEntry,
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
                                containers.Add(assetBundle);

                                asset.Name = assetBundle.m_Name;
                                exportable = ClassIDType.AssetBundle.CanExport();
                                break;
                            case ClassIDType.ResourceManager when ClassIDType.ResourceManager.CanParse():
                                var resourceManager = new ResourceManager(objectReader);
                                containers.Add(resourceManager);
                                asset.Name = objectReader.type.ToString();
                                exportable = ClassIDType.ResourceManager.CanExport();
                                break;
                            case ClassIDType.GameObject when ClassIDType.GameObject.CanParse():
                                var gameObject = new GameObject(objectReader);
                                assetsFile.AddObject(gameObject);
                                asset.Name = gameObject.m_Name;
                                exportable = ClassIDType.GameObject.CanExport();
                                break;
                            case ClassIDType.Shader when ClassIDType.Shader.CanParse():
                                EditorExtension.ReadPrefabReferences(objectReader);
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
                                EditorExtension.ReadPrefabReferences(objectReader);
                                var component = new PPtr<Object>(objectReader);
                                animators.Add((component, asset));
                                asset.Name = objectReader.type.ToString();
                                exportable = ClassIDType.Animator.CanExport();
                                break;
                            case ClassIDType.MiHoYoBinData when ClassIDType.MiHoYoBinData.CanParse():
                                // IndexObject references need the file and PathID. Hash the payload only after filtering.
                                asset.Name = objectReader.type.ToString();
                                exportable = ClassIDType.MiHoYoBinData.CanExport();
                                break;
                            case ClassIDType.IndexObject when ClassIDType.IndexObject.CanParse():
                                var indexObject = new IndexObject(objectReader);
                                if (ClassIDType.MiHoYoBinData.CanParse())
                                {
                                    foreach (var index in indexObject.AssetMap)
                                        mihoyoBinDataNames.Add((index.Value.Object, index.Key));
                                }
                                asset.Name = "IndexObject";
                                exportable = ClassIDType.IndexObject.CanExport();
                                break;
                            case var _ when type.CanExport() && SerializedFile.HasNamedObjectHeader(type):
                                if (type.CanParse())
                                {
                                    EditorExtension.ReadPrefabReferences(objectReader);
                                    asset.Name = objectReader.ReadAlignedString();
                                }
                                else asset.Name = SerializedFile.ReadExportOnlyName(objectReader);
                                exportable = true;
                                break;
                            case ClassIDType.MonoBehaviour when ClassIDType.MonoBehaviour.CanParse():
                                var monoBehaviour = new MonoBehaviour(objectReader);
                                asset.Name = String.IsNullOrWhiteSpace(monoBehaviour.Name) ? objectReader.type.ToString() : monoBehaviour.Name;
                                exportable = ClassIDType.MonoBehaviour.CanExport();
                                break;
                            default:
                                asset.Name = objectReader.type.ToString();
                                // Minimal controls the default list. Explicitly requested components
                                // can still be exported as raw data without a specialized reader.
                                exportable = typeFilters.IsNullOrEmpty() ? !Minimal : type.CanExport();
                                break;
                        }
                    }
                    catch (Exception e)
                    {
                        var sb = new StringBuilder();
                        sb.AppendLine("Unable to load object")
                            .AppendLine($"Assets {assetsFile.fileName}")
                            .AppendLine($"Path {assetsFile.originalPath}")
                            .AppendLine($"Type {objectReader.type}")
                            .AppendLine($"PathID {objectReader.m_PathID}")
                            .Append(e);
                        Logger.Error(sb.ToString());
                    }
                    if (exportable && Selected(asset.Type))
                    {
                        entriesByObject[(assetsFile, asset.PathID)] = asset;
                        matches.Add((asset, hashSource));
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
                if (pptr.TryResolveTarget(out var owner, out var pathID)
                    && entriesByObject.TryGetValue((owner, pathID), out var asset)
                    && asset.Type == ClassIDType.MiHoYoBinData)
                {
                    if (int.TryParse(name, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hash))
                    {
                        asset.Name = name;
                        asset.Container = hash.ToString();
                    }
                    else asset.Name = $"BinFile #{asset.PathID}";
                }
            }
            foreach (var (key, container) in containers.Resolve())
            {
                if (entriesByObject.TryGetValue(key, out var target))
                {
                    target.Container = container;
                }
            }

            if (matches.Count > 0) UpdateContainers(matches, assetsManager.Game);
            foreach (var (entry, source) in matches)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!MatchesFilters(entry, typeFilters, nameFilters, containerFilters)) continue;
                entry.Hash = entry.Type switch
                {
                    ClassIDType.AudioClip when entry.Type.CanParse() => new AudioClip(source.reader).GetHash(),
                    ClassIDType.VideoClip when entry.Type.CanParse() => new VideoClip(source.reader).GetHash(),
                    _ => source.GetHash()
                };
                assets.Add(entry);
            }
        }

        private static bool MatchesFilters(AssetEntry entry, ClassIDType[] types, Regex[] names, Regex[] containers)
            => (types.IsNullOrEmpty() || types.Contains(entry.Type))
                && (names.IsNullOrEmpty() || names.Any(regex => regex.IsMatch(entry.Name ?? "")))
                && (containers.IsNullOrEmpty() || containers.Any(regex => regex.IsMatch(entry.Container ?? "")));

        public static string[] ParseAssetMap(string mapName, ExportListType mapType, ClassIDType[] typeFilter, Regex[] nameFilter, Regex[] containerFilter)
            => ReadAssetMapEntries(mapName, mapType, typeFilter, nameFilter, containerFilter)
                .Select(entry => entry.Source).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        public static IEnumerable<AssetEntry> ReadAssetMapEntries(string mapName, ExportListType mapType, ClassIDType[] typeFilter, Regex[] nameFilter, Regex[] containerFilter, GameType? expectedGame = null)
        {
            using var stream = File.OpenRead(mapName);
            using var xml = mapType == ExportListType.XML ? XmlReader.Create(stream) : null;
            IEnumerable<AssetEntry> entries;
            GameType game;
            if (xml != null)
            {
                game = ReadXmlGame(xml, expectedGame ?? GameType.GI);
                entries = ReadXmlEntries(xml);
            }
            else
            {
                var map = mapType switch
                {
                    ExportListType.JSON => ResourceMap.ReadJson(stream, legacyArrayGame: expectedGame ?? GameType.GI),
                    ExportListType.MessagePack => ResourceMap.ReadMessagePack(stream),
                    _ => throw new InvalidDataException("Select one AssetMap format to load.")
                };
                if (map?.AssetEntries == null || GameManager.GetGame(map.GameType) == null)
                    throw new InvalidDataException("Unsupported or invalid AssetMap.");
                game = map.GameType;
                entries = map.AssetEntries;
            }
            if (expectedGame.HasValue && game != expectedGame)
                throw new InvalidDataException($"This AssetMap requires --game {game}.");
            foreach (var entry in entries)
            {
                ResourceMap.ValidateEntry(entry);
                if (MatchesFilters(entry, typeFilter, nameFilter, containerFilter)) yield return entry;
            }
        }

        internal static GameType ReadXmlGame(XmlReader reader, GameType legacyGame)
        {
            reader.MoveToContent();
            var value = reader.GetAttribute("gameType");
            if (value == null) return legacyGame;
            if (!Enum.TryParse<GameType>(value, true, out var game) || GameManager.GetGame(game) == null)
                throw new InvalidDataException($"Unsupported AssetMap game: {value}.");
            return game;
        }

        internal static IEnumerable<AssetEntry> ReadXmlEntries(XmlReader reader)
        {
            // This iterator can be paused between entries. Keep its strings with the reader.
            string SharedPath(XElement element) => element == null ? null : reader.NameTable.Add(element.Value);
            bool empty = reader.IsEmptyElement;
            reader.ReadStartElement("Assets");
            while (!empty && reader.MoveToContent() == XmlNodeType.Element && reader.LocalName == "Asset")
            {
                var element = (XElement)XNode.ReadFrom(reader);
                yield return new AssetEntry
                {
                    Name = (string)element.Element("Name"), Container = SharedPath(element.Element("Container")),
                    Type = Enum.Parse<ClassIDType>((string)element.Element("Type"), true),
                    PathID = (long)element.Element("PathID"), Source = SharedPath(element.Element("Source")),
                    Hash = (string)element.Element("Hash"), Offset = (long?)element.Element("Offset") ?? -1,
                    ArchiveEntry = SharedPath(element.Element("ArchiveEntry"))
                };
            }
            if (!empty) reader.ReadEndElement();
            if (reader.MoveToContent() != XmlNodeType.None)
                throw new InvalidDataException("Unexpected data after AssetMap.");
        }

        private static void UpdateContainers(IEnumerable<(AssetEntry Entry, Object Source)> assets, Game game)
        {
            if (game.Type.IsGI())
            {
                Logger.Info("Updating Containers...");
                foreach (var (asset, source) in assets)
                {
                    if (int.TryParse(asset.Container, out var value))
                    {
                        var last = unchecked((uint)value);
                        var name = Path.GetFileNameWithoutExtension(source.assetsFile.originalPath ?? asset.Source);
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
                Logger.Info("Update complete.");
            }
        }

        public static void WriteXmlMap(Stream stream, string filename, AssetMap map, CancellationToken cancellationToken = default)
            => WriteXmlEntries(stream, filename, map.GameType, map.AssetEntries.Select(entry => (entry, (long?)null)), cancellationToken);

        // Standalone list exports have no staging step in BuildMaps. Publish only a complete XML document.
        public static void SaveXmlAssetList(string filename, GameType game, IEnumerable<(AssetEntry Entry, long? Size)> entries)
            => AtomicFile.Write(filename, stream => WriteXmlEntries(stream, filename, game, entries, default), overwrite: true);

        private static void WriteXmlEntries(Stream stream, string filename, GameType game,
            IEnumerable<(AssetEntry Entry, long? Size)> entries, CancellationToken cancellationToken)
        {
            // XML readers normalize literal CR and CRLF to LF. Preserve exact names and member paths.
            using var writer = XmlWriter.Create(stream, new XmlWriterSettings { Indent = true, NewLineHandling = NewLineHandling.Entitize });
            writer.WriteStartDocument();
            writer.WriteStartElement("Assets");
            writer.WriteAttributeString("filename", filename);
            writer.WriteAttributeString("createdAt", DateTime.UtcNow.ToString("s", CultureInfo.InvariantCulture));
            writer.WriteAttributeString("gameType", game.ToString());
            foreach (var (asset, size) in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                writer.WriteStartElement("Asset");
                writer.WriteElementString("Name", asset.Name);
                writer.WriteElementString("Container", asset.Container);
                writer.WriteStartElement("Type");
                writer.WriteAttributeString("id", XmlConvert.ToString((int)asset.Type));
                writer.WriteValue(asset.Type.ToString());
                writer.WriteEndElement();
                writer.WriteElementString("PathID", XmlConvert.ToString(asset.PathID));
                writer.WriteElementString("Source", asset.Source);
                if (asset.Hash != null) writer.WriteElementString("Hash", asset.Hash);
                if (asset.ArchiveEntry != null) writer.WriteElementString("ArchiveEntry", asset.ArchiveEntry);
                writer.WriteElementString("Offset", XmlConvert.ToString(asset.Offset));
                if (size.HasValue) writer.WriteElementString("Size", XmlConvert.ToString(size.Value));
                writer.WriteEndElement();
            }
            writer.WriteEndElement();
            writer.WriteEndDocument();
        }
    }
}

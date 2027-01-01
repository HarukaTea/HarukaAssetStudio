using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using static HarukaStudio.ImportHelper;

namespace HarukaStudio
{
    public class AssetsManager
    {
        public Game Game;
        public bool Silent = false;
        public bool SkipProcess = false;
        public bool ResolveDependencies = false;
        public string SpecifyUnityVersion;
        /// <summary>
        /// Invoked after each bundle/CAB group is loaded from a multi-bundle block.
        /// Used by map builders to process + release streams before the next bundle
        /// so peak RAM stays proportional to one bundle instead of the whole .block.
        /// </summary>
        public Action AfterBundleLoaded;
        internal bool WaitForArchiveSiblings;

        /// <summary>Number of cached resource streams (for map-builder flush decisions).</summary>
        public int ResourceFileCount => resourceFileReaders.Count;
        public CancellationTokenSource tokenSource = new CancellationTokenSource();
        public List<SerializedFile> assetsFileList = new List<SerializedFile>();

        private readonly Dictionary<string, SerializedFile> assetsByPath = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<SerializedFile>> assetsByName = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<FileIdentifier, SerializedFile> resolvedExternals = new();
        private readonly Dictionary<string, BinaryReader> resourceFileReaders = new(StringComparer.OrdinalIgnoreCase);
        internal readonly Dictionary<string, FileReader> uniqueArchiveResources = new(StringComparer.OrdinalIgnoreCase);
        private readonly OpenFilePool openFilePool = new();
        private readonly List<CachedArchive> cachedArchives = new();
        private readonly List<IDisposable> ownedBlockSources = new();
        private readonly object onDemandCacheGate = new();
        private readonly Object[] onDemandRing = new Object[256];
        private int onDemandRingIndex;

        internal void RememberOnDemandObject(Object obj)
        {
            if (obj == null) return;
            lock (onDemandCacheGate)
            {
                onDemandRing[onDemandRingIndex] = obj;
                onDemandRingIndex = (onDemandRingIndex + 1) % onDemandRing.Length;
            }
        }

        private void CacheArchiveResource(FileReader resource)
        {
            if (!resourceFileReaders.TryAdd(resource.FullPath, resource))
            {
                resource.Dispose();
                return;
            }
            // An archive URI may reference a resource in another CAB. Only an unambiguous name can be used there.
            if (!uniqueArchiveResources.TryAdd(resource.FileName, resource))
                uniqueArchiveResources[resource.FileName] = null;
        }

        internal BinaryReader GetCachedResource(string fullPath) => resourceFileReaders.GetValueOrDefault(fullPath);

        internal BinaryReader OpenResource(string fullPath)
        {
            if (resourceFileReaders.TryGetValue(fullPath, out var resource)) return resource;
            Stream stream;
            if (File.Exists(fullPath))
                stream = File.Open(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            else if (SplitFileStream.HasSplitParts(fullPath))
                stream = SplitFileStream.Open(fullPath);
            else
                return null;
            resource = new BinaryReader(stream);
            resourceFileReaders.Add(fullPath, resource);
            return resource;
        }

        internal List<string> importFiles = new List<string>();
        internal HashSet<string> importFilesHash = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        internal HashSet<string> noexistFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private void RegisterAssetFile(SerializedFile file)
        {
            assetsByPath.Add(file.fullName, file);
            assetsFileList.Add(file);
            if (!assetsByName.TryGetValue(file.fileName, out var files))
                assetsByName.Add(file.fileName, files = new());
            files.Add(file);
            resolvedExternals.Clear();
        }

        private static string ExternalPath(SerializedFile owner, FileIdentifier external)
        {
            string path = external.pathName;
            if (string.IsNullOrEmpty(path)) return null;
            var directory = Path.GetDirectoryName(owner.fullName);
            if (path.StartsWith("archive:/", StringComparison.OrdinalIgnoreCase))
            {
                path = path["archive:/".Length..].TrimStart('/', '\\');
                directory = owner.resourceRoot ?? directory;
            }
            try { return Path.GetFullPath(path, directory); }
            catch (ArgumentException) { return null; }
            catch (NotSupportedException) { return null; }
        }

        internal SerializedFile ResolveExternal(SerializedFile owner, FileIdentifier external)
        {
            if (!resolvedExternals.TryGetValue(external, out var result))
                resolvedExternals[external] = result = FindExternal(owner, external);
            return result;
        }

        private SerializedFile FindExternal(SerializedFile owner, FileIdentifier external)
        {
            if (string.IsNullOrEmpty(external.fileName) || !assetsByName.TryGetValue(external.fileName, out var files)) return null;
            if (files.Count == 1) return files[0];
            var path = ExternalPath(owner, external);
            if (path != null && assetsByPath.TryGetValue(path, out var exact)) return exact;
            var sibling = Path.Combine(Path.GetDirectoryName(owner.fullName), external.fileName);
            if (assetsByPath.TryGetValue(sibling, out var local)) return local;

            // Prefer a unique match within the bundle, then the block, then its enclosing archive.
            int best = 0;
            SerializedFile match = null;
            foreach (var file in files)
            {
                int scope;
                if (owner.resourceRoot != null && string.Equals(owner.resourceRoot, file.resourceRoot, StringComparison.OrdinalIgnoreCase)) scope = 3;
                else if (owner.originalPath != null && string.Equals(owner.originalPath, file.originalPath, StringComparison.OrdinalIgnoreCase)) scope = 2;
                else if (string.Equals(owner.SourcePath, file.SourcePath, StringComparison.OrdinalIgnoreCase)) scope = 1;
                else continue;
                if (scope > best)
                {
                    best = scope;
                    match = file;
                }
                else if (scope == best) match = null;
            }
            return match;
        }

        public class AssetFilterDataItem
        {
            public String Source { get; set; }
            public ClassIDType Type { get; set; }
            public String Name { get; set; }
            public long PathID { get; set; }
            public long Offset { get; set; } = -1;
            public string ArchiveEntry { get; set; }

            public static AssetFilterDataItem FromEntry(AssetEntry entry) => new()
            {
                Source = ImportHelper.GetLogicalPath(entry.Source), Type = entry.Type, Name = entry.Name, PathID = entry.PathID, Offset = entry.Offset,
                ArchiveEntry = entry.ArchiveEntry
            };

            public static List<AssetFilterDataItem> FromAvailableEntries(IReadOnlyList<AssetEntry> selected)
            {
                var available = selected.Select(entry => entry.Source).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)
                    .Where(source => ImportHelper.AssetFileExists(ImportHelper.GetLogicalPath(source)))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                return selected.Where(entry => entry.Source != null && available.Contains(entry.Source)).Select(FromEntry).ToList();
            }
        }

        public class AssetFilterData
        {
            public List<AssetFilterDataItem> Items { get; set; }

            public Func<Object, bool> CreateMatcher()
            {
                var infoMatcher = CreateInfoMatcher();
                return asset => infoMatcher(asset.assetsFile, asset.type, asset.m_PathID);
            }

            public Func<SerializedFile, ClassIDType, long, bool> CreateInfoMatcher()
            {
                if (Items.Count == 0) return (_, _, _) => true;
                var bySource = Items.GroupBy(x => Path.GetFullPath(x.Source), StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.GroupBy(x => x.ArchiveEntry?.Replace('\\', '/') ?? "", StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(group => group.Key, group => group.Select(x => (x.Offset, x.Type, x.PathID)).ToHashSet(),
                            StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
                return (file, type, pathID) =>
                {
                    if (!bySource.TryGetValue(file.SourcePath, out var members)) return false;
                    bool Matches(string member) => members.TryGetValue(member, out var entries) &&
                        (entries.Contains((file.offset, type, pathID)) || entries.Contains((-1L, type, pathID)));
                    return Matches("") || (file.ArchiveEntry != null && Matches(file.ArchiveEntry));
                };
            }
        }

        public AssetFilterData FilterData = new AssetFilterData { Items = new List<AssetFilterDataItem>() };

        public Dictionary<string, List<long>> OffsetData = new();

        public void LoadFiles(params string[] files)
        {
            LoadFiles(files, mergeSplitAssets: true);
        }

        public void LoadFolder(string path)
            => LoadFiles(Directory.GetFiles(path, "*.*", SearchOption.AllDirectories));

        /// <param name="mergeSplitAssets">
        /// Map builders pass false after preparing the selected split inputs once for the batch.
        /// </param>
        public void LoadFiles(string[] files, bool mergeSplitAssets)
        {
            var previousLogSilence = Logger.Silent;
            var previousProgressSilence = Progress.Silent;
            if (Silent)
            {
                Logger.Silent = true;
                Progress.Silent = true;
            }

            try
            {
                var inputs = mergeSplitAssets ? ProcessingSplitFiles(files.ToList()) : files;
                Load(ResolveDependencies ? AssetsHelper.ProcessDependencies(inputs) : inputs);
            }
            catch
            {
                ClearLoadedAssets();
                OffsetData.Clear();
                throw;
            }
            finally
            {
                importFiles.Clear();
                importFilesHash.Clear();
                noexistFiles.Clear();
                AssetsHelper.ClearOffsets();
                if (Silent)
                {
                    Logger.Silent = previousLogSilence;
                    Progress.Silent = previousProgressSilence;
                }
            }
        }

        private void Load(string[] files)
        {
            int firstNewFile = assetsFileList.Count;
            foreach (var file in files)
            {
                Logger.Verbose($"caching {file} path and name to filter out duplicates");
                if (importFilesHash.Add(Path.GetFullPath(file))) importFiles.Add(file);
            }

            Progress.Reset();
            //use a for loop because list size can change
            for (var i = 0; i < importFiles.Count; i++)
            {
                try
                {
                    LoadFile(importFiles[i]);
                }
                catch (OperationCanceledException)
                {
                    Logger.Info("Loading files has been aborted !!");
                    break;
                }
                catch (Exception e)
                {
                    Logger.Error($"Error while loading file {importFiles[i]}", e);
                }
                Progress.Report(i + 1, importFiles.Count);
                if (tokenSource.IsCancellationRequested)
                {
                    Logger.Info("Loading files has been aborted !!");
                    break;
                }
            }

            if (!SkipProcess)
            {
                ReadAssets(firstNewFile);
                ProcessAssets();
            }
        }

        private void LoadFile(string fullName)
        {

            var reader = new FileReader(fullName);
            LoadFile(reader);
        }

        private void LoadFile(FileReader reader, string archivePath = null, string resourceRoot = null, string originalPath = null)
        {
            OffsetData.Clear();
            if (FilterData.Items.Count > 0)
            {
                var key = reader.FileName;

                if (!OffsetData.TryGetValue(key, out var existingList))
                    existingList = new List<long>();

                var set = new HashSet<long>();
                if (existingList != null)
                    foreach (var off in existingList)
                        set.Add(off);

                foreach (var item in FilterData.Items)
                {
                    if (string.IsNullOrEmpty(item.Source))
                        continue;

                    var itemFileName = Path.GetFileName(item.Source);
                    if (!item.Source.Equals(key, StringComparison.OrdinalIgnoreCase) && !itemFileName.Equals(key, StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (item.Offset >= 0)
                        set.Add(item.Offset);
                    else
                        if (AssetsHelper.TryGet(item.Source, out var offsets) && offsets.Length > 0)
                        foreach (var off in offsets)
                            set.Add(off);
                }

                OffsetData[key] = set.ToList();
            }

            switch (reader.FileType)
            {
                case FileType.AssetsFile:
                    if (archivePath == null) LoadAssetsFile(reader);
                    else LoadAssetsFromMemory(reader, originalPath ?? reader.FullPath, resourceRoot, archivePath: archivePath);
                    break;
                case FileType.BundleFile:
                    LoadGameBlockFile(reader, originalPath, archivePath: archivePath,
                        cacheMember: archivePath != null && WaitForArchiveSiblings);
                    break;
                case FileType.WebFile:
                    LoadWebFile(reader, archivePath ?? reader.FullPath);
                    break;
                case FileType.GZipFile:
                    LoadFile(DecompressGZip(reader), archivePath, resourceRoot, originalPath);
                    break;
                case FileType.BrotliFile:
                    LoadFile(DecompressBrotli(reader), archivePath, resourceRoot, originalPath);
                    break;
                case FileType.ZipFile:
                    LoadZipFile(reader, archivePath ?? reader.FullPath);
                    break;
                case FileType.BlkFile when Game is Blk:
                case var type when MihoyoBlockFile.CanLoad(type, Game):
                    LoadBlockFile(reader, originalPath, archivePath);
                    break;
                case FileType.MhyFile when Game is Mhy:
                    LoadGameBlockFile(reader, originalPath, archivePath: archivePath);
                    break;
                case FileType.ResourceFile when archivePath != null:
                    CacheArchiveResource(reader);
                    break;
                default:
                    reader.Dispose();
                    break;
            }
        }

        private void LoadAssetsFile(FileReader reader)
        {
            if (!assetsByPath.TryGetValue(reader.FullPath, out var assetsFile))
            {
                Logger.Info($"Loading {reader.FullPath}");
                try
                {
                    assetsFile = new SerializedFile(reader, this);
                    CheckStrippedVersion(assetsFile);
                    RegisterAssetFile(assetsFile);
                }
                catch (Exception e)
                {
                    Logger.Error($"Error while reading assets file {reader.FullPath}", e);
                    reader.Dispose();
                    return;
                }
            }
            else
            {
                Logger.Info($"Skipping {reader.FullPath}");
                reader.Dispose();
            }

            // The previous load may have skipped dependency resolution or had missing files.
            if (ResolveDependencies)
            {
                try { QueueDependencies(assetsFile); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    Logger.Error($"Error locating dependencies of {assetsFile.fullName}", e);
                }
            }
        }

        private void QueueDependencies(SerializedFile owner)
        {
            var directory = Path.GetDirectoryName(owner.fullName);
            var prefix = Path.EndsInDirectorySeparator(directory) ? directory : directory + Path.DirectorySeparatorChar;
            foreach (var external in owner.m_Externals)
            {
                var name = external.fileName;
                if (string.IsNullOrEmpty(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) continue;
                var path = ExternalPath(owner, external);
                if (path == null || !path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || !AssetFileExists(path))
                    path = Path.Combine(directory, name);
                if (importFilesHash.Contains(path) || noexistFiles.Contains(path)) continue;
                if (!AssetFileExists(path))
                {
                    using var matches = FindAssetFiles(directory, name).GetEnumerator();
                    if (!matches.MoveNext()) { noexistFiles.Add(path); continue; }
                    var match = matches.Current;
                    if (matches.MoveNext()) { noexistFiles.Add(path); continue; }
                    path = match;
                }
                if (importFilesHash.Add(path)) importFiles.Add(path);
            }
        }

        private void LoadAssetsFromMemory(FileReader reader, string originalPath, string resourceRoot, string unityVersion = null, long originalOffset = 0, string archivePath = null)
        {
            unityVersion = ResolveUnityVersionHint(originalPath, unityVersion);
            Logger.Verbose($"Loading asset file {reader.FileName} from {originalPath}, Unity {unityVersion}, at offset 0x{originalOffset:X8}.");
            if (!assetsByPath.ContainsKey(reader.FullPath))
            {
                try
                {
                    var assetsFile = new SerializedFile(reader, this);
                    assetsFile.originalPath = originalPath;
                    assetsFile.archivePath = archivePath;
                    if (archivePath != null)
                        assetsFile.ArchiveEntry = Path.GetRelativePath(archivePath, reader.FullPath).Replace('\\', '/');
                    assetsFile.resourceRoot = resourceRoot;
                    assetsFile.offset = originalOffset;
                    if (!string.IsNullOrEmpty(unityVersion) && (assetsFile.header.m_Version < SerializedFileFormatVersion.Unknown_7 || assetsFile.IsVersionStripped || assetsFile.unityVersion == "0.0.0"))
                    {
                        assetsFile.SetVersion(unityVersion);
                    }
                    CheckStrippedVersion(assetsFile);
                    RegisterAssetFile(assetsFile);
                }
                catch (Exception e)
                {
                    Logger.Error($"Error reading asset file {reader.FullPath} from {Path.GetFileName(originalPath)}", e);
                    CacheArchiveResource(reader);
                }
            }
            else
            {
                Logger.Info($"Skipping {originalPath} ({reader.FileName})");
                reader.Dispose();
            }
        }

        private string ResolveUnityVersionHint(string originalPath, string unityVersion)
        {
            if (!string.IsNullOrEmpty(unityVersion) && unityVersion != "0.0.0")
            {
                return unityVersion;
            }

            if (!string.IsNullOrEmpty(SpecifyUnityVersion))
            {
                return SpecifyUnityVersion;
            }

            return unityVersion;
        }

        private void LoadWebFile(FileReader reader, string archivePath)
        {
            Logger.Info("Loading " + reader.FullPath);
            try
            {
                // Read directly into the logical member's buffer, without retaining copies of each part.
                LoadArchiveEntries(reader, archivePath, WebFile.ReadDirectory(reader),
                    entry => entry.path, entry => entry.size, (entry, buffer) =>
                    {
                        reader.Position = entry.offset;
                        reader.BaseStream.CopyTo(buffer, entry.size);
                    }, originalPath: reader.FullPath);
            }
            catch (Exception e)
            {
                Logger.Error($"Error while reading web file {reader.FullPath}", e);
            }
            finally
            {
                reader.Dispose();
            }
        }

        private void LoadZipFile(FileReader reader, string archivePath)
        {
            Logger.Info("Loading " + reader.FileName);
            try
            {
                using var archive = new ZipArchive(reader.BaseStream, ZipArchiveMode.Read);
                LoadArchiveEntries(reader, archivePath, archive.Entries.Where(entry => entry.Name.Length > 0),
                    entry => entry.FullName, entry => entry.Length, (entry, buffer) =>
                    {
                        using var input = entry.Open();
                        input.CopyTo(buffer, entry.Length);
                    });
            }
            catch (Exception e)
            {
                Logger.Error($"Error while reading zip file {reader.FileName}", e);
            }
            finally
            {
                reader.Dispose();
            }
        }

        private void LoadArchiveEntries<T>(FileReader reader, string archivePath, IEnumerable<T> entries,
            Func<T, string> path, Func<T, long> length, Action<T, Stream> copy, string originalPath = null) where T : class
        {
            int PartIndex(T part) =>
                int.Parse(Path.GetExtension(path(part)).AsSpan(6), System.Globalization.CultureInfo.InvariantCulture);

            // AssetMap generation retains sibling streams until the enclosing archive is complete.
            long memoryBudget = BlockCache.Shared.Capacity;
            var groups = entries.GroupBy(entry => GetLogicalPath(path(entry).Replace('\\', '/')), StringComparer.OrdinalIgnoreCase);
            foreach (var group in groups)
            {
                if (tokenSource.IsCancellationRequested) break;
                try
                {
                    // As on disk, prefer a complete file over any leftover split parts.
                    var whole = group.SingleOrDefault(entry => !IsSplitPart(path(entry)));
                    T[] parts = whole != null ? [whole] : group.OrderBy(PartIndex).ToArray();
                    if (whole == null)
                    {
                        for (int i = 0; i < parts.Length; i++)
                        {
                            if (PartIndex(parts[i]) != i)
                                throw new InvalidDataException($"Missing or duplicate split part {i} for {group.Key}.");
                        }
                    }

                    var fullName = StreamFile.EntryPath(reader.FullPath, group.Key);
                    long size = parts.Sum(length);
                    var buffer = WaitForArchiveSiblings && size > memoryBudget
                        ? StreamFile.OpenTemporary() : StreamFile.CreateBuffer(size);
                    if (WaitForArchiveSiblings && buffer is MemoryStream) memoryBudget -= size;
                    try
                    {
                        foreach (var part in parts) copy(part, buffer);
                        buffer.Position = 0;
                        LoadFile(new FileReader(fullName, buffer), archivePath, reader.FullPath, originalPath);
                    }
                    catch
                    {
                        buffer.Dispose();
                        throw;
                    }
                }
                catch (Exception e)
                {
                    Logger.Error($"Error while reading archive entry {group.Key} from {reader.FileName}", e);
                }
            }
        }

        private void LoadBlockFile(FileReader reader, string originalPath = null, string archivePath = null)
        {
            Logger.Info("Loading " + reader.FullPath);
            try
            {
                bool isDiskBacked = archivePath == null && reader.CanReopenFromDisk;
                OffsetStream stream;
                IBlockSource blockSource = null;
                if (MihoyoBlockFile.IsContainer(reader.FileType))
                {
                    stream = new OffsetStream(reader.BaseStream, reader.Position);
                    if (isDiskBacked)
                    {
                        blockSource = new FileBlockSource(openFilePool, reader.FullPath);
                        ownedBlockSources.Add(blockSource);
                    }
                }
                else
                {
                    var (dataOffset, xorpad) = BlkUtils.ExtractKey(reader, (Blk)Game);
                    stream = new XORStream(reader.BaseStream, dataOffset, xorpad);
                    if (isDiskBacked)
                    {
                        blockSource = new BlkBlockSource(openFilePool, reader.FullPath, dataOffset, xorpad);
                        ownedBlockSources.Add(blockSource);
                    }
                }
                var sourcePath = originalPath ?? reader.FullPath;

                Progress.Reset();
                using (stream)
                {
                    var total = stream.Length;

                    OffsetData.TryGetValue(reader.FileName, out var manualOffsets);
                    IEnumerable<long> offsetsEnumerable = stream.GetOffsets(reader.FullPath);

                    int idx = 0;
                    int? manualTotal = (manualOffsets != null && manualOffsets.Count > 0) ? manualOffsets.Count : (int?)null;
                    foreach (var offset in offsetsEnumerable)
                    {
                        if (tokenSource.IsCancellationRequested) break;
                        var name = offset.ToString("X8");
                        Logger.Verbose($"Loading Block {name}");

                        var dummyPath = Path.Combine(reader.FullPath, name);
                        var subReader = new FileReader(dummyPath, stream, true);
                        LoadGameBlockFile(subReader, sourcePath, offset, false, archivePath, blockSource, offset);

                        if (manualTotal.HasValue)
                            Progress.Report(idx + 1, manualTotal.Value);
                        else
                            Progress.Report((int)offset, (int)total);
                        idx++;
                    }
                }
                
            }
            catch (Exception e)
            {
                Logger.Error($"Error while reading block file {reader.FileName}", e);
            }
            finally
            {
                reader.Dispose();
            }
        }
        private void LoadGameBlockFile(FileReader reader, string originalPath = null, long originalOffset = 0, bool log = true, string archivePath = null, IBlockSource blockSource = null, long blockSourceBaseOffset = 0, bool cacheMember = false)
        {
            if (log)
            {
                Logger.Info("Loading " + reader.FullPath);
            }
            try
            {
                if (cacheMember)
                {
                    // Keep the member stream, not a decompressed copy of every CAB in the archive.
                    blockSource = new StreamBlockSource(reader.BaseStream, ownsStream: false);
                    ownedBlockSources.Add(blockSource);
                }
                else if (blockSource == null && archivePath == null && reader.CanReopenFromDisk)
                {
                    blockSource = new FileBlockSource(openFilePool, reader.FullPath);
                    ownedBlockSources.Add(blockSource);
                    blockSourceBaseOffset = 0;
                }

                BundleFile.Header header;
                List<StreamFile> fileList;
                CachedArchive archive = null;

                switch (reader.FileType)
                {
                    case FileType.BundleFile:
                        {
                            var bundle = new BundleFile(reader, Game, blockSource, blockSourceBaseOffset);
                            header = bundle.m_Header;
                            fileList = bundle.fileList;
                            archive = bundle.Archive;
                            break;
                        }
                    case FileType.MhyFile:
                        {
                            var mhy = new MhyFile(reader, (Mhy)Game, blockSource, blockSourceBaseOffset);
                            header = mhy.m_Header;
                            fileList = mhy.fileList;
                            archive = mhy.Archive;
                            break;
                        }
                    case var type when MihoyoBlockFile.CanLoad(type, Game):
                        {
                            var blockFile = new MihoyoBlockFile(reader, blockSource, blockSourceBaseOffset);
                            header = blockFile.m_Header;
                            fileList = blockFile.fileList;
                            archive = blockFile.Archive;
                            break;
                        }
                    default:
                        throw new Exception("Unsupported game block file type");
                }

                if (archive != null)
                {
                    cachedArchives.Add(archive);
                }

                Logger.Verbose($"file total size: {header.size:X8}");
                int firstAsset = assetsFileList.Count;
                foreach (var innerFile in fileList)
                {
                    var dummyPath = StreamFile.EntryPath(reader.FullPath, innerFile.path);
                    var cabReader = new FileReader(dummyPath, innerFile.stream);
                    if (cabReader.FileType == FileType.AssetsFile)
                    {
                        LoadAssetsFromMemory(cabReader, originalPath ?? reader.FullPath, reader.FullPath, header.unityRevision, originalOffset, archivePath);
                    }
                    else
                    {
                        Logger.Verbose("Caching resource stream");
                        CacheArchiveResource(cabReader);
                    }
                }

                // PathIDs are unique within a serialized file, not across CABs in a bundle.
                // Keep the existing single-CAB identity even when the bundle has sidecar resources.
                if (archivePath == null && assetsFileList.Count - firstAsset > 1)
                {
                    for (int i = firstAsset; i < assetsFileList.Count; i++)
                    {
                        var file = assetsFileList[i];
                        file.ArchiveEntry = Path.GetRelativePath(file.SourcePath, file.fullName).Replace('\\', '/');
                    }
                }
            }
            catch (Exception e)
            {
                var str = $"Error while reading file {reader.FullPath}";
                if (originalPath != null)
                {
                    str += $" from {Path.GetFileName(originalPath)}";
                }
                Logger.Error(str, e);
            }
            finally
            {
                if (cacheMember) ownedBlockSources.Add(reader);
                else reader.Dispose();
                // A later sibling may supply a container, a referenced object or external media.
                if (archivePath == null || !WaitForArchiveSiblings) AfterBundleLoaded?.Invoke();
            }
        }

        public void CheckStrippedVersion(SerializedFile assetsFile)
        {

            if (assetsFile.IsVersionStripped && string.IsNullOrEmpty(SpecifyUnityVersion))
            {
                throw new Exception("The Unity version has been stripped, please set the version in the options");
            }
            if (!string.IsNullOrEmpty(SpecifyUnityVersion))
            {
                assetsFile.SetVersion(SpecifyUnityVersion);
            }
        }

        /// <summary>
        /// Dispose loaded streams, evict cached archive blocks, and release lookup indexes.
        /// </summary>
        public void ClearLoadedAssets()
        {
            Logger.Verbose("Cleaning loaded assets...");

            foreach (var assetsFile in assetsFileList)
            {
                assetsFile.ClearObjects();
                assetsFile.reader.Close();
            }
            assetsFileList.Clear();

            foreach (var resourceFileReader in resourceFileReaders)
            {
                resourceFileReader.Value.Close();
            }
            resourceFileReaders.Clear();
            uniqueArchiveResources.Clear();

            foreach (var archive in cachedArchives)
            {
                archive.Dispose();
            }
            cachedArchives.Clear();

            foreach (var source in ownedBlockSources)
            {
                source.Dispose();
            }
            ownedBlockSources.Clear();
            openFilePool.CloseAll();

            lock (onDemandCacheGate)
            {
                Array.Clear(onDemandRing, 0, onDemandRing.Length);
                onDemandRingIndex = 0;
            }

            assetsByPath.Clear();
            assetsByName.Clear();
            resolvedExternals.Clear();
        }

        public void Clear()
        {
            Logger.Verbose("Cleaning up...");

            ClearLoadedAssets();
            OffsetData.Clear();

            ResetCancellation();
        }

        public void ResetCancellation()
        {
            tokenSource.Dispose();
            tokenSource = new CancellationTokenSource();
        }

        private void ReadAssets(int firstNewFile)
        {
            Logger.Info("Read assets...");

            var newFiles = assetsFileList.Skip(firstNewFile).ToList();
            var progressCount = newFiles.Sum(x => x.m_Objects.Count);
            int i = 0;
            Progress.Reset();
            foreach (var assetsFile in newFiles)
            {
                foreach (var objectInfo in assetsFile.m_Objects)
                {
                    if (tokenSource.IsCancellationRequested)
                    {
                        Logger.Info("Reading assets has been cancelled !!");
                        return;
                    }

                    // Keep only structural scene/container objects resident; heavy payloads
                    // (Mesh, Texture2D, AnimationClip, TextAsset, MiHoYoBinData, Shader, etc.)
                    // are materialized on demand via SerializedFile.TryGetObject.
                    var type = SerializedFile.ResolveClassID(objectInfo.classID);
                    if (SerializedFile.IsKeptType(type))
                    {
                        var obj = assetsFile.CreateObject(objectInfo);
                        if (obj != null)
                        {
                            assetsFile.AddObject(obj);
                        }
                    }

                    Progress.Report(++i, progressCount);
                }
            }
        }

        private void ProcessAssets()
        {
            Logger.Info("Process Assets...");

            foreach (var assetsFile in assetsFileList)
            {
                foreach (var obj in assetsFile.Objects)
                {
                    if (tokenSource.IsCancellationRequested)
                    {
                        Logger.Info("Processing assets has been cancelled !!");
                        return;
                    }
                    if (obj is GameObject m_GameObject)
                    {
                        Logger.Verbose($"Reading {m_GameObject.m_Components.Count} components for GameObject {m_GameObject.m_PathID} in {m_GameObject.assetsFile.fileName}.");
                        foreach (var pptr in m_GameObject.m_Components)
                        {
                            if (pptr.TryGetKept<Component>(out var m_Component))
                            {
                                switch (m_Component)
                                {
                                    case Transform m_Transform:
                                        Logger.Verbose($"Linking Transform {m_Transform.m_PathID} in {m_Transform.assetsFile.fileName} to its GameObject.");
                                        m_GameObject.m_Transform = m_Transform;
                                        break;
                                    case MeshRenderer m_MeshRenderer:
                                        Logger.Verbose($"Linking MeshRenderer {m_MeshRenderer.m_PathID} in {m_MeshRenderer.assetsFile.fileName} to its GameObject.");
                                        m_GameObject.m_MeshRenderer = m_MeshRenderer;
                                        break;
                                    case MeshFilter m_MeshFilter:
                                        Logger.Verbose($"Linking MeshFilter {m_MeshFilter.m_PathID} in {m_MeshFilter.assetsFile.fileName} to its GameObject.");
                                        m_GameObject.m_MeshFilter = m_MeshFilter;
                                        break;
                                    case SkinnedMeshRenderer m_SkinnedMeshRenderer:
                                        Logger.Verbose($"Linking SkinnedMeshRenderer {m_SkinnedMeshRenderer.m_PathID} in {m_SkinnedMeshRenderer.assetsFile.fileName} to its GameObject.");
                                        m_GameObject.m_SkinnedMeshRenderer = m_SkinnedMeshRenderer;
                                        break;
                                    case Animator m_Animator:
                                        Logger.Verbose($"Linking Animator {m_Animator.m_PathID} in {m_Animator.assetsFile.fileName} to its GameObject.");
                                        m_GameObject.m_Animator = m_Animator;
                                        break;
                                    case Animation m_Animation:
                                        Logger.Verbose($"Linking Animation {m_Animation.m_PathID} in {m_Animation.assetsFile.fileName} to its GameObject.");
                                        m_GameObject.m_Animation = m_Animation;
                                        break;
                                }
                            }
                        }
                    }
                    else if (obj is SpriteAtlas m_SpriteAtlas)
                    {
                        if (m_SpriteAtlas.m_RenderDataMap.Count > 0)
                        {
                            Logger.Verbose($"Registering {m_SpriteAtlas.m_PackedSprites.Count} sprites in SpriteAtlas {m_SpriteAtlas.m_PathID} from {m_SpriteAtlas.assetsFile.fileName}.");
                            foreach (var m_PackedSprite in m_SpriteAtlas.m_PackedSprites)
                            {
                                if (m_PackedSprite.TryResolveTarget(out var spriteFile, out var spritePathID))
                                {
                                    spriteFile.RegisterSpriteAtlasLink(spritePathID, m_SpriteAtlas);
                                }
                            }
                        }
                    }
                }
            }
        }
    }
}

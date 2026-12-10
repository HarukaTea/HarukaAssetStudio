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
        internal bool WaitForArchiveMedia;

        /// <summary>Number of cached resource streams (for map-builder flush decisions).</summary>
        public int ResourceFileCount => resourceFileReaders.Count;
        public CancellationTokenSource tokenSource = new CancellationTokenSource();
        public List<SerializedFile> assetsFileList = new List<SerializedFile>();

        private readonly Dictionary<string, SerializedFile> assetsByPath = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<SerializedFile>> assetsByName = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<FileIdentifier, SerializedFile> resolvedExternals = new();
        private readonly Dictionary<string, BinaryReader> resourceFileReaders = new(StringComparer.OrdinalIgnoreCase);
        internal readonly Dictionary<string, FileReader> uniqueArchiveResources = new(StringComparer.OrdinalIgnoreCase);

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

        internal BinaryReader OpenResource(string fullPath)
        {
            if (resourceFileReaders.TryGetValue(fullPath, out var resource)) return resource;
            if (!File.Exists(fullPath)) return null;
            resource = new BinaryReader(File.OpenRead(fullPath));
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
                Source = entry.Source, Type = entry.Type, Name = entry.Name, PathID = entry.PathID, Offset = entry.Offset,
                ArchiveEntry = entry.ArchiveEntry
            };
        }

        public class AssetFilterData
        {
            public List<AssetFilterDataItem> Items { get; set; }

            public Func<Object, bool> CreateMatcher()
            {
                if (Items.Count == 0) return _ => true;
                var bySource = Items.GroupBy(x => Path.GetFullPath(x.Source), StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.GroupBy(x => x.ArchiveEntry ?? "", StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(group => group.Key, group => group.Select(x => (x.Offset, x.Type, x.PathID)).ToHashSet(),
                            StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
                return asset =>
                {
                    var file = asset.assetsFile;
                    if (!bySource.TryGetValue(file.SourcePath, out var members)) return false;
                    bool Matches(string member) => members.TryGetValue(member, out var entries) &&
                        (entries.Contains((file.offset, asset.type, asset.m_PathID)) || entries.Contains((-1L, asset.type, asset.m_PathID)));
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

        /// <param name="mergeSplitAssets">
        /// Map builders pass false after preparing the selected split inputs once for the batch.
        /// </param>
        public void LoadFiles(string[] files, bool mergeSplitAssets)
            => LoadFiles(files, mergeSplitAssets, ResolveDependencies);

        public void LoadFolder(string path)
            => LoadFiles(Directory.GetFiles(path, "*.*", SearchOption.AllDirectories), true, false);

        private void LoadFiles(string[] files, bool mergeSplitAssets, bool resolveDependencies)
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
                Load(resolveDependencies ? AssetsHelper.ProcessDependencies(inputs) : inputs);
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
                LoadFile(importFiles[i]);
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

        private void LoadFile(FileReader reader, string archivePath = null, string resourceRoot = null)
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
                    else LoadAssetsFromMemory(reader, reader.FullPath, resourceRoot, archivePath: archivePath);
                    break;
                case FileType.BundleFile:
                    LoadGameBlockFile(reader, archivePath: archivePath);
                    break;
                case FileType.WebFile:
                    LoadWebFile(reader, archivePath ?? reader.FullPath);
                    break;
                case FileType.GZipFile:
                    LoadFile(DecompressGZip(reader), archivePath, resourceRoot);
                    break;
                case FileType.BrotliFile:
                    LoadFile(DecompressBrotli(reader), archivePath, resourceRoot);
                    break;
                case FileType.ZipFile:
                    LoadZipFile(reader, archivePath ?? reader.FullPath);
                    break;
                case FileType.BlkFile when Game is Blk:
                case FileType.Blb3File when Game is Blk:
                case FileType.HygFile when Game.Type == GameType.Planet:
                    LoadBlockFile(reader, archivePath: archivePath);
                    break;
                case FileType.MhyFile when Game is Mhy:
                    LoadGameBlockFile(reader, archivePath: archivePath);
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
            if (!assetsByPath.ContainsKey(reader.FullPath))
            {
                Logger.Info($"Loading {reader.FullPath}");
                try
                {
                    var assetsFile = new SerializedFile(reader, this);
                    CheckStrippedVersion(assetsFile);
                    RegisterAssetFile(assetsFile);
                }
                catch (Exception e)
                {
                    Logger.Error($"Error while reading assets file {reader.FullPath}", e);
                    reader.Dispose();
                    return;
                }
                if (ResolveDependencies)
                {
                    try { QueueDependencies(assetsByPath[reader.FullPath]); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        Logger.Error($"Error locating dependencies of {reader.FullPath}", e);
                    }
                }
            }
            else
            {
                Logger.Info($"Skipping {reader.FullPath}");
                reader.Dispose();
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
                if (path == null || !path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
                    path = Path.Combine(directory, name);
                if (importFilesHash.Contains(path) || noexistFiles.Contains(path)) continue;
                if (!File.Exists(path))
                {
                    using var matches = Directory.EnumerateFiles(directory, name, SearchOption.AllDirectories).GetEnumerator();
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
                var webFile = new WebFile(reader);
                foreach (var file in webFile.fileList)
                {
                    var dummyPath = StreamFile.EntryPath(reader.FullPath, file.path);
                    var subReader = new FileReader(dummyPath, file.stream);
                    switch (subReader.FileType)
                    {
                        case FileType.AssetsFile:
                            LoadAssetsFromMemory(subReader, reader.FullPath, reader.FullPath, archivePath: archivePath);
                            break;
                        case FileType.BundleFile:
                            LoadGameBlockFile(subReader, reader.FullPath, archivePath: archivePath);
                            break;
                        case FileType.Blb3File when Game is Blk:
                        case FileType.HygFile when Game.Type == GameType.Planet:
                            LoadBlockFile(subReader, reader.FullPath, archivePath);
                            break;
                        case FileType.WebFile:
                            LoadWebFile(subReader, archivePath);
                            break;
                        case FileType.ResourceFile:
                            Logger.Verbose("Caching resource stream");
                            CacheArchiveResource(subReader);
                            break;
                        default:
                            subReader.Dispose();
                            break;
                    }
                }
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
                var groups = archive.Entries.Where(entry => entry.Name.Length > 0)
                    .ToLookup(entry =>
                    {
                        var name = entry.FullName.Replace('\\', '/');
                        return IsSplitPart(name) ? name[..name.LastIndexOf('.')] : name;
                    }, StringComparer.OrdinalIgnoreCase);

                foreach (var group in groups)
                {
                    try
                    {
                        static int PartIndex(ZipArchiveEntry part) =>
                            int.Parse(Path.GetExtension(part.Name).AsSpan(6), System.Globalization.CultureInfo.InvariantCulture);
                        var parts = group.Where(entry => IsSplitPart(entry.Name)).OrderBy(PartIndex).ToArray();
                        for (int i = 0; i < parts.Length; i++)
                        {
                            if (PartIndex(parts[i]) != i)
                                throw new InvalidDataException($"Missing or duplicate ZIP split part {i} for {group.Key}.");
                        }
                        if (parts.Length == 0) parts = [group.Single()];
                        var fullName = StreamFile.EntryPath(reader.FullPath, group.Key);
                        var buffer = StreamFile.CreateBuffer(parts.Sum(part => part.Length));
                        try
                        {
                            foreach (var part in parts)
                            {
                                using var input = part.Open();
                                input.CopyTo(buffer, part.Length);
                            }
                            buffer.Position = 0;
                            var entryReader = new FileReader(fullName, buffer);
                            LoadFile(entryReader, archivePath, reader.FullPath);
                        }
                        catch
                        {
                            buffer.Dispose();
                            throw;
                        }
                    }
                    catch (Exception e)
                    {
                        Logger.Error($"Error while reading ZIP entry {group.Key} from {reader.FileName}", e);
                    }
                }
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
        private void LoadBlockFile(FileReader reader, string originalPath = null, string archivePath = null)
        {
            Logger.Info("Loading " + reader.FullPath);
            try
            {
                var stream = reader.FileType is FileType.Blb3File or FileType.HygFile
                    ? new OffsetStream(reader.BaseStream, reader.Position)
                    : BlkUtils.Decrypt(reader, (Blk)Game);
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
                        LoadGameBlockFile(subReader, sourcePath, offset, false, archivePath);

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
        private void LoadGameBlockFile(FileReader reader, string originalPath = null, long originalOffset = 0, bool log = true, string archivePath = null)
        {
            if (log)
            {
                Logger.Info("Loading " + reader.FullPath);
            }
            try
            {
                dynamic file = null;

                switch (reader.FileType)
                {
                    case FileType.BundleFile:
                        file = new BundleFile(reader, Game);
                        break;
                    case FileType.MhyFile:
                        file = new MhyFile(reader, (Mhy)Game);
                        break;
                    case FileType.Blb3File:
                        file = new Blb3File(reader);
                        break;
                    case FileType.HygFile when Game.Type == GameType.Planet:
                        file = new HygFile(reader);
                        break;
                }

                if (file == null)
                    throw new Exception("Unsupported game block file type");

                Logger.Verbose($"file total size: {(long)file.m_Header.size:X8}");
                foreach (var innerFile in file.fileList)
                {
                    var dummyPath = StreamFile.EntryPath(reader.FullPath, (string)innerFile.path);
                    var cabReader = new FileReader(dummyPath, innerFile.stream);
                    if (cabReader.FileType == FileType.AssetsFile)
                    {
                        LoadAssetsFromMemory(cabReader, originalPath ?? reader.FullPath, reader.FullPath, file.m_Header.unityRevision, originalOffset, archivePath);
                    }
                    else
                    {
                        Logger.Verbose("Caching resource stream");
                        CacheArchiveResource(cabReader);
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
                reader.Dispose();
                if (AfterBundleLoaded != null)
                {
                    // A sibling in the enclosing archive may provide the clip or its external bytes later.
                    bool waiting = archivePath != null && WaitForArchiveMedia && (ResourceFileCount > 0 ||
                        assetsFileList.Exists(file => file.m_Objects.Exists(obj =>
                            obj.classID is (int)ClassIDType.AudioClip or (int)ClassIDType.VideoClip)));
                    if (!waiting) AfterBundleLoaded();
                }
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
        /// Dispose loaded streams and release their lookup indexes.
        /// </summary>
        public void ClearLoadedAssets()
        {
            Logger.Verbose("Cleaning loaded assets...");

            foreach (var assetsFile in assetsFileList)
            {
                assetsFile.Objects.Clear();
                assetsFile.ObjectsDic.Clear();
                assetsFile.reader.Close();
            }
            assetsFileList.Clear();

            foreach (var resourceFileReader in resourceFileReaders)
            {
                resourceFileReader.Value.Close();
            }
            resourceFileReaders.Clear();
            uniqueArchiveResources.Clear();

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

            var newFiles = assetsFileList.Skip(firstNewFile);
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
                    var objectReader = new ObjectReader(assetsFile.reader, assetsFile, objectInfo, Game);
                    try
                    {
                        Object obj = objectReader.type switch
                        {
                            ClassIDType.Animation when ClassIDType.Animation.CanParse() => new Animation(objectReader),
                            ClassIDType.AnimationClip when ClassIDType.AnimationClip.CanParse() => new AnimationClip(objectReader),
                            ClassIDType.Animator when ClassIDType.Animator.CanParse() => new Animator(objectReader),
                            ClassIDType.AnimatorController when ClassIDType.AnimatorController.CanParse() => new AnimatorController(objectReader),
                            ClassIDType.AnimatorOverrideController when ClassIDType.AnimatorOverrideController.CanParse() => new AnimatorOverrideController(objectReader),
                            ClassIDType.AssetBundle when ClassIDType.AssetBundle.CanParse() => new AssetBundle(objectReader),
                            ClassIDType.AudioClip when ClassIDType.AudioClip.CanParse() => new AudioClip(objectReader),
                            ClassIDType.Avatar when ClassIDType.Avatar.CanParse() => new Avatar(objectReader),
                            ClassIDType.Font when ClassIDType.Font.CanParse() => new Font(objectReader),
                            ClassIDType.GameObject when ClassIDType.GameObject.CanParse() => new GameObject(objectReader),
                            ClassIDType.IndexObject when ClassIDType.IndexObject.CanParse() => new IndexObject(objectReader),
                            ClassIDType.Material when ClassIDType.Material.CanParse() => new Material(objectReader),
                            ClassIDType.Mesh when ClassIDType.Mesh.CanParse() => new Mesh(objectReader),
                            ClassIDType.MeshFilter when ClassIDType.MeshFilter.CanParse() => new MeshFilter(objectReader),
                            ClassIDType.MeshRenderer when ClassIDType.MeshRenderer.CanParse() => new MeshRenderer(objectReader),
                            ClassIDType.MiHoYoBinData when ClassIDType.MiHoYoBinData.CanParse() => new MiHoYoBinData(objectReader),
                            ClassIDType.MonoBehaviour when ClassIDType.MonoBehaviour.CanParse() => new MonoBehaviour(objectReader),
                            ClassIDType.MonoScript when ClassIDType.MonoScript.CanParse() => new MonoScript(objectReader),
                            ClassIDType.MovieTexture when ClassIDType.MovieTexture.CanParse() => new MovieTexture(objectReader),
                            ClassIDType.PlayerSettings when ClassIDType.PlayerSettings.CanParse() => new PlayerSettings(objectReader),
                            ClassIDType.RectTransform when ClassIDType.RectTransform.CanParse() => new RectTransform(objectReader),
                            ClassIDType.Shader when ClassIDType.Shader.CanParse() => new Shader(objectReader),
                            ClassIDType.SkinnedMeshRenderer when ClassIDType.SkinnedMeshRenderer.CanParse() => new SkinnedMeshRenderer(objectReader),
                            ClassIDType.Sprite when ClassIDType.Sprite.CanParse() => new Sprite(objectReader),
                            ClassIDType.SpriteAtlas when ClassIDType.SpriteAtlas.CanParse() => new SpriteAtlas(objectReader),
                            ClassIDType.TextAsset when ClassIDType.TextAsset.CanParse() => new TextAsset(objectReader),
                            ClassIDType.Texture2D when ClassIDType.Texture2D.CanParse() => new Texture2D(objectReader),
                            ClassIDType.Transform when ClassIDType.Transform.CanParse() => new Transform(objectReader),
                            ClassIDType.VideoClip when ClassIDType.VideoClip.CanParse() => new VideoClip(objectReader),
                            ClassIDType.ResourceManager when ClassIDType.ResourceManager.CanParse() => new ResourceManager(objectReader),
                            _ => new Object(objectReader),
                        };
                        assetsFile.AddObject(obj);
                    }
                    catch (Exception e)
                    {
                        var sb = new StringBuilder();
                        sb.AppendLine("Unable to load object")
                            .AppendLine($"Assets {assetsFile.fileName}")
                            .AppendLine($"Path {assetsFile.originalPath}")
                            .AppendLine($"Type {objectReader.type}")
                            .AppendLine($"PathID {objectInfo.m_PathID}")
                            .Append(e);
                        Logger.Error(sb.ToString());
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
                            if (pptr.TryGet(out var m_Component))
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
                            Logger.Verbose($"Reading {m_SpriteAtlas.m_PackedSprites.Count} sprites in SpriteAtlas {m_SpriteAtlas.m_PathID} from {m_SpriteAtlas.assetsFile.fileName}.");
                            foreach (var m_PackedSprite in m_SpriteAtlas.m_PackedSprites)
                            {
                                if (m_PackedSprite.TryGet(out var m_Sprite))
                                {
                                    if (m_Sprite.m_SpriteAtlas.IsNull)
                                    {
                                        Logger.Verbose($"Linking Sprite {m_Sprite.m_PathID} in {m_Sprite.assetsFile.fileName} to its parent atlas.");
                                        m_Sprite.m_SpriteAtlas.Set(m_SpriteAtlas);
                                    }
                                    else if (m_Sprite.m_SpriteAtlas.TryGet(out var oldAtlas) && oldAtlas.m_IsVariant)
                                    {
                                        Logger.Verbose($"Sprite {m_Sprite.m_PathID} in {m_Sprite.assetsFile.fileName} uses an atlas variant. Replacing the variant with its parent atlas.");
                                        m_Sprite.m_SpriteAtlas.Set(m_SpriteAtlas);
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }
    }
}

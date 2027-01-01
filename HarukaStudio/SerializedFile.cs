using System;
using System.Buffers.Binary;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace HarukaStudio
{
    public readonly struct ObjectSummary
    {
        public readonly string Name;
        public readonly long FullSize;
        public readonly ClassIDType Type;
        public readonly long PathID;

        public ObjectSummary(string name, long fullSize, ClassIDType type, long pathID)
        {
            Name = name ?? string.Empty;
            FullSize = fullSize;
            Type = type;
            PathID = pathID;
        }
    }

    public class SerializedFile
    {
        private static readonly FrozenSet<int> KnownClassIds = Enum.GetValues<ClassIDType>().Select(x => (int)x).ToFrozenSet();

        public static ClassIDType ResolveClassID(int classID)
            => KnownClassIds.Contains(classID) ? (ClassIDType)classID : ClassIDType.UnknownType;

        /// <summary>
        /// Structural scene, container, and index types kept resident in memory during load.
        /// Heavy payload types (Mesh, Texture2D, AnimationClip, TextAsset, MiHoYoBinData, Shader, etc.)
        /// are materialized on demand and cached via weak/bounded caches.
        /// </summary>
        public static bool IsKeptType(ClassIDType type) => type is
            ClassIDType.AssetBundle or
            ClassIDType.ResourceManager or
            ClassIDType.IndexObject or
            ClassIDType.PlayerSettings or
            ClassIDType.GameObject or
            ClassIDType.Transform or
            ClassIDType.RectTransform or
            ClassIDType.MeshFilter or
            ClassIDType.MeshRenderer or
            ClassIDType.SkinnedMeshRenderer or
            ClassIDType.Animator or
            ClassIDType.Animation or
            ClassIDType.Avatar or
            ClassIDType.SpriteAtlas;

        private readonly object objectGate = new();
        private readonly Dictionary<long, ObjectInfo> objectInfoByPathID = new();
        private readonly Dictionary<long, WeakReference<Object>> onDemandWeakCache = new();
        private Dictionary<long, SpriteAtlas> deferredSpriteAtlases;
        private int weakCacheWrites;
        public AssetsManager assetsManager;
        public FileReader reader;
        public Game game;
        public long offset = 0;
        public string fullName;
        internal string resourceRoot;
        public string originalPath;
        internal string archivePath;
        public string SourcePath => archivePath ?? originalPath ?? fullName;
        public string ArchiveEntry { get; internal set; }

        public string GetSourceExportDirectory(string output)
        {
            var directory = Path.Combine(output, SafePath.SanitizeFileName(Path.GetFileName(SourcePath)) + "_export");
            if (ArchiveEntry != null)
                return SafePath.CombineUnder(directory, ArchiveEntry);
            return string.IsNullOrEmpty(originalPath) ? directory :
                Path.Combine(directory, SafePath.SanitizeFileName(fileName));
        }

        public string fileName;
        public int[] version = { 0, 0, 0, 0 };
        public BuildType buildType;
        public List<Object> Objects;
        public Dictionary<long, Object> ObjectsDic;

        public SerializedFileHeader header;
        private byte m_FileEndianess;
        public string unityVersion = "2.5.0f5";
        public BuildTarget m_TargetPlatform = BuildTarget.UnknownPlatform;
        private bool m_EnableTypeTree = true;
        public List<SerializedType> m_Types;
        public int bigIDEnabled = 0;
        public List<ObjectInfo> m_Objects;
        private List<LocalSerializedObjectIdentifier> m_ScriptTypes;
        public List<FileIdentifier> m_Externals;
        public List<SerializedType> m_RefTypes;
        public string userInformation;

        public SerializedFile(FileReader reader, AssetsManager assetsManager)
        {
            this.assetsManager = assetsManager;
            this.reader = reader;
            game = assetsManager.Game;
            fullName = reader.FullPath;
            fileName = reader.FileName;

            // ReadHeader
            header = new SerializedFileHeader();
            header.m_MetadataSize = reader.ReadUInt32();
            header.m_FileSize = reader.ReadUInt32();
            header.m_Version = (SerializedFileFormatVersion)reader.ReadUInt32();
            header.m_DataOffset = reader.ReadUInt32();

            if (header.m_Version >= SerializedFileFormatVersion.Unknown_9)
            {
                header.m_Endianess = reader.ReadByte();
                header.m_Reserved = reader.ReadBytes(3);
                m_FileEndianess = header.m_Endianess;
            }
            else
            {
                reader.Position = header.m_FileSize - header.m_MetadataSize;
                m_FileEndianess = reader.ReadByte();
            }
  
            if (header.m_Version >= SerializedFileFormatVersion.LargeFilesSupport)
            {
                header.m_MetadataSize = reader.ReadUInt32();
                header.m_FileSize = reader.ReadInt64();
                header.m_DataOffset = reader.ReadInt64();
                reader.ReadInt64(); // unknown

            }

            Logger.Verbose($"File {fileName} Info: {header}");

            // ReadMetadata
            if (m_FileEndianess == 0)
            {
                reader.Endian = EndianType.LittleEndian;
                Logger.Verbose($"Endianness {reader.Endian}");
            }
            if (header.m_Version >= SerializedFileFormatVersion.Unknown_7)
            {
                unityVersion = reader.ReadStringToNull();
                Logger.Verbose($"Unity version {unityVersion}");
                SetVersion(unityVersion);
            }
            if (header.m_Version >= SerializedFileFormatVersion.Unknown_8)
            {
                m_TargetPlatform = (BuildTarget)reader.ReadInt32();
                if (!Enum.IsDefined(typeof(BuildTarget), m_TargetPlatform))
                {
                    Logger.Verbose($"Parsed target format {m_TargetPlatform} doesn't match any of supported formats, defaulting to {BuildTarget.UnknownPlatform}");
                    m_TargetPlatform = BuildTarget.UnknownPlatform;
                }
                else if (m_TargetPlatform == BuildTarget.NoTarget && game.Type is GameType.GI or GameType.Planet)
                {
                    Logger.Verbose($"Selected game {game.Name} is a mhy game, forcing target format {BuildTarget.StandaloneWindows64}");
                    m_TargetPlatform = BuildTarget.StandaloneWindows64;
                }
                Logger.Verbose($"Target format {m_TargetPlatform}");
            }
            if (header.m_Version >= SerializedFileFormatVersion.HasTypeTreeHashes)
            {
                m_EnableTypeTree = reader.ReadBoolean();
            }

            // Read Types
            int typeCount = reader.ReadInt32();
            m_Types = new List<SerializedType>();
            Logger.Verbose($"Found {typeCount} serialized types");
            for (int i = 0; i < typeCount; i++)
            {
                m_Types.Add(ReadSerializedType(false));
            }

            if (header.m_Version >= SerializedFileFormatVersion.Unknown_7 && header.m_Version < SerializedFileFormatVersion.Unknown_14)
            {
                bigIDEnabled = reader.ReadInt32();
            }

            // Read Objects
            int objectCount = reader.ReadInt32();
            m_Objects = new List<ObjectInfo>();
            Objects = new List<Object>();
            ObjectsDic = new Dictionary<long, Object>();
            Logger.Verbose($"Found {objectCount} objects");
            for (int i = 0; i < objectCount; i++)
            {
                var objectInfo = new ObjectInfo();
                if (bigIDEnabled != 0)
                {
                    objectInfo.m_PathID = reader.ReadInt64();
                }
                else if (header.m_Version < SerializedFileFormatVersion.Unknown_14)
                {
                    objectInfo.m_PathID = reader.ReadInt32();
                }
                else
                {
                    reader.AlignStream();
                    objectInfo.m_PathID = reader.ReadInt64();
                }

                if (header.m_Version >= SerializedFileFormatVersion.LargeFilesSupport)
                    objectInfo.byteStart = reader.ReadInt64();
                else
                    objectInfo.byteStart = reader.ReadUInt32();

                objectInfo.byteStart += header.m_DataOffset;
                objectInfo.byteSize = reader.ReadUInt32();
                objectInfo.typeID = reader.ReadInt32();
                if (header.m_Version < SerializedFileFormatVersion.RefactoredClassId)
                {
                    objectInfo.classID = reader.ReadUInt16();
                    objectInfo.serializedType = m_Types.Find(x => x.classID == objectInfo.typeID);
                }
                else
                {
                    var type = m_Types[objectInfo.typeID];
                    objectInfo.serializedType = type;
                    objectInfo.classID = type.classID;
                }
                if (header.m_Version < SerializedFileFormatVersion.HasScriptTypeIndex)
                {
                    objectInfo.isDestroyed = reader.ReadUInt16();
                }
                if (header.m_Version >= SerializedFileFormatVersion.HasScriptTypeIndex && header.m_Version < SerializedFileFormatVersion.RefactorTypeData)
                {
                    var m_ScriptTypeIndex = reader.ReadInt16();
                    if (objectInfo.serializedType != null)
                        objectInfo.serializedType.m_ScriptTypeIndex = m_ScriptTypeIndex;
                }
                if (header.m_Version == SerializedFileFormatVersion.SupportsStrippedObject || header.m_Version == SerializedFileFormatVersion.RefactoredClassId)
                {
                    objectInfo.stripped = reader.ReadByte();
                }
                Logger.Verbose($"Object Info: {objectInfo}");
                m_Objects.Add(objectInfo);
                objectInfoByPathID.TryAdd(objectInfo.m_PathID, objectInfo);
            }

            if (header.m_Version >= SerializedFileFormatVersion.HasScriptTypeIndex)
            {
                int scriptCount = reader.ReadInt32();
                Logger.Verbose($"Found {scriptCount} scripts");
                m_ScriptTypes = new List<LocalSerializedObjectIdentifier>();
                for (int i = 0; i < scriptCount; i++)
                {
                    var m_ScriptType = new LocalSerializedObjectIdentifier();
                    m_ScriptType.localSerializedFileIndex = reader.ReadInt32();
                    if (header.m_Version < SerializedFileFormatVersion.Unknown_14)
                    {
                        m_ScriptType.localIdentifierInFile = reader.ReadInt32();
                    }
                    else
                    {
                        reader.AlignStream();
                        m_ScriptType.localIdentifierInFile = reader.ReadInt64();
                    }
                    Logger.Verbose($"Script Info: {m_ScriptType}");
                    m_ScriptTypes.Add(m_ScriptType);
                }
            }

            int externalsCount = reader.ReadInt32();
            m_Externals = new List<FileIdentifier>();
            Logger.Verbose($"Found {externalsCount} externals");
            for (int i = 0; i < externalsCount; i++)
            {
                var m_External = new FileIdentifier();
                if (header.m_Version >= SerializedFileFormatVersion.Unknown_6)
                {
                    var tempEmpty = reader.ReadStringToNull();
                }
                if (header.m_Version >= SerializedFileFormatVersion.Unknown_5)
                {
                    m_External.guid = new Guid(reader.ReadBytes(16));
                    m_External.type = reader.ReadInt32();
                }
                m_External.pathName = reader.ReadStringToNull();
                m_External.fileName = Path.GetFileName(m_External.pathName);
                Logger.Verbose($"External Info: {m_External}");
                m_Externals.Add(m_External);
            }

            if (header.m_Version >= SerializedFileFormatVersion.SupportsRefObject)
            {
                int refTypesCount = reader.ReadInt32();
                m_RefTypes = new List<SerializedType>();
                Logger.Verbose($"Found {refTypesCount} reference types");
                for (int i = 0; i < refTypesCount; i++)
                {
                    m_RefTypes.Add(ReadSerializedType(true));
                }
            }

            if (header.m_Version >= SerializedFileFormatVersion.Unknown_5)
            {
                userInformation = reader.ReadStringToNull();
            }

            //reader.AlignStream(16);
        }

        public void SetVersion(string stringVersion)
        {
            if (game?.Type == GameType.Planet && stringVersion == "2022.3.43f1\n2")
                stringVersion = "2022.3.43f1";
            if (stringVersion != strippedVersion)
            {
                unityVersion = stringVersion;
                var buildSplit = Regex.Replace(stringVersion, @"\d", "").Split(new[] { "." }, StringSplitOptions.RemoveEmptyEntries);
                buildType = new BuildType(buildSplit[0]);
                var versionSplit = Regex.Replace(stringVersion, @"\D", ".").Split(new[] { "." }, StringSplitOptions.RemoveEmptyEntries);
                version = versionSplit.Select(int.Parse).ToArray();
            }
        }

        private SerializedType ReadSerializedType(bool isRefType)
        {
            Logger.Verbose(isRefType ? "Parsing serialized reference type..." : "Parsing serialized type...");
            var type = new SerializedType();

            type.classID = reader.ReadInt32();

            if (game.Type.IsGI() && BitConverter.ToBoolean(header.m_Reserved))
            {
                Logger.Verbose($"Encoded class ID {type.classID}, decoding...");
                type.classID = DecodeClassID(type.classID);
            }

            if (header.m_Version >= SerializedFileFormatVersion.RefactoredClassId)
            {
                type.m_IsStrippedType = reader.ReadBoolean();
            }

            if (header.m_Version >= SerializedFileFormatVersion.RefactorTypeData)
            {
                type.m_ScriptTypeIndex = reader.ReadInt16();
            }

            if (header.m_Version >= SerializedFileFormatVersion.HasTypeTreeHashes)
            {
                if (isRefType && type.m_ScriptTypeIndex >= 0)
                {
                    type.m_ScriptID = reader.ReadBytes(16);
                }
                else if ((header.m_Version < SerializedFileFormatVersion.RefactoredClassId && type.classID < 0) || (header.m_Version >= SerializedFileFormatVersion.RefactoredClassId && type.classID == 114))
                {
                    type.m_ScriptID = reader.ReadBytes(16);
                }
                type.m_OldTypeHash = reader.ReadBytes(16);
            }

            if (m_EnableTypeTree)
            {
                Logger.Verbose($"File has type tree enabled !!");
                type.m_Type = new TypeTree();
                type.m_Type.m_Nodes = new List<TypeTreeNode>();
                if (header.m_Version >= SerializedFileFormatVersion.Unknown_12 || header.m_Version == SerializedFileFormatVersion.Unknown_10)
                {
                    TypeTreeBlobRead(type.m_Type);
                }
                else
                {
                    ReadTypeTree(type.m_Type);
                }
                if (header.m_Version >= SerializedFileFormatVersion.StoresTypeDependencies)
                {
                    if (isRefType)
                    {
                        type.m_KlassName = reader.ReadStringToNull();
                        type.m_NameSpace = reader.ReadStringToNull();
                        type.m_AsmName = reader.ReadStringToNull();
                    }
                    else
                    {
                        type.m_TypeDependencies = reader.ReadInt32Array();
                    }
                }
            }

            Logger.Verbose($"Serialized type info: {type}");
            return type;
        }

        private void ReadTypeTree(TypeTree m_Type, int level = 0)
        {
            Logger.Verbose($"Attempting to parse type tree...");
            var typeTreeNode = new TypeTreeNode();
            m_Type.m_Nodes.Add(typeTreeNode);
            typeTreeNode.m_Level = level;
            typeTreeNode.m_Type = reader.ReadStringToNull();
            typeTreeNode.m_Name = reader.ReadStringToNull();
            typeTreeNode.m_ByteSize = reader.ReadInt32();
            if (header.m_Version == SerializedFileFormatVersion.Unknown_2)
            {
                var variableCount = reader.ReadInt32();
            }
            if (header.m_Version != SerializedFileFormatVersion.Unknown_3)
            {
                typeTreeNode.m_Index = reader.ReadInt32();
            }
            typeTreeNode.m_TypeFlags = reader.ReadInt32();
            typeTreeNode.m_Version = reader.ReadInt32();
            if (header.m_Version != SerializedFileFormatVersion.Unknown_3)
            {
                typeTreeNode.m_MetaFlag = reader.ReadInt32();
            }

            int childrenCount = reader.ReadInt32();
            for (int i = 0; i < childrenCount; i++)
            {
                ReadTypeTree(m_Type, level + 1);
            }

            Logger.Verbose($"Type tree: {m_Type}");
        }

        private void TypeTreeBlobRead(TypeTree m_Type)
        {
            Logger.Verbose($"Attempting to parse blob type tree...");
            int numberOfNodes = reader.ReadInt32();
            int stringBufferSize = reader.ReadInt32();
            Logger.Verbose($"Found {numberOfNodes} nodes and {stringBufferSize} strings");
            for (int i = 0; i < numberOfNodes; i++)
            {
                var typeTreeNode = new TypeTreeNode();
                m_Type.m_Nodes.Add(typeTreeNode);
                typeTreeNode.m_Version = reader.ReadUInt16();
                typeTreeNode.m_Level = reader.ReadByte();
                typeTreeNode.m_TypeFlags = reader.ReadByte();
                typeTreeNode.m_TypeStrOffset = reader.ReadUInt32();
                typeTreeNode.m_NameStrOffset = reader.ReadUInt32();
                typeTreeNode.m_ByteSize = reader.ReadInt32();
                typeTreeNode.m_Index = reader.ReadInt32();
                typeTreeNode.m_MetaFlag = reader.ReadInt32();
                if (header.m_Version >= SerializedFileFormatVersion.TypeTreeNodeWithTypeFlags)
                {
                    typeTreeNode.m_RefTypeHash = reader.ReadUInt64();
                }
            }
            m_Type.m_StringBuffer = reader.ReadBytes(stringBufferSize);

            using (var stringBufferReader = new EndianBinaryReader(new MemoryStream(m_Type.m_StringBuffer), EndianType.LittleEndian))
            {
                for (int i = 0; i < numberOfNodes; i++)
                {
                    var m_Node = m_Type.m_Nodes[i];
                    m_Node.m_Type = ReadString(stringBufferReader, m_Node.m_TypeStrOffset);
                    m_Node.m_Name = ReadString(stringBufferReader, m_Node.m_NameStrOffset);
                }
            }

            Logger.Verbose($"Type Tree Info: {m_Type}");

            string ReadString(EndianBinaryReader stringBufferReader, uint value)
            {
                var isOffset = (value & 0x80000000) == 0;
                if (isOffset)
                {
                    stringBufferReader.BaseStream.Position = value;
                    return stringBufferReader.ReadStringToNull();
                }
                var offset = value & 0x7FFFFFFF;
                if (CommonString.StringBuffer.TryGetValue(offset, out var str))
                {
                    return str;
                }
                return offset.ToString();
            }
        }

        public void AddObject(Object obj)
        {
            Logger.Verbose($"Caching object {obj.m_PathID} in {fileName}...");
            lock (objectGate)
            {
                Objects.Add(obj);
                ObjectsDic[obj.m_PathID] = obj;
            }
        }

        public bool TryGetObjectInfo(long pathID, out ObjectInfo info)
            => objectInfoByPathID.TryGetValue(pathID, out info);

        // Raw export only needs the serialized range, even for an unsupported object layout.
        public bool TryWriteRawData(long pathID, string path)
        {
            if (!TryGetObjectInfo(pathID, out var info)) return false;
            lock (objectGate)
            {
                new ResourceReader(reader, info.byteStart, info.byteSize).WriteData(path, overwrite: false);
            }
            return true;
        }

        public bool TryGetKeptObject(long pathID, out Object obj)
        {
            lock (objectGate)
            {
                return ObjectsDic.TryGetValue(pathID, out obj);
            }
        }

        public void RegisterSpriteAtlasLink(long spritePathID, SpriteAtlas atlas)
        {
            if (atlas == null) return;
            lock (objectGate)
            {
                deferredSpriteAtlases ??= new Dictionary<long, SpriteAtlas>();
                if (!deferredSpriteAtlases.TryGetValue(spritePathID, out var existing) || existing.m_IsVariant)
                {
                    deferredSpriteAtlases[spritePathID] = atlas;
                }
                if (onDemandWeakCache.TryGetValue(spritePathID, out var weak) && weak.TryGetTarget(out var cached) && cached is Sprite sprite)
                {
                    ApplySpriteAtlasLink(sprite, atlas);
                }
            }
        }

        private static void ApplySpriteAtlasLink(Sprite sprite, SpriteAtlas atlas)
        {
            if (sprite.m_SpriteAtlas.IsNull)
            {
                sprite.m_SpriteAtlas.Set(atlas);
            }
            else if (sprite.m_SpriteAtlas.TryGet(out var oldAtlas) && oldAtlas.m_IsVariant)
            {
                sprite.m_SpriteAtlas.Set(atlas);
            }
        }

        public Object GetObject(long pathID) => TryGetObject(pathID, out var obj) ? obj : null;

        public bool TryGetObject(long pathID, out Object obj)
        {
            ObjectInfo info;
            lock (objectGate)
            {
                if (ObjectsDic.TryGetValue(pathID, out obj))
                    return true;

                if (onDemandWeakCache.TryGetValue(pathID, out var weak) && weak.TryGetTarget(out obj))
                {
                    assetsManager?.RememberOnDemandObject(obj);
                    return true;
                }

                if (!objectInfoByPathID.TryGetValue(pathID, out info))
                {
                    obj = null;
                    return false;
                }

                obj = CreateObjectLocked(info);
                if (obj == null)
                    return false;

                if (obj is Sprite sprite && deferredSpriteAtlases != null &&
                    deferredSpriteAtlases.TryGetValue(pathID, out var atlas))
                {
                    ApplySpriteAtlasLink(sprite, atlas);
                }

                onDemandWeakCache[pathID] = new WeakReference<Object>(obj);
                if (++weakCacheWrites >= 256)
                {
                    weakCacheWrites = 0;
                    PruneDeadWeakEntriesLocked();
                }
            }

            assetsManager?.RememberOnDemandObject(obj);
            return true;
        }

        public IEnumerable<T> EnumerateObjectsOfType<T>(ClassIDType classId) where T : Object
        {
            foreach (var info in m_Objects)
            {
                if ((ClassIDType)info.classID != classId)
                    continue;
                if (TryGetObject(info.m_PathID, out var obj) && obj is T typed)
                    yield return typed;
            }
        }

        public ObjectSummary ReadObjectSummary(ObjectInfo info) => ReadObjectSummary(info, rawExport: false);

        public ObjectSummary ReadObjectSummary(ObjectInfo info, bool rawExport)
        {
            ObjectSummary Summarize(Object obj) =>
                new(obj.Name, rawExport ? info.byteSize : ComputeFullSize(obj), obj.type, obj.m_PathID);

            var type = ResolveClassID(info.classID);
            lock (objectGate)
            {
                // Export-only objects can be cached as plain Object instances. Their
                // name header is still useful for filtering, even without a body parser.
                if (!type.CanParse() && type.CanExport() && HasNamedObjectHeader(type))
                {
                    var header = new ObjectReader(reader, this, info, game);
                    return new ObjectSummary(ReadExportOnlyName(header), info.byteSize, type, info.m_PathID);
                }

                if (ObjectsDic.TryGetValue(info.m_PathID, out var kept))
                {
                    return Summarize(kept);
                }

                if (onDemandWeakCache.TryGetValue(info.m_PathID, out var weak) && weak.TryGetTarget(out var cached))
                {
                    return Summarize(cached);
                }

                if (type == ClassIDType.MiHoYoBinData)
                {
                    // MiHoYoBinData has no embedded name; its name comes from IndexObject.
                    return new ObjectSummary(string.Empty, info.byteSize, type, info.m_PathID);
                }

                try
                {
                    var objectReader = new ObjectReader(reader, this, info, game);
                    switch (type)
                    {
                        // External resource lengths aren't part of a raw serialized object.
                        case ClassIDType.Texture2D or ClassIDType.AudioClip or ClassIDType.VideoClip when rawExport && type.CanParse():
                        case ClassIDType.Mesh when ClassIDType.Mesh.CanParse():
                        case ClassIDType.AnimationClip when ClassIDType.AnimationClip.CanParse():
                        case ClassIDType.Material when ClassIDType.Material.CanParse():
                        case ClassIDType.TextAsset when ClassIDType.TextAsset.CanParse():
                        case ClassIDType.Font when ClassIDType.Font.CanParse():
                        case ClassIDType.MovieTexture when ClassIDType.MovieTexture.CanParse():
                        case ClassIDType.Sprite when ClassIDType.Sprite.CanParse():
                        case ClassIDType.MonoScript when ClassIDType.MonoScript.CanParse():
                        case ClassIDType.AnimatorController when ClassIDType.AnimatorController.CanParse():
                        case ClassIDType.AnimatorOverrideController when ClassIDType.AnimatorOverrideController.CanParse():
                            return new ObjectSummary(ReadNamedObjectName(objectReader), info.byteSize, type, info.m_PathID);

                        case ClassIDType.Texture2D when ClassIDType.Texture2D.CanParse():
                            return Summarize(new Texture2D(objectReader));

                        case ClassIDType.AudioClip when ClassIDType.AudioClip.CanParse():
                            return Summarize(new AudioClip(objectReader));

                        case ClassIDType.VideoClip when ClassIDType.VideoClip.CanParse():
                            return Summarize(new VideoClip(objectReader));

                        case ClassIDType.Shader when ClassIDType.Shader.CanParse():
                            {
                                var shader = new Shader(objectReader);
                                return new ObjectSummary(shader.Name, info.byteSize, type, info.m_PathID);
                            }

                        case ClassIDType.MonoBehaviour when ClassIDType.MonoBehaviour.CanParse():
                            {
                                var mb = new MonoBehaviour(objectReader);
                                var name = mb.m_Name;
                                if (string.IsNullOrEmpty(name) &&
                                    mb.m_Script.TryResolveTarget(out var scriptFile, out var scriptPathID) &&
                                    scriptFile.TryGetObjectInfo(scriptPathID, out var scriptInfo))
                                {
                                    name = ReferenceEquals(scriptFile, this)
                                        ? ReadNamedObjectName(new ObjectReader(reader, this, scriptInfo, game))
                                        : scriptFile.ReadObjectSummary(scriptInfo, rawExport).Name;
                                }
                                return new ObjectSummary(name, info.byteSize, type, info.m_PathID);
                            }

                        default:
                            return new ObjectSummary(string.Empty, info.byteSize, type, info.m_PathID);
                    }
                }
                catch (Exception e)
                {
                    var message = $"Unable to summarize {type} PathID {info.m_PathID} in {fileName}";
                    if (rawExport) Logger.Warning($"{message}. Using a generated name for raw export. {e.Message}");
                    else Logger.Error(message, e);
                    return new ObjectSummary(string.Empty, info.byteSize, type, info.m_PathID);
                }
            }
        }

        private static long ComputeFullSize(Object obj) => obj switch
        {
            Texture2D tex when !string.IsNullOrEmpty(tex.m_StreamData?.path) => (long)obj.byteSize + tex.m_StreamData.size,
            AudioClip clip when !string.IsNullOrEmpty(clip.m_Source) => obj.byteSize + clip.m_Size,
            VideoClip video => obj.byteSize + video.GetExternalSize(),
            _ => obj.byteSize
        };

        internal static bool HasNamedObjectHeader(ClassIDType type) => type is
            ClassIDType.MonoScript or ClassIDType.AnimatorController or ClassIDType.AnimatorOverrideController or
            ClassIDType.Avatar or ClassIDType.SpriteAtlas or ClassIDType.AudioClip or ClassIDType.Font or
            ClassIDType.Material or ClassIDType.MovieTexture or ClassIDType.Texture or ClassIDType.Mesh or
            ClassIDType.Sprite or ClassIDType.TextAsset or ClassIDType.Texture2D or ClassIDType.VideoClip or
            ClassIDType.AnimationClip or ClassIDType.Shader or ClassIDType.AssetBundle or ClassIDType.IndexObject;

        internal static string ReadExportOnlyName(ObjectReader reader)
        {
            try { return ReadNamedObjectName(reader); }
            catch (Exception e) when (e is InvalidDataException or EndOfStreamException)
            {
                Logger.Warning($"Cannot read the name of {reader.type} PathID {reader.m_PathID} in {reader.assetsFile.fileName}. Using raw data. {e.Message}");
                return string.Empty;
            }
        }

        private static string ReadNamedObjectName(ObjectReader reader)
        {
            reader.Reset();
            if (reader.platform == BuildTarget.NoTarget)
            {
                reader.ReadUInt32(); // m_ObjectHideFlags
                EditorExtension.ReadPrefabReferences(reader);
            }
            return reader.ReadAlignedString();
        }

        internal Object CreateObject(ObjectInfo objectInfo)
        {
            lock (objectGate)
            {
                return CreateObjectLocked(objectInfo);
            }
        }

        private Object CreateObjectLocked(ObjectInfo objectInfo)
        {
            var objectReader = new ObjectReader(reader, this, objectInfo, game);
            try
            {
                return objectReader.type switch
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
                    ClassIDType.LineRenderer when ClassIDType.LineRenderer.CanParse() => new LineRenderer(objectReader),
                    ClassIDType.Material when ClassIDType.Material.CanParse() => new Material(objectReader),
                    ClassIDType.Mesh when ClassIDType.Mesh.CanParse() => new Mesh(objectReader),
                    ClassIDType.MeshFilter when ClassIDType.MeshFilter.CanParse() => new MeshFilter(objectReader),
                    ClassIDType.MeshRenderer when ClassIDType.MeshRenderer.CanParse() => new MeshRenderer(objectReader),
                    ClassIDType.MiHoYoBinData when ClassIDType.MiHoYoBinData.CanParse() => new MiHoYoBinData(objectReader),
                    ClassIDType.MonoBehaviour when ClassIDType.MonoBehaviour.CanParse() => new MonoBehaviour(objectReader),
                    ClassIDType.MonoScript when ClassIDType.MonoScript.CanParse() => new MonoScript(objectReader),
                    ClassIDType.MovieTexture when ClassIDType.MovieTexture.CanParse() => new MovieTexture(objectReader),
                    ClassIDType.ParticleSystem when ClassIDType.ParticleSystem.CanParse() => new ParticleSystem(objectReader),
                    ClassIDType.ParticleSystemRenderer when ClassIDType.ParticleSystemRenderer.CanParse() => new ParticleSystemRenderer(objectReader),
                    ClassIDType.PlayerSettings when ClassIDType.PlayerSettings.CanParse() => new PlayerSettings(objectReader),
                    ClassIDType.RectTransform when ClassIDType.RectTransform.CanParse() => new RectTransform(objectReader),
                    ClassIDType.Shader when ClassIDType.Shader.CanParse() => new Shader(objectReader),
                    ClassIDType.SkinnedMeshRenderer when ClassIDType.SkinnedMeshRenderer.CanParse() => new SkinnedMeshRenderer(objectReader),
                    ClassIDType.Sprite when ClassIDType.Sprite.CanParse() => new Sprite(objectReader),
                    ClassIDType.SpriteAtlas when ClassIDType.SpriteAtlas.CanParse() => new SpriteAtlas(objectReader),
                    ClassIDType.TextAsset when ClassIDType.TextAsset.CanParse() => new TextAsset(objectReader),
                    ClassIDType.Texture2D when ClassIDType.Texture2D.CanParse() => new Texture2D(objectReader),
                    ClassIDType.TrailRenderer when ClassIDType.TrailRenderer.CanParse() => new TrailRenderer(objectReader),
                    ClassIDType.Transform when ClassIDType.Transform.CanParse() => new Transform(objectReader),
                    ClassIDType.VideoClip when ClassIDType.VideoClip.CanParse() => new VideoClip(objectReader),
                    ClassIDType.ResourceManager when ClassIDType.ResourceManager.CanParse() => new ResourceManager(objectReader),
                    _ => new Object(objectReader),
                };
            }
            catch (Exception e)
            {
                var sb = new StringBuilder();
                sb.AppendLine("Unable to load object")
                    .AppendLine($"Assets {fileName}")
                    .AppendLine($"Path {originalPath}")
                    .AppendLine($"Type {objectReader.type}")
                    .AppendLine($"PathID {objectInfo.m_PathID}")
                    .Append(e);
                Logger.Error(sb.ToString());
                return null;
            }
        }

        private void PruneDeadWeakEntriesLocked()
        {
            List<long> dead = null;
            foreach (var kv in onDemandWeakCache)
            {
                if (!kv.Value.TryGetTarget(out _))
                {
                    dead ??= new List<long>();
                    dead.Add(kv.Key);
                }
            }
            if (dead != null)
            {
                foreach (var key in dead)
                    onDemandWeakCache.Remove(key);
            }
        }

        public void ClearObjects()
        {
            lock (objectGate)
            {
                Objects.Clear();
                ObjectsDic.Clear();
                onDemandWeakCache.Clear();
                deferredSpriteAtlases?.Clear();
            }
        }

        private static int DecodeClassID(int value)
        {
            var bytes = BitConverter.GetBytes(value);
            Array.Reverse(bytes);
            value = BitConverter.ToInt32(bytes, 0);
            return (value ^ 0x23746FBE) - 3;
        }

        public bool IsVersionStripped => unityVersion == strippedVersion;

        private const string strippedVersion = "0.0.0";
    }
}

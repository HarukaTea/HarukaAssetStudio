using System;
using System.Data;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Collections.Generic;
using System.Buffers;

namespace HarukaStudio
{
    [Flags]
    public enum ArchiveFlags
    {
        CompressionTypeMask = 0x3f,
        BlocksAndDirectoryInfoCombined = 0x40,
        BlocksInfoAtTheEnd = 0x80,
        OldWebPluginCompatibility = 0x100,
        BlockInfoNeedPaddingAtStart = 0x200,
    }

    [Flags]
    public enum StorageBlockFlags
    {
        CompressionTypeMask = 0x3f,
        Streamed = 0x40,
    }

    public enum CompressionType
    {
        None,
        Lzma,
        Lz4,
        Lz4HC,
        Lzham,
        Lz4Mr0k,
        Oodle6 = 6,
        OodleMr0k = 7,
        Oodle = 9,
    }

    public class BundleFile
    {
        public class Header
        {
            public string signature;
            public uint version;
            public string unityVersion;
            public string unityRevision;
            public long size;
            public uint compressedBlocksInfoSize;
            public uint uncompressedBlocksInfoSize;
            public ArchiveFlags flags;
            public uint encFlags;

            public override string ToString()
            {
                var sb = new StringBuilder();
                sb.Append($"signature: {signature} | ");
                sb.Append($"version: {version} | ");
                sb.Append($"unityVersion: {unityVersion} | ");
                sb.Append($"unityRevision: {unityRevision} | ");
                sb.Append($"size: 0x{size:X8} | ");
                sb.Append($"compressedBlocksInfoSize: 0x{compressedBlocksInfoSize:X8} | ");
                sb.Append($"uncompressedBlocksInfoSize: 0x{uncompressedBlocksInfoSize:X8} | ");
                sb.Append($"flags: 0x{(int)flags:X8}");
                return sb.ToString();
            }
        }

        public class StorageBlock
        {
            public uint compressedSize;
            public uint uncompressedSize;
            public StorageBlockFlags flags;

            public override string ToString()
            {
                var sb = new StringBuilder();
                sb.Append($"compressedSize: 0x{compressedSize:X8} | ");
                sb.Append($"uncompressedSize: 0x{uncompressedSize:X8} | ");
                sb.Append($"flags: 0x{(int)flags:X8}");
                return sb.ToString();
            }
        }

        public class Node
        {
            public long offset;
            public long size;
            public uint flags;
            public string path;

            public override string ToString()
            {
                var sb = new StringBuilder();
                sb.Append($"offset: 0x{offset:X8} | ");
                sb.Append($"size: 0x{size:X8} | ");
                sb.Append($"flags: {flags} | ");
                sb.Append($"path: {path}");
                return sb.ToString();
            }
        }

        private Game Game;

        public Header m_Header;
        private List<Node> m_DirectoryInfo;
        private List<StorageBlock> m_BlocksInfo;

        public List<StreamFile> fileList;
        public CachedArchive Archive { get; private set; }


        public BundleFile(FileReader reader, Game game, IBlockSource blockSource = null, long blockSourceBaseOffset = 0)
        {
            Game = game;
            m_Header = ReadBundleHeader(reader);
            switch (m_Header.signature)
            {
                case "UnityArchive":
                    break; //TODO
                case "UnityWeb":
                case "UnityRaw":
                    if (m_Header.version == 6)
                    {
                        goto case "UnityFS";
                    }
                    ReadHeaderAndBlocksInfo(reader);
                    using (var blocksStream = CreateBlocksStream())
                    {
                        ReadBlocksAndDirectory(reader, blocksStream);
                        ReadFiles(blocksStream, reader.FullPath);
                    }
                    break;
                case "UnityFS":
                    ReadHeader(reader);
                    ReadBlocksInfoAndDirectory(reader);
                    if (blockSource != null)
                    {
                        InitCachedArchive(reader, blockSource, blockSourceBaseOffset);
                    }
                    else
                    {
                        using (var blocksStream = CreateBlocksStream())
                        {
                            ReadBlocks(reader, blocksStream);
                            ReadFiles(blocksStream, reader.FullPath);
                        }
                    }
                    break;
            }
        }

        private void InitCachedArchive(FileReader reader, IBlockSource blockSource, long blockSourceBaseOffset)
        {
            var blocks = new CachedBlockInfo[m_BlocksInfo.Count];
            long compPos = blockSourceBaseOffset + reader.Position;
            long uncompPos = 0;
            long totalCompressed = 0;
            for (int i = 0; i < m_BlocksInfo.Count; i++)
            {
                var b = m_BlocksInfo[i];
                int compSize = checked((int)b.compressedSize);
                int uncompSize = checked((int)b.uncompressedSize);
                blocks[i] = new CachedBlockInfo(uncompPos, uncompSize, compPos, compSize, b.flags);
                compPos += compSize;
                uncompPos += uncompSize;
                totalCompressed += compSize;
            }

            if (reader.Position + totalCompressed <= reader.Length)
                reader.Position += totalCompressed;

            Archive = new CachedArchive(blockSource, blocks, DecodeCachedBlock);
            fileList = new List<StreamFile>(m_DirectoryInfo.Count);
            foreach (var node in m_DirectoryInfo)
            {
                fileList.Add(new StreamFile
                {
                    path = node.path,
                    fileName = Path.GetFileName(node.path),
                    stream = Archive.OpenEntry(node.offset, node.size)
                });
            }
        }

        private byte[] DecodeCachedBlock(IBlockSource source, in CachedBlockInfo block, int blockIndex)
        {
            var compressionType = (CompressionType)(block.Flags & StorageBlockFlags.CompressionTypeMask);
            switch (compressionType)
            {
                case CompressionType.None:
                    {
                        var output = GC.AllocateUninitializedArray<byte>(block.CompressedSize);
                        source.ReadRaw(block.CompressedOffset, output);
                        return output;
                    }
                case CompressionType.Lzma:
                    {
                        var compressed = GC.AllocateUninitializedArray<byte>(block.CompressedSize);
                        source.ReadRaw(block.CompressedOffset, compressed);
                        var output = GC.AllocateUninitializedArray<byte>(block.UncompressedSize);
                        using var inStream = new MemoryStream(compressed, writable: false);
                        using var outStream = new MemoryStream(output, writable: true);
                        SevenZipHelper.StreamDecompress(inStream, outStream, block.CompressedSize, block.UncompressedSize);
                        return output;
                    }
                case CompressionType.Oodle6 when Game.Type.IsGI():
                case CompressionType.OodleMr0k when Game.Type.IsGI():
                    {
                        const int arrayPoolLimit = 1 * 1024 * 1024;
                        bool poolCompressed = block.CompressedSize <= arrayPoolLimit;
                        var compressedBytes = poolCompressed
                            ? ArrayPool<byte>.Shared.Rent(block.CompressedSize)
                            : GC.AllocateUninitializedArray<byte>(block.CompressedSize);
                        try
                        {
                            var compressedSpan = compressedBytes.AsSpan(0, block.CompressedSize);
                            source.ReadRaw(block.CompressedOffset, compressedSpan);
                            if (compressionType == CompressionType.OodleMr0k && compressedSpan.StartsWith("mr0k"u8))
                                throw new NotSupportedException("This legacy bundle format is unsupported for Genshin Impact Live.");
                            var output = GC.AllocateUninitializedArray<byte>(block.UncompressedSize);
                            var numWrite = OodleHelper.Decompress(compressedSpan, output);
                            if (numWrite != block.UncompressedSize)
                                Logger.Warning($"Oodle decompression error, write {numWrite} bytes but expected {block.UncompressedSize} bytes");
                            return output;
                        }
                        finally
                        {
                            if (poolCompressed)
                                ArrayPool<byte>.Shared.Return(compressedBytes, true);
                        }
                    }
                case CompressionType.Lz4:
                case CompressionType.Lz4HC:
                case CompressionType.Lz4Mr0k when Game.Type.IsGI():
                    {
                        var compressedBytes = ArrayPool<byte>.Shared.Rent(block.CompressedSize);
                        try
                        {
                            var compressedSpan = compressedBytes.AsSpan(0, block.CompressedSize);
                            source.ReadRaw(block.CompressedOffset, compressedSpan);
                            if (compressionType == CompressionType.Lz4Mr0k && compressedSpan.StartsWith("mr0k"u8))
                                throw new NotSupportedException("This legacy bundle format is unsupported for Genshin Impact Live.");
                            var output = GC.AllocateUninitializedArray<byte>(block.UncompressedSize);
                            var numWrite = LZ4.Instance.Decompress(compressedSpan, output);
                            if (numWrite != block.UncompressedSize)
                                throw new IOException($"Lz4 decompression error, write {numWrite} bytes but expected {block.UncompressedSize} bytes");
                            return output;
                        }
                        finally
                        {
                            ArrayPool<byte>.Shared.Return(compressedBytes, true);
                        }
                    }
                default:
                    throw new IOException($"Unsupported compression type {compressionType}");
            }
        }

        private Header ReadBundleHeader(FileReader reader)
        {
            Header header = new Header();
            header.signature = reader.ReadStringToNull(20);
            Logger.Verbose($"Parsed signature {header.signature}");
            switch (header.signature)
            {
                case "UnityFS":
                    {
                        header.version = reader.ReadUInt32();
                        header.unityVersion = reader.ReadStringToNull();
                        header.unityRevision = reader.ReadStringToNull();
                    }
                    break;
                default:
                    header.version = reader.ReadUInt32();
                    header.unityVersion = reader.ReadStringToNull();
                    header.unityRevision = reader.ReadStringToNull();
                    break;

            }
            return header;
        }

        private void ReadHeaderAndBlocksInfo(FileReader reader)
        {
            if (m_Header.version >= 4)
            {
                var hash = reader.ReadBytes(16);
                var crc = reader.ReadUInt32();
            }
            var minimumStreamedBytes = reader.ReadUInt32();
            m_Header.size = reader.ReadUInt32();
            var numberOfLevelsToDownloadBeforeStreaming = reader.ReadUInt32();
            var levelCount = reader.ReadInt32();
            m_BlocksInfo = new List<StorageBlock>();
            for (int i = 0; i < levelCount; i++)
            {
                var storageBlock = new StorageBlock()
                {
                    compressedSize = reader.ReadUInt32(),
                    uncompressedSize = reader.ReadUInt32(),
                };
                if (i == levelCount - 1)
                {
                    m_BlocksInfo.Add(storageBlock);
                }
            }
            if (m_Header.version >= 2)
            {
                var completeFileSize = reader.ReadUInt32();
            }
            if (m_Header.version >= 3)
            {
                var fileInfoHeaderSize = reader.ReadUInt32();
            }
            reader.Position = m_Header.size;
        }

        private Stream CreateBlocksStream()
        {
            Stream blocksStream;
            var uncompressedSizeSum = m_BlocksInfo.Sum(x => (long)x.uncompressedSize);
            Logger.Verbose($"Total size of decompressed blocks: {uncompressedSizeSum}");

            // Guard against corrupt/misaligned block info that would request multi-GB buffers.
            // Real UnityFS blocks are rarely more than a few hundred MB decompressed.
            const long maxInMemory = 512L * 1024 * 1024; // 512 MB
            if (uncompressedSizeSum <= 0)
            {
                throw new InvalidDataException($"Invalid decompressed block size: {uncompressedSizeSum}");
            }
            if (uncompressedSizeSum >= int.MaxValue || uncompressedSizeSum > maxInMemory)
            {
                /*var memoryMappedFile = MemoryMappedFile.CreateNew(null, uncompressedSizeSum);
                assetsDataStream = memoryMappedFile.CreateViewStream();*/
                Logger.Verbose($"Using temp file for large decompressed blocks ({uncompressedSizeSum} bytes)");
                blocksStream = StreamFile.OpenTemporary();
            }
            else
            {
                // publiclyVisible so ReadFiles can slice CAB streams from the same buffer
                // instead of allocating a second full copy of every node (halves peak RAM).
                var buffer = GC.AllocateUninitializedArray<byte>((int)uncompressedSizeSum);
                blocksStream = new MemoryStream(buffer, 0, buffer.Length, writable: true, publiclyVisible: true);
            }
            return blocksStream;
        }

        private void ReadBlocksAndDirectory(FileReader reader, Stream blocksStream)
        {
            Logger.Verbose($"Writing block and directory to blocks stream...");

            var isCompressed = m_Header.signature == "UnityWeb";
            foreach (var blockInfo in m_BlocksInfo)
            {
                var uncompressedBytes = reader.ReadBytes((int)blockInfo.compressedSize);
                if (isCompressed)
                {
                    using var memoryStream = new MemoryStream(uncompressedBytes);
                    using var decompressStream = SevenZipHelper.StreamDecompress(memoryStream);
                    uncompressedBytes = decompressStream.ToArray();
                }
                blocksStream.Write(uncompressedBytes, 0, uncompressedBytes.Length);
            }
            blocksStream.Position = 0;
            var blocksReader = new EndianBinaryReader(blocksStream);
            var nodesCount = blocksReader.ReadInt32();
            m_DirectoryInfo = new List<Node>();
            Logger.Verbose($"Directory count: {nodesCount}");
            for (int i = 0; i < nodesCount; i++)
            {
                m_DirectoryInfo.Add(new Node
                {
                    path = blocksReader.ReadStringToNull(),
                    offset = blocksReader.ReadUInt32(),
                    size = blocksReader.ReadUInt32()
                });
            }
        }

        public void ReadFiles(Stream blocksStream, string path)
        {
            ArraySegment<byte> shared = default;
            if (blocksStream is MemoryStream memory) memory.TryGetBuffer(out shared);
            fileList = StreamFile.ReadEntries(blocksStream, m_DirectoryInfo, shared);
        }

        private void ReadHeader(FileReader reader)
        {

            m_Header.size = reader.ReadInt64();
            m_Header.compressedBlocksInfoSize = reader.ReadUInt32();
            m_Header.uncompressedBlocksInfoSize = reader.ReadUInt32();
            m_Header.flags = (ArchiveFlags)reader.ReadUInt32();
            if (m_Header.signature != "UnityFS")
            {
                reader.ReadByte();
            }

            Logger.Verbose($"Bundle header: {m_Header}");
        }

        private void ReadBlocksInfoAndDirectory(FileReader reader)
        {
            byte[] blocksInfoBytes;
            if (m_Header.version >= 7)
            {
                reader.AlignStream(16);
            }
            if ((m_Header.flags & ArchiveFlags.BlocksInfoAtTheEnd) != 0) //kArchiveBlocksInfoAtTheEnd
            {
                var position = reader.Position;
                // Multi-bundle containers (multi-bundle .block) share one outer stream. Using
                // BaseStream.Length would seek to the end of the entire .block and parse the
                // wrong trailer. Prefer header.size (bundle byte length from signature).
                long bundleEnd = m_Header.size > 0
                    ? m_Header.size
                    : reader.BaseStream.Length;
                if (bundleEnd <= m_Header.compressedBlocksInfoSize)
                {
                    throw new InvalidDataException(
                        $"Bundle size {bundleEnd} is smaller than blocks-info size {m_Header.compressedBlocksInfoSize}");
                }
                reader.Position = bundleEnd - m_Header.compressedBlocksInfoSize;
                blocksInfoBytes = reader.ReadBytes((int)m_Header.compressedBlocksInfoSize);
                reader.Position = position;
            }
            else //0x40 BlocksAndDirectoryInfoCombined
            {
                blocksInfoBytes = reader.ReadBytes((int)m_Header.compressedBlocksInfoSize);
            }
            MemoryStream blocksInfoUncompresseddStream;
            var blocksInfoBytesSpan = blocksInfoBytes.AsSpan(0, (int)m_Header.compressedBlocksInfoSize);
            var uncompressedSize = m_Header.uncompressedBlocksInfoSize;
            var compressionType = (CompressionType)(m_Header.flags & ArchiveFlags.CompressionTypeMask);
            Logger.Verbose($"BlockInfo compression type: {compressionType}");
            switch (compressionType) //kArchiveCompressionTypeMask
            {
                case CompressionType.None: //None
                    {
                        blocksInfoUncompresseddStream = new MemoryStream(blocksInfoBytes);
                        break;
                    }
                case CompressionType.Lzma: //LZMA
                    {
                        blocksInfoUncompresseddStream = new MemoryStream((int)(uncompressedSize));
                        using (var blocksInfoCompressedStream = new MemoryStream(blocksInfoBytes))
                        {
                            SevenZipHelper.StreamDecompress(blocksInfoCompressedStream, blocksInfoUncompresseddStream, m_Header.compressedBlocksInfoSize, m_Header.uncompressedBlocksInfoSize);
                        }
                        blocksInfoUncompresseddStream.Position = 0;
                        break;
                    }
                case CompressionType.Lz4: //LZ4
                case CompressionType.Lz4HC: //LZ4HC
                    {
                        var uncompressedBytes = ArrayPool<byte>.Shared.Rent((int)uncompressedSize);
                        try
                        {
                            var uncompressedBytesSpan = uncompressedBytes.AsSpan(0, (int)uncompressedSize);
                            var numWrite = LZ4.Instance.Decompress(blocksInfoBytesSpan, uncompressedBytesSpan);
                            if (numWrite != uncompressedSize)
                            {
                                throw new IOException($"Lz4 decompression error, write {numWrite} bytes but expected {uncompressedSize} bytes");
                            }
                            blocksInfoUncompresseddStream = new MemoryStream(uncompressedBytesSpan.ToArray());
                        }
                        finally
                        {
                            ArrayPool<byte>.Shared.Return(uncompressedBytes, true);
                        }
                        break;
                    }
                case CompressionType.Lz4Mr0k when Game.Type.IsGI():
                    if (blocksInfoBytesSpan.StartsWith("mr0k"u8))
                    {
                        throw new NotSupportedException("This legacy bundle format is unsupported for Genshin Impact Live.");
                    }
                    goto case CompressionType.Lz4HC;
                default:
                    throw new IOException($"Unsupported compression type {compressionType}");
            }
            using (var blocksInfoReader = new EndianBinaryReader(blocksInfoUncompresseddStream))
            {
                {
                    var uncompressedDataHash = blocksInfoReader.ReadBytes(16);
                }
                var blocksInfoCount = blocksInfoReader.ReadInt32();
                m_BlocksInfo = new List<StorageBlock>();
                Logger.Verbose($"Blocks count: {blocksInfoCount}");
                for (int i = 0; i < blocksInfoCount; i++)
                {
                    m_BlocksInfo.Add(new StorageBlock
                    {
                        uncompressedSize = blocksInfoReader.ReadUInt32(),
                        compressedSize = blocksInfoReader.ReadUInt32(),
                        flags = (StorageBlockFlags)blocksInfoReader.ReadUInt16()
                    });

                    Logger.Verbose($"Block {i}: {m_BlocksInfo[i]}");
                }

                var nodesCount = blocksInfoReader.ReadInt32();
                m_DirectoryInfo = new List<Node>();
                Logger.Verbose($"Directory count: {nodesCount}");
                for (int i = 0; i < nodesCount; i++)
                {
                    m_DirectoryInfo.Add(new Node
                    {
                        offset = blocksInfoReader.ReadInt64(),
                        size = blocksInfoReader.ReadInt64(),
                        flags = blocksInfoReader.ReadUInt32(),
                        path = blocksInfoReader.ReadStringToNull(),
                    });

                    Logger.Verbose($"Directory entry {i}: {m_DirectoryInfo[i]}");
                }
            }
            if ((m_Header.flags & ArchiveFlags.BlockInfoNeedPaddingAtStart) != 0)
            {
                reader.AlignStream(16);
            }
        }

        private void ReadBlocks(FileReader reader, Stream blocksStream)
        {
            Logger.Verbose($"Writing block to blocks stream...");


            for (int i = 0; i < m_BlocksInfo.Count; i++)
            {
                Logger.Verbose($"Reading block {i}...");
                var blockInfo = m_BlocksInfo[i];
                var compressionType = (CompressionType)(blockInfo.flags & StorageBlockFlags.CompressionTypeMask);
                Logger.Verbose($"Block compression type {compressionType}");
                switch (compressionType) //kStorageBlockCompressionTypeMask
                {
                    case CompressionType.None: //None
                        {
                            reader.BaseStream.CopyTo(blocksStream, blockInfo.compressedSize);
                            break;
                        }
                    case CompressionType.Lzma: //LZMA
                        {
                            var compressedStream = reader.BaseStream;
                            SevenZipHelper.StreamDecompress(compressedStream, blocksStream, blockInfo.compressedSize, blockInfo.uncompressedSize);
                            break;
                        }
                    case CompressionType.Oodle6 when Game.Type.IsGI():
                    case CompressionType.OodleMr0k when Game.Type.IsGI():
                        {
                            var compressedSize = (int)blockInfo.compressedSize;
                            var uncompressedSize = (int)blockInfo.uncompressedSize;

                            // Avoid ArrayPool for large blocks: Shared keeps returned buffers for
                            // reuse, so walking 100+ inner bundles would permanently retain the largest
                            // (~100MB+) decompress buffers in the pool for the process lifetime.
                            const int arrayPoolLimit = 1 * 1024 * 1024;
                            var poolCompressed = compressedSize <= arrayPoolLimit;
                            var poolUncompressed = uncompressedSize <= arrayPoolLimit;
                            var compressedBytes = poolCompressed
                                ? ArrayPool<byte>.Shared.Rent(compressedSize)
                                : GC.AllocateUninitializedArray<byte>(compressedSize);
                            var uncompressedBytes = poolUncompressed
                                ? ArrayPool<byte>.Shared.Rent(uncompressedSize)
                                : GC.AllocateUninitializedArray<byte>(uncompressedSize);

                            var compressedBytesSpan = compressedBytes.AsSpan(0, compressedSize);
                            var uncompressedBytesSpan = uncompressedBytes.AsSpan(0, uncompressedSize);

                            try
                            {
                                reader.Read(compressedBytesSpan);
                                if (compressionType == CompressionType.OodleMr0k && compressedBytesSpan.StartsWith("mr0k"u8))
                                {
                                    throw new NotSupportedException("This legacy bundle format is unsupported for Genshin Impact Live.");
                                }

                                var numWrite = OodleHelper.Decompress(compressedBytesSpan, uncompressedBytesSpan);
                                if (numWrite != uncompressedSize)
                                {
                                    Logger.Warning($"Oodle decompression error, write {numWrite} bytes but expected {uncompressedSize} bytes");
                                }
                            }
                            finally
                            {
                                blocksStream.Write(uncompressedBytesSpan);
                                if (poolCompressed)
                                    ArrayPool<byte>.Shared.Return(compressedBytes, true);
                                if (poolUncompressed)
                                    ArrayPool<byte>.Shared.Return(uncompressedBytes, true);
                            }

                            break;
                        }
                    case CompressionType.Lz4: //LZ4
                    case CompressionType.Lz4HC: //LZ4HC
                    case CompressionType.Lz4Mr0k when Game.Type.IsGI(): //Lz4Mr0k
                        {
                            var compressedSize = (int)blockInfo.compressedSize;
                            var uncompressedSize = (int)blockInfo.uncompressedSize;

                            var compressedBytes = ArrayPool<byte>.Shared.Rent(compressedSize);
                            var uncompressedBytes = ArrayPool<byte>.Shared.Rent(uncompressedSize);

                            try
                            {
                                var compressedBytesSpan = compressedBytes.AsSpan(0, compressedSize);
                                var uncompressedBytesSpan = uncompressedBytes.AsSpan(0, uncompressedSize);

                                reader.Read(compressedBytesSpan);
                                
                                if (compressionType == CompressionType.Lz4Mr0k && compressedBytesSpan.StartsWith("mr0k"u8))
                                {
                                    throw new NotSupportedException("This legacy bundle format is unsupported for Genshin Impact Live.");
                                }
                                var numWrite = LZ4.Instance.Decompress(compressedBytesSpan, uncompressedBytesSpan);
                                if (numWrite != uncompressedSize)
                                {
                                    throw new IOException($"Lz4 decompression error, write {numWrite} bytes but expected {uncompressedSize} bytes");
                                }

                                blocksStream.Write(uncompressedBytesSpan);
                            }
                            finally
                            {
                                ArrayPool<byte>.Shared.Return(compressedBytes, true);
                                ArrayPool<byte>.Shared.Return(uncompressedBytes, true);
                            }
                            break;
                        }
                    default:
                        throw new IOException($"Unsupported compression type {compressionType}");
                }
            }
            blocksStream.Position = 0;
        }
    }
}

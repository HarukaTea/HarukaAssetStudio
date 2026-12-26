// BLB3 format reader adapted from Escartem/AnimeStudio at 76234e9f6f5a839504f41f9612719529fe2309a5 (MIT).
// Petit Planet 1.0.0 HYG layout from AnimeStudio PR #147 (MIT).
using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace HarukaStudio
{
    public sealed class MihoyoBlockFile
    {
        internal static ReadOnlySpan<byte> Blb3Signature => "Blb\x03"u8;
        internal static ReadOnlySpan<byte> HygSignature => [0xC3, 0x9C, 0xC3, 0xA3, 0xC3, 0x8A, 0x00];

        public readonly BundleFile.Header m_Header;
        public readonly List<StreamFile> fileList;
        public readonly CachedArchive Archive;

        public static bool IsContainer(FileType fileType) => fileType is FileType.Blb3File or FileType.HygFile;

        public static bool CanLoad(FileType fileType, Game game) => fileType switch
        {
            FileType.Blb3File => game is Blk,
            FileType.HygFile => game.Type == GameType.Planet,
            _ => false
        };

        internal static bool TryDetect(FileReader reader, ReadOnlySpan<byte> magic, out FileType fileType)
        {
            if (Blb3Signature.SequenceEqual(magic))
            {
                fileType = FileType.Blb3File;
                return true;
            }
            if (magic.Length == 4 && HygSignature.StartsWith(magic))
            {
                var signatureBytes = reader.ReadBytes(HygSignature.Length);
                reader.Position = 0;
                if (HygSignature.SequenceEqual(signatureBytes))
                {
                    fileType = FileType.HygFile;
                    return true;
                }
            }
            fileType = default;
            return false;
        }

        public MihoyoBlockFile(FileReader reader, IBlockSource blockSource = null, long blockSourceBaseOffset = 0)
        {
            switch (reader.FileType)
            {
                case FileType.Blb3File:
                    ReadBlb3(reader, blockSource, blockSourceBaseOffset, out m_Header, out fileList, out Archive);
                    break;
                case FileType.HygFile:
                    ReadHyg(reader, blockSource, blockSourceBaseOffset, out m_Header, out fileList, out Archive);
                    break;
                default:
                    throw new InvalidDataException($"Unsupported miHoYo block container type: {reader.FileType}.");
            }
        }

        private static void ReadBlb3(FileReader reader, IBlockSource blockSource, long blockSourceBaseOffset, out BundleFile.Header header, out List<StreamFile> files, out CachedArchive archive)
        {
            reader.Endian = EndianType.LittleEndian;
            if (!reader.ReadBytes(Blb3Signature.Length).AsSpan().SequenceEqual(Blb3Signature))
                throw new InvalidDataException("Invalid BLB3 signature.");

            var metadataSize = reader.ReadUInt32();
            reader.ReadUInt32();
            var blockKey = reader.ReadBytes(16);
            if (blockKey.Length != 16 || metadataSize < 56 || metadataSize > reader.Remaining)
                throw new InvalidDataException("Invalid BLB3 metadata length.");

            var metadata = new byte[checked((int)metadataSize)];
            reader.BaseStream.ReadExactly(metadata);
            MihoyoBlockCipher.DecryptBlb3(blockKey, metadata);

            using var metadataStream = new MemoryStream(metadata);
            using var metadataReader = new EndianBinaryReader(metadataStream, EndianType.LittleEndian);
            header = new BundleFile.Header
            {
                signature = "Blb\x03",
                version = 6,
                unityVersion = "5.x.x",
                unityRevision = "2017.4.30f1",
                size = metadataReader.ReadUInt32(),
                compressedBlocksInfoSize = metadataSize,
                uncompressedBlocksInfoSize = metadataSize
            };
            var lastBlockSize = metadataReader.ReadUInt32();
            metadataReader.Position += 12; // Reserved value, blob offset and blob size.
            var compression = (CompressionType)metadataReader.ReadByte();
            var blockSizeShift = metadataReader.ReadByte();
            if (blockSizeShift > 30)
                throw new InvalidDataException("Invalid BLB3 block size.");
            var blockSize = 1u << blockSizeShift;
            metadataReader.AlignStream();

            var blockCount = metadataReader.ReadInt32();
            var nodeCount = metadataReader.ReadInt32();
            var blocksOffset = checked(metadataReader.Position + metadataReader.ReadInt64());
            var nodesOffset = checked(metadataReader.Position + metadataReader.ReadInt64());
            var flagsOffset = checked(metadataReader.Position + metadataReader.ReadInt64());
            CheckTable(blocksOffset, blockCount, 4, metadata.Length);
            CheckTable(nodesOffset, nodeCount, 16, metadata.Length);
            CheckTable(flagsOffset, (int)((nodeCount + 31L) / 32), 4, metadata.Length);

            var blocks = new List<BundleFile.StorageBlock>(blockCount);
            metadataReader.Position = blocksOffset;
            uint previousEnd = 0;
            for (var i = 0; i < blockCount; i++)
            {
                var end = metadataReader.ReadUInt32();
                if (end < previousEnd || end > reader.Remaining)
                    throw new InvalidDataException("Invalid BLB3 block offset.");
                var compressedSize = end - previousEnd;
                var uncompressedSize = i == blockCount - 1 ? lastBlockSize : blockSize;
                blocks.Add(new BundleFile.StorageBlock
                {
                    compressedSize = compressedSize,
                    uncompressedSize = uncompressedSize,
                    flags = (StorageBlockFlags)(i > 0 && compressedSize == uncompressedSize ? CompressionType.None : compression)
                });
                previousEnd = end;
            }

            var nodes = new List<BundleFile.Node>(nodeCount);
            metadataReader.Position = nodesOffset;
            for (var i = 0; i < nodeCount; i++)
            {
                var node = new BundleFile.Node
                {
                    offset = metadataReader.ReadInt32(),
                    size = metadataReader.ReadInt32()
                };
                var pathOffset = checked(metadataReader.Position + metadataReader.ReadInt64());
                var nextNode = metadataReader.Position;
                CheckTable(pathOffset, 1, 1, metadata.Length);
                metadataReader.Position = pathOffset;
                node.path = metadataReader.ReadStringToNull();
                metadataReader.Position = flagsOffset + (i / 32) * 4L;
                node.flags = ((metadataReader.ReadUInt32() >> (i % 32)) & 1) != 0 ? 4u : 0u;
                metadataReader.Position = nextNode;
                nodes.Add(node);
            }

            if (blockSource != null)
            {
                ValidateNodePaths(nodes);
                var cachedBlocks = BuildBlockDescriptors(blocks, blockSourceBaseOffset + reader.Position, out long totalCompressed);
                reader.Position += totalCompressed;
                var keyCopy = (byte[])blockKey.Clone();
                archive = new CachedArchive(blockSource, cachedBlocks, (IBlockSource src, in CachedBlockInfo blk, int _) => DecodeBlb3Block(src, in blk, keyCopy));
                files = OpenArchiveEntries(archive, nodes);
            }
            else
            {
                archive = null;
                using var blocksStream = StreamFile.CreateBuffer(blocks.Sum(block => (long)block.uncompressedSize));
                ReadBlb3Blocks(reader, blocksStream, blocks, blockKey);
                files = ReadEntries(blocksStream, nodes);
            }
        }

        private static void ReadHyg(FileReader reader, IBlockSource blockSource, long blockSourceBaseOffset, out BundleFile.Header header, out List<StreamFile> files, out CachedArchive archive)
        {
            reader.Endian = EndianType.BigEndian;
            if (!HygSignature.SequenceEqual(reader.ReadBytes(HygSignature.Length)))
                throw new InvalidDataException("Invalid HYG signature.");

            var first = reader.ReadUInt32();
            var second = reader.ReadUInt64();
            Span<byte> rawHeader = stackalloc byte[32];
            reader.BaseStream.ReadExactly(rawHeader);
            MihoyoBlockCipher.DecryptHyg(rawHeader, first, second, fileHeader: true);
            header = new BundleFile.Header
            {
                size = BinaryPrimitives.ReadInt64LittleEndian(rawHeader),
                compressedBlocksInfoSize = BinaryPrimitives.ReadUInt32LittleEndian(rawHeader[8..]),
                uncompressedBlocksInfoSize = BinaryPrimitives.ReadUInt32LittleEndian(rawHeader[12..]),
                flags = (ArchiveFlags)BinaryPrimitives.ReadUInt32LittleEndian(rawHeader[16..]),
                version = 6,
                unityVersion = "5.x.x",
                unityRevision = "2022.3.43f1"
            };
            reader.AlignStream(16);

            using var metadata = new MemoryStream();
            DecodeHygLz4Block(reader, metadata, header.compressedBlocksInfoSize, header.uncompressedBlocksInfoSize, encoded: true);
            metadata.Position = 16; // Uncompressed data hash.
            using var table = new EndianBinaryReader(metadata, EndianType.BigEndian);
            int count = table.ReadInt32();
            if (count < 0 || count > table.Remaining / 10)
                throw new InvalidDataException("Invalid HYG block count.");
            var blocks = new List<BundleFile.StorageBlock>(count);
            for (int i = 0; i < count; i++)
            {
                blocks.Add(new BundleFile.StorageBlock
                {
                    uncompressedSize = table.ReadUInt32(),
                    compressedSize = table.ReadUInt32(),
                    flags = (StorageBlockFlags)table.ReadUInt16()
                });
            }

            count = table.ReadInt32();
            if (count < 0 || count > table.Remaining / 21)
                throw new InvalidDataException("Invalid HYG entry count.");
            var nodes = new List<BundleFile.Node>(count);
            for (int i = 0; i < count; i++)
            {
                nodes.Add(new BundleFile.Node
                {
                    offset = table.ReadInt64(),
                    size = table.ReadInt64(),
                    flags = table.ReadUInt32(),
                    path = table.ReadStringToNull()
                });
            }

            reader.AlignStream(16);
            long storedSize = blocks.Sum(b => (long)b.compressedSize);
            if (storedSize > reader.Remaining || reader.Position + storedSize != header.size)
                throw new InvalidDataException("HYG block sizes do not match the container header.");

            if (blockSource != null)
            {
                ValidateNodePaths(nodes);
                var cachedBlocks = BuildBlockDescriptors(blocks, blockSourceBaseOffset + reader.Position, out long totalCompressed);
                reader.Position += totalCompressed;
                archive = new CachedArchive(blockSource, cachedBlocks, DecodeHygBlock);
                files = OpenArchiveEntries(archive, nodes);
            }
            else
            {
                archive = null;
                using var data = StreamFile.CreateBuffer(blocks.Sum(b => (long)b.uncompressedSize));
                foreach (var block in blocks)
                {
                    switch ((CompressionType)block.flags)
                    {
                        case CompressionType.None when block.compressedSize == block.uncompressedSize:
                            reader.BaseStream.CopyTo(data, (long)block.compressedSize);
                            break;
                        case CompressionType.Lz4:
                        case CompressionType.Lz4HC:
                        case CompressionType.Lz4Mr0k:
                            DecodeHygLz4Block(reader, data, block.compressedSize, block.uncompressedSize, (int)block.flags == 5);
                            break;
                        default:
                            throw new InvalidDataException($"Unsupported HYG block flags {(int)block.flags}.");
                    }
                }

                files = ReadEntries(data, nodes);
            }
        }

        private static CachedBlockInfo[] BuildBlockDescriptors(List<BundleFile.StorageBlock> blocks, long startCompressedOffset, out long totalCompressed)
        {
            var result = new CachedBlockInfo[blocks.Count];
            long compPos = startCompressedOffset;
            long uncompPos = 0;
            totalCompressed = 0;
            for (int i = 0; i < blocks.Count; i++)
            {
                var b = blocks[i];
                int compSize = checked((int)b.compressedSize);
                int uncompSize = checked((int)b.uncompressedSize);
                result[i] = new CachedBlockInfo(uncompPos, uncompSize, compPos, compSize, b.flags);
                compPos += compSize;
                uncompPos += uncompSize;
                totalCompressed += compSize;
            }
            return result;
        }

        private static byte[] DecodeBlb3Block(IBlockSource source, in CachedBlockInfo block, byte[] blockKey)
        {
            var compression = (CompressionType)(block.Flags & StorageBlockFlags.CompressionTypeMask);
            int expected = block.UncompressedSize;
            int compressed = block.CompressedSize;
            if (compression == CompressionType.Lzma)
            {
                var compBytes = GC.AllocateUninitializedArray<byte>(compressed);
                source.ReadRaw(block.CompressedOffset, compBytes);
                var output = GC.AllocateUninitializedArray<byte>(expected);
                using var inStream = new MemoryStream(compBytes, writable: false);
                using var outStream = new MemoryStream(output, writable: true);
                SevenZipHelper.StreamDecompress(inStream, outStream, compressed, expected);
                if (outStream.Position != expected)
                    throw new InvalidDataException("Incorrect BLB3 LZMA output size.");
                return output;
            }

            if (compression is not (CompressionType.None or CompressionType.Oodle or CompressionType.Lz4 or CompressionType.Lz4HC))
                throw new InvalidDataException($"Unsupported BLB3 compression type: {compression}.");

            var inputBuffer = ArrayPool<byte>.Shared.Rent(compressed);
            try
            {
                var input = inputBuffer.AsSpan(0, compressed);
                source.ReadRaw(block.CompressedOffset, input);
                if (compression != CompressionType.Oodle || input.Length > 6)
                    MihoyoBlockCipher.DecryptBlb3(blockKey, input);

                if (compression == CompressionType.None)
                {
                    if (compressed != expected)
                        throw new InvalidDataException("Incorrect uncompressed BLB3 block size.");
                    var raw = GC.AllocateUninitializedArray<byte>(expected);
                    input.CopyTo(raw);
                    return raw;
                }

                var output = GC.AllocateUninitializedArray<byte>(expected);
                var written = compression == CompressionType.Oodle
                    ? OodleHelper.Decompress(input, output)
                    : LZ4.Instance.Decompress(input, output);
                if (written != expected)
                    throw new InvalidDataException($"BLB3 {compression} produced {written} bytes, expected {expected}.");
                return output;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(inputBuffer, clearArray: true);
            }
        }

        private static byte[] DecodeHygBlock(IBlockSource source, in CachedBlockInfo block, int blockIndex)
        {
            var compType = (CompressionType)block.Flags;
            switch (compType)
            {
                case CompressionType.None when block.CompressedSize == block.UncompressedSize:
                    {
                        var output = GC.AllocateUninitializedArray<byte>(block.CompressedSize);
                        source.ReadRaw(block.CompressedOffset, output);
                        return output;
                    }
                case CompressionType.Lz4:
                case CompressionType.Lz4HC:
                case CompressionType.Lz4Mr0k:
                    {
                        int inputSize = block.CompressedSize;
                        int outputSize = block.UncompressedSize;
                        if (outputSize > 255L * inputSize + 16)
                            throw new InvalidDataException("Invalid HYG LZ4 block length.");
                        var rentedInput = ArrayPool<byte>.Shared.Rent(inputSize);
                        try
                        {
                            var input = rentedInput.AsSpan(0, inputSize);
                            source.ReadRaw(block.CompressedOffset, input);
                            if ((int)block.Flags == 5)
                                MihoyoBlockCipher.DecryptHyg(input, (uint)inputSize, (uint)outputSize);
                            var output = GC.AllocateUninitializedArray<byte>(outputSize);
                            var written = LZ4.Instance.Decompress(input, output);
                            if (written != outputSize)
                                throw new InvalidDataException($"HYG LZ4 produced {written} bytes, expected {outputSize}.");
                            return output;
                        }
                        finally
                        {
                            ArrayPool<byte>.Shared.Return(rentedInput, clearArray: true);
                        }
                    }
                default:
                    throw new InvalidDataException($"Unsupported HYG block flags {(int)block.Flags}.");
            }
        }

        private static void ValidateNodePaths(List<BundleFile.Node> nodes)
        {
            foreach (var node in nodes)
            {
                if (string.IsNullOrWhiteSpace(node.path) || Path.IsPathRooted(node.path) || node.path.Contains(':') ||
                    Array.Exists(node.path.Split('/', '\\'), part => part.TrimEnd(' ') == ".."))
                    throw new InvalidDataException("Invalid archive entry path.");
            }
        }

        private static List<StreamFile> OpenArchiveEntries(CachedArchive archive, List<BundleFile.Node> nodes)
        {
            var files = new List<StreamFile>(nodes.Count);
            foreach (var node in nodes)
            {
                files.Add(new StreamFile
                {
                    path = node.path,
                    fileName = Path.GetFileName(node.path),
                    stream = archive.OpenEntry(node.offset, node.size)
                });
            }
            return files;
        }

        private static void CheckTable(long offset, int count, int elementSize, long length)
        {
            if (count < 0 || offset < 0 || offset > length - (long)count * elementSize)
                throw new InvalidDataException("BLB3 metadata table is outside the header.");
        }

        private static void ReadBlb3Blocks(FileReader reader, Stream output, List<BundleFile.StorageBlock> blocks, byte[] blockKey)
        {
            foreach (var block in blocks)
            {
                var compression = (CompressionType)(block.flags & StorageBlockFlags.CompressionTypeMask);
                var expected = checked((int)block.uncompressedSize);
                var compressed = checked((int)block.compressedSize);
                if (compression == CompressionType.Lzma)
                {
                    var start = output.Position;
                    SevenZipHelper.StreamDecompress(reader.BaseStream, output, compressed, expected);
                    if (output.Position - start != expected)
                        throw new InvalidDataException("Incorrect BLB3 LZMA output size.");
                    continue;
                }

                if (compression is not (CompressionType.None or CompressionType.Oodle or CompressionType.Lz4 or CompressionType.Lz4HC))
                    throw new InvalidDataException($"Unsupported BLB3 compression type: {compression}.");

                var inputBuffer = ArrayPool<byte>.Shared.Rent(compressed);
                try
                {
                    var input = inputBuffer.AsSpan(0, compressed);
                    reader.BaseStream.ReadExactly(input);
                    if (compression != CompressionType.Oodle || input.Length > 6)
                        MihoyoBlockCipher.DecryptBlb3(blockKey, input);

                    if (compression == CompressionType.None)
                    {
                        if (compressed != expected)
                            throw new InvalidDataException("Incorrect uncompressed BLB3 block size.");
                        output.Write(input);
                        continue;
                    }

                    DecompressInto(input, output, expected, compression, "BLB3");
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(inputBuffer, clearArray: true);
                }
            }
        }

        private static void DecodeHygLz4Block(FileReader reader, Stream output, uint compressedSize, uint rawSize, bool encoded)
        {
            if (compressedSize > reader.Remaining || rawSize > 255L * compressedSize + 16)
                throw new InvalidDataException("Invalid HYG LZ4 block length.");
            int inputSize = checked((int)compressedSize), outputSize = checked((int)rawSize);
            var rentedInput = ArrayPool<byte>.Shared.Rent(inputSize);
            try
            {
                var input = rentedInput.AsSpan(0, inputSize);
                reader.BaseStream.ReadExactly(input);
                if (encoded) MihoyoBlockCipher.DecryptHyg(input, compressedSize, rawSize);
                DecompressInto(input, output, outputSize, CompressionType.Lz4, "HYG");
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rentedInput, clearArray: true);
            }
        }

        private static void DecompressInto(Span<byte> input, Stream output, int expected, CompressionType compression, string formatName)
        {
            var outputBuffer = ArrayPool<byte>.Shared.Rent(expected);
            try
            {
                var data = outputBuffer.AsSpan(0, expected);
                var written = compression == CompressionType.Oodle
                    ? OodleHelper.Decompress(input, data)
                    : LZ4.Instance.Decompress(input, data);
                if (written != expected)
                    throw new InvalidDataException($"{formatName} {compression} produced {written} bytes, expected {expected}.");
                output.Write(data);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(outputBuffer, clearArray: true);
            }
        }

        private static List<StreamFile> ReadEntries(Stream blocksStream, List<BundleFile.Node> nodes)
        {
            foreach (var node in nodes)
            {
                if (string.IsNullOrWhiteSpace(node.path) || Path.IsPathRooted(node.path) || node.path.Contains(':') ||
                    Array.Exists(node.path.Split('/', '\\'), part => part.TrimEnd(' ') == ".."))
                    throw new InvalidDataException("Invalid archive entry path.");
            }

            ArraySegment<byte> shared = default;
            if (blocksStream is MemoryStream memory) memory.TryGetBuffer(out shared);
            return StreamFile.ReadEntries(blocksStream, nodes, shared);
        }
    }
}

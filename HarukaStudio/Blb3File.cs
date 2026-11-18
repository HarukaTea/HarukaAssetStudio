// BLB3 format reader adapted from Escartem/AnimeStudio at 76234e9f6f5a839504f41f9612719529fe2309a5 (MIT).
using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace HarukaStudio
{
    public sealed class Blb3File
    {
        private readonly byte[] blockKey;
        private readonly List<BundleFile.StorageBlock> blocks;
        private readonly List<BundleFile.Node> nodes;

        public readonly BundleFile.Header m_Header;
        public readonly List<StreamFile> fileList;

        public Blb3File(FileReader reader)
        {
            reader.Endian = EndianType.LittleEndian;
            if (!reader.ReadBytes(4).AsSpan().SequenceEqual("Blb\x03"u8))
                throw new InvalidDataException("Invalid BLB3 signature.");

            var metadataSize = reader.ReadUInt32();
            reader.ReadUInt32();
            blockKey = reader.ReadBytes(16);
            if (blockKey.Length != 16 || metadataSize < 56 || metadataSize > reader.Remaining)
                throw new InvalidDataException("Invalid BLB3 metadata length.");

            var metadata = new byte[checked((int)metadataSize)];
            reader.BaseStream.ReadExactly(metadata);
            BlbUtils.Decrypt(blockKey, metadata);

            using var metadataStream = new MemoryStream(metadata);
            using var metadataReader = new EndianBinaryReader(metadataStream, EndianType.LittleEndian);
            m_Header = new BundleFile.Header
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

            blocks = new List<BundleFile.StorageBlock>(blockCount);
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

            nodes = new List<BundleFile.Node>(nodeCount);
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

            using var blocksStream = CreateStream(blocks.Sum(block => (long)block.uncompressedSize));
            ReadBlocks(reader, blocksStream);
            fileList = ReadFiles(blocksStream);
        }

        private static void CheckTable(long offset, int count, int elementSize, long length)
        {
            if (count < 0 || offset < 0 || offset > length - (long)count * elementSize)
                throw new InvalidDataException("BLB3 metadata table is outside the header.");
        }

        private static Stream CreateStream(long length)
        {
            if (length < int.MaxValue)
                return new MemoryStream((int)length);

            var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
            return new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.DeleteOnClose);
        }

        private void ReadBlocks(FileReader reader, Stream output)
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

                if (compression != CompressionType.None && compression != CompressionType.Oodle &&
                    compression != CompressionType.Lz4 && compression != CompressionType.Lz4HC)
                    throw new InvalidDataException($"Unsupported BLB3 compression type: {compression}.");

                var inputBuffer = ArrayPool<byte>.Shared.Rent(compressed);
                try
                {
                    var input = inputBuffer.AsSpan(0, compressed);
                    reader.BaseStream.ReadExactly(input);
                    if (compression != CompressionType.Oodle || input.Length > 6)
                        BlbUtils.Decrypt(blockKey, input);

                    if (compression == CompressionType.None)
                    {
                        if (compressed != expected)
                            throw new InvalidDataException("Incorrect uncompressed BLB3 block size.");
                        output.Write(input);
                        continue;
                    }

                    var outputBuffer = ArrayPool<byte>.Shared.Rent(expected);
                    try
                    {
                        var data = outputBuffer.AsSpan(0, expected);
                        var written = compression == CompressionType.Oodle
                            ? OodleHelper.Decompress(input, data)
                            : LZ4.Instance.Decompress(input, data);
                        if (written != expected)
                            throw new InvalidDataException($"BLB3 {compression} produced {written} bytes, expected {expected}.");
                        output.Write(data);
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(outputBuffer, clearArray: true);
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(inputBuffer, clearArray: true);
                }
            }
        }

        private List<StreamFile> ReadFiles(Stream blocksStream)
        {
            var files = new List<StreamFile>(nodes.Count);
            try
            {
                foreach (var node in nodes)
                {
                    if (node.offset < 0 || node.size < 0 || node.offset > blocksStream.Length - node.size)
                        throw new InvalidDataException("BLB3 entry is outside the decompressed data.");
                    if (string.IsNullOrWhiteSpace(node.path) || Path.IsPathRooted(node.path) || node.path.Contains(':') ||
                        Array.Exists(node.path.Split('/', '\\'), part => part.TrimEnd(' ') == ".."))
                        throw new InvalidDataException("Invalid BLB3 entry path.");

                    var file = new StreamFile
                    {
                        path = node.path,
                        fileName = Path.GetFileName(node.path),
                        stream = CreateStream(node.size)
                    };
                    files.Add(file);
                    blocksStream.Position = node.offset;
                    blocksStream.CopyTo(file.stream, node.size);
                    file.stream.Position = 0;
                }
                return files;
            }
            catch
            {
                foreach (var file in files)
                    file.stream.Dispose();
                throw;
            }
        }
    }
}

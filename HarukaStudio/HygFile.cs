// Petit Planet 1.0.0 HYG layout from AnimeStudio PR #147 (MIT).
using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace HarukaStudio
{
    public sealed class HygFile
    {
        internal static ReadOnlySpan<byte> Signature => [0xC3, 0x9C, 0xC3, 0xA3, 0xC3, 0x8A, 0x00];
        public readonly BundleFile.Header m_Header;
        public readonly List<StreamFile> fileList;

        public HygFile(FileReader reader)
        {
            reader.Endian = EndianType.BigEndian;
            if (!Signature.SequenceEqual(reader.ReadBytes(Signature.Length)))
                throw new InvalidDataException("Invalid HYG signature.");

            var first = reader.ReadUInt32();
            var second = reader.ReadUInt64();
            Span<byte> header = stackalloc byte[32];
            reader.BaseStream.ReadExactly(header);
            HygUtils.Decode(header, first, second, fileHeader: true);
            m_Header = new BundleFile.Header
            {
                size = BinaryPrimitives.ReadInt64LittleEndian(header),
                compressedBlocksInfoSize = BinaryPrimitives.ReadUInt32LittleEndian(header[8..]),
                uncompressedBlocksInfoSize = BinaryPrimitives.ReadUInt32LittleEndian(header[12..]),
                flags = (ArchiveFlags)BinaryPrimitives.ReadUInt32LittleEndian(header[16..]),
                version = 6, unityVersion = "5.x.x", unityRevision = "2022.3.43f1"
            };
            reader.AlignStream(16);
            using var metadata = new MemoryStream();
            DecodeBlock(reader, metadata, m_Header.compressedBlocksInfoSize, m_Header.uncompressedBlocksInfoSize, true);
            metadata.Position = 16; // Uncompressed data hash.
            using var table = new EndianBinaryReader(metadata, EndianType.BigEndian);
            int count = table.ReadInt32();
            if (count < 0 || count > table.Remaining / 10) throw new InvalidDataException("Invalid HYG block count.");
            var blocks = new List<BundleFile.StorageBlock>(count);
            for (int i = 0; i < count; i++)
                blocks.Add(new BundleFile.StorageBlock
                {
                    uncompressedSize = table.ReadUInt32(), compressedSize = table.ReadUInt32(),
                    flags = (StorageBlockFlags)table.ReadUInt16()
                });

            count = table.ReadInt32();
            if (count < 0 || count > table.Remaining / 21) throw new InvalidDataException("Invalid HYG entry count.");
            var nodes = new List<BundleFile.Node>(count);
            for (int i = 0; i < count; i++)
                nodes.Add(new BundleFile.Node
                {
                    offset = table.ReadInt64(), size = table.ReadInt64(), flags = table.ReadUInt32(),
                    path = table.ReadStringToNull()
                });

            reader.AlignStream(16);
            long storedSize = blocks.Sum(b => (long)b.compressedSize);
            if (storedSize > reader.Remaining || reader.Position + storedSize != m_Header.size)
                throw new InvalidDataException("HYG block sizes do not match the container header.");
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
                        DecodeBlock(reader, data, block.compressedSize, block.uncompressedSize, (int)block.flags == 5);
                        break;
                    default:
                        throw new InvalidDataException($"Unsupported HYG block flags {(int)block.flags}.");
                }
            }
            ArraySegment<byte> shared = default;
            if (data is MemoryStream memory) memory.TryGetBuffer(out shared);
            fileList = StreamFile.ReadEntries(data, nodes, shared);
        }

        private static void DecodeBlock(FileReader reader, Stream output, uint compressedSize, uint rawSize, bool encoded)
        {
            if (compressedSize > reader.Remaining || rawSize > 255L * compressedSize + 16)
                throw new InvalidDataException("Invalid HYG LZ4 block length.");
            int inputSize = checked((int)compressedSize), outputSize = checked((int)rawSize);
            var rentedInput = ArrayPool<byte>.Shared.Rent(inputSize);
            try
            {
                var input = rentedInput.AsSpan(0, inputSize);
                reader.BaseStream.ReadExactly(input);
                if (encoded) HygUtils.Decode(input, compressedSize, rawSize);
                var rentedOutput = ArrayPool<byte>.Shared.Rent(outputSize);
                try
                {
                    var decoded = rentedOutput.AsSpan(0, outputSize);
                    if (LZ4.Instance.Decompress(input, decoded) != outputSize)
                        throw new InvalidDataException("Incorrect HYG LZ4 output size.");
                    output.Write(decoded);
                }
                finally { ArrayPool<byte>.Shared.Return(rentedOutput); }
            }
            finally { ArrayPool<byte>.Shared.Return(rentedInput); }
        }
    }
}

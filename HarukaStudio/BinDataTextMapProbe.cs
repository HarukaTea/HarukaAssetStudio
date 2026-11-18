using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;

namespace HarukaStudio
{
    public sealed record BinDataTextMapField(int Offset, uint Hash, int? ByteLength, string Text)
    {
        // Text always comes from the imported language index. A short match confirms a
        // record boundary via the next hash, but cannot establish the language on disk.
        public bool HasRepeatedMask => Text != null && ByteLength >= 12;
    }

    public sealed record BinDataTextMapResult(int UniqueCount, int AliasCount, int? Shard,
        IReadOnlyList<BinDataTextMapField> Fields);

    public static class BinDataTextMapProbe
    {
        // The first eight hash transforms were checked across the 512 CN 7.2 Medium shards.
        // They depend on record ordinal. Applying one transform to later rows gives false hashes.
        private static readonly (uint Add, uint Xor)[] HashEncoding =
        [
            (0x668B22B5, 0x40FAC2B2), (0x0A9917F5, 0xBE68BB30),
            (0x02B515BD, 0xEAD7AD59), (0x5E0C7FE8, 0x1E0B1595),
            (0x6B3CB206, 0xF6486916), (0x6831AFA5, 0x51AF4794),
            (0x7AB21325, 0x63C3CE3D), (0x2B460875, 0xC315113E)
        ];

        public static BinDataTextMapResult Inspect(ReadOnlySpan<byte> bytes, int totalLength, BinDataTextMap index)
        {
            if (bytes.Length != totalLength || bytes.Length < 24)
                return null;
            uint count = ReadCount(bytes);
            if (count is < 2 or > 8192 || bytes.Length < 8 + count * 6)
                return null;

            // The trailer consists of a count and exactly that many pairs of UInt32s.
            // Search a bounded suffix. The observed 7.2 client volumes have 1..282 aliases.
            int aliasLimit = Math.Min(512, (bytes.Length - 8 - (int)count * 6) / 8);
            for (int aliases = 1; aliases <= aliasLimit; aliases++)
            {
                int end = bytes.Length - 4 - aliases * 8;
                if (ReadCount(bytes[end..]) != aliases)
                    continue;

                var fields = new List<BinDataTextMapField>();
                int offset = 4;
                uint first = ReadHash(bytes[offset..], 0);
                int? shard = null;
                for (int i = 0; i < Math.Min(count, HashEncoding.Length) && offset + 6 <= end; i++)
                {
                    uint hash = ReadHash(bytes[offset..], i);
                    if (index == null || !index.TryGet(index.Language, hash, out string expected))
                    {
                        fields.Add(new(offset, hash, null, null));
                        break;
                    }

                    int size = Encoding.UTF8.GetByteCount(expected);
                    var textBytes = bytes[(offset + 6)..end];
                    if (size > textBytes.Length || size > 32 * 1024)
                    {
                        fields.Add(new(offset, hash, null, null));
                        break;
                    }

                    // A matching hash alone does not establish the next boundary. Long values
                    // must confirm the repeating eight-byte mask against the imported UTF-8;
                    // short values need a second known hash at the predicted next position.
                    var plain = Encoding.UTF8.GetBytes(expected);
                    int next = offset + 6 + size;
                    bool nextVerified = false;
                    if (i + 1 < Math.Min(count, HashEncoding.Length) && next <= end - 6)
                    {
                        uint nextHash = ReadHash(bytes[next..], i + 1);
                        nextVerified = (nextHash & 511) == (first & 511) && index.TryGet(index.Language, nextHash, out _);
                    }
                    if (!HasMatchingText(textBytes, plain, nextVerified))
                    {
                        fields.Add(new(offset, hash, null, null));
                        break;
                    }
                    fields.Add(new(offset, hash, size, expected));
                    if (!nextVerified)
                        break;
                    shard = (int)(first & 511);
                    offset = next;
                }
                return new((int)count, aliases, shard, fields);
            }
            return null;
        }

        private static uint ReadCount(ReadOnlySpan<byte> bytes) =>
            unchecked(BinaryPrimitives.ReadUInt32LittleEndian(bytes) - 0x3EF24831u) ^ 0x19Au;

        private static uint ReadHash(ReadOnlySpan<byte> bytes, int ordinal)
        {
            var (add, xor) = HashEncoding[ordinal];
            return unchecked((BinaryPrimitives.ReadUInt32LittleEndian(bytes) ^ xor) - add);
        }

        private static bool HasMatchingText(ReadOnlySpan<byte> encrypted, ReadOnlySpan<byte> plain, bool nextVerified)
        {
            if (plain.Length < 12 && !nextVerified)
                return false;
            for (int i = 8; i < plain.Length; i++)
                if ((encrypted[i] ^ plain[i]) != (encrypted[i - 8] ^ plain[i - 8]))
                    return false;
            return true;
        }
    }
}

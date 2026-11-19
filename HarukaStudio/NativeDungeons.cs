using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace HarukaStudio
{
    public sealed record NativeDungeon(uint Id, uint NameHash, uint DisplayNameHash, uint DescHash, int Offset);

    /// <summary>Dungeon identity and text references verified across the native 7.2 layouts.</summary>
    public static class NativeDungeons
    {
        private static ReadOnlySpan<byte> LiveItems => [0x05, 0x2C, 0x07, 0x08];
        private static ReadOnlySpan<byte> BetaItems => [0x7C, 0x8D, 0x66, 0x58];
        private static ReadOnlySpan<byte> LiveFooter => [0xFE, 0xB9, 0xD1];
        private static ReadOnlySpan<byte> LiveElements => [0x61, 0xF3, 0xBE, 0xC1];
        private static ReadOnlySpan<byte> BetaSettleShows => [0x37, 0xFC, 0xB7, 0x98];

        public static bool IsBeta752(ReadOnlySpan<byte> data) => data.Length >= 24 &&
            (data.Slice(12, 4).SequenceEqual(BetaItems) || data.Slice(16, 4).SequenceEqual(BetaItems));

        public static IReadOnlyList<NativeDungeon> Inspect(ReadOnlySpan<byte> data)
        {
            if (data.Length is < 80 or > 8 * 1024 * 1024) return null;
            bool beta = IsBeta752(data);
            if (!beta && data.Slice(12, 13).IndexOf(LiveItems) < 0) return null;
            var rows = new List<NativeDungeon>();
            var ids = new HashSet<uint>();
            int start = 4;
            // The leading metadata word is opaque. Record boundaries and fields
            // are validated independently; no fixed row count, payload hash or ID list.
            while (start < data.Length)
            {
                int end;
                if (beta)
                {
                    int current = ItemOffset(data[start..], true);
                    if (current < 0) return null;
                    int next = data[(start + current + 4)..].IndexOf(BetaItems);
                    if (next < 0) end = data.Length;
                    else
                    {
                        int marker = start + current + 4 + next;
                        end = marker - (Word(data, marker - 4) == 0x69DB8257u ? 12 : 8);
                    }
                }
                else
                {
                    int footer = data[start..].IndexOf(LiveFooter);
                    if (footer < 0) return null;
                    end = start + footer + 3;
                    if (end < data.Length && data[end] == 0x2A) end++;
                }
                if (end - start is < 80 or > 4096) return null;
                var row = data[start..end];
                var decoded = beta ? ReadBeta(row, start) : ReadLive(row, start);
                if (decoded == null || decoded.Id is 0 or > 1_000_000 || decoded.NameHash == 0 ||
                    decoded.DisplayNameHash == 0 || decoded.DescHash == 0 || !ids.Add(decoded.Id)) return null;
                rows.Add(decoded);
                start = end;
            }
            return rows.Count == 0 ? null : rows;
        }

        private static NativeDungeon ReadBeta(ReadOnlySpan<byte> row, int offset)
        {
            if (ItemOffset(row, true) < 0) return null;
            ulong flags = BinaryPrimitives.ReadUInt64LittleEndian(row);
            int id = row.Length - 8 - 4 * (Bit(flags, 12) + Bit(flags, 17)) - (1 - Bit(flags, 11));
            int settle = Unique(row, BetaSettleShows);
            int name = settle - 5 - 4 * (Bit(flags, 44) + Bit(flags, 47) + Bit(flags, 61));
            if (name < 16 || settle + 20 > id) return null;
            // Dungeon type is independently serialized immediately after displayName.
            int type = EnumOffset(row[12..name], 0xFCBB457Au);
            if (type < 4) return null;
            int display = 12 + type - 4;
            return new(Word(row, id) ^ 0x628DA30Du,
                unchecked((Word(row, name) ^ 0x76211FB3u) - 0x7218FDECu),
                unchecked(0x7003C708u - (Word(row, display) ^ 0x5CB0628Du)),
                unchecked(Word(row, row.Length - 4) - 0x3667BCA4u), offset);
        }

        private static NativeDungeon ReadLive(ReadOnlySpan<byte> row, int offset)
        {
            if (ItemOffset(row, false) < 0) return null;
            ulong flags = BinaryPrimitives.ReadUInt64LittleEndian(row);
            int elements = Unique(row, LiveElements);
            int display = elements - 4 - 4 * Bit(flags, 53);
            int type = EnumOffset(row, 0xB503554Du);
            int id = type - 4 - 4 * (Bit(flags, 15) + Bit(flags, 54));
            if (display < 16 || elements + 20 > id - 4 || type < 0) return null;

            // entryPicPath is the only string in this field interval. Decode its
            // length and every byte, including the observed DungeonPic_Test variant.
            int stringSize = EntryPictureSize(row[..display]);
            if (stringSize < 0) return null;
            int optionalWords = Bit(flags, 58) + Bit(flags, 62) + Bit(flags, 59) +
                Bit(unchecked(flags - 0xF9u), 4) + Bit(flags, 21);
            int name = display - 8 - 4 * optionalWords - (1 - Bit(flags, 32)) -
                (1 - Bit(flags, 26)) - stringSize;
            if (name < 16) return null;
            return new(Word(row, id) ^ 0xB4C346BCu, Word(row, name) ^ 0xA8DC4E9Cu,
                unchecked(Word(row, display) - 0xF570AA20u),
                unchecked(Word(row, id - 4) - 0x9CE5CF99u), offset);
        }

        private static int EntryPictureSize(ReadOnlySpan<byte> row)
        {
            const ulong key = 0x7215F155BABD0682ul;
            int found = 0;
            for (int start = 10; start < row.Length; start++)
            {
                int length = (BinaryPrimitives.ReadUInt16LittleEndian(row[(start - 2)..]) ^ 0x083E) - 0x16;
                if (length is < 3 or > 256 || length > row.Length - start) continue;
                bool valid = true;
                for (int pos = 0; pos < length && valid; pos += 8)
                {
                    int count = Math.Min(8, length - pos);
                    ulong word = 0;
                    for (int i = 0; i < count; i++) word |= (ulong)row[start + pos + i] << (i * 8);
                    word = unchecked(word - key);
                    for (int i = 0; i < count; i++)
                    {
                        byte ch = (byte)(word >> (i * 8));
                        if (ch is < 32 or >= 127) { valid = false; break; }
                    }
                }
                if (valid)
                {
                    if (found != 0) return -1;
                    found = length + 2;
                }
            }
            return found;
        }

        private static int ItemOffset(ReadOnlySpan<byte> row, bool beta)
        {
            if (row.Length < 24) return -1;
            int relative = row.Slice(8, beta ? 8 : 9).IndexOf(beta ? BetaItems : LiveItems);
            if (relative < 0) return -1;
            int marker = relative + 8;
            // Both layouts use a one-slot enterCostItems array, with an explicit
            // empty item or an ID/count pair. Reject accidental marker matches.
            ushort item = BinaryPrimitives.ReadUInt16LittleEndian(row[(marker + 4)..]);
            if (beta ? item is not (0x1C4A or 0x1CDA) : item is not (0x3F87 or 0x3F03)) return -1;
            return marker;
        }

        private static int EnumOffset(ReadOnlySpan<byte> row, uint zero)
        {
            int found = -1;
            for (int i = 0; i <= row.Length - 4; i++)
            {
                uint value = unchecked(Word(row, i) - zero);
                if (value is 0 or >= 1000) continue;
                if (found >= 0) return -1;
                found = i;
            }
            return found;
        }

        private static int Unique(ReadOnlySpan<byte> row, ReadOnlySpan<byte> marker)
        {
            int index = row.IndexOf(marker);
            return index < 0 || row[(index + marker.Length)..].IndexOf(marker) >= 0 ? -1 : index;
        }

        private static int Bit(ulong value, int bit) => (int)((value >> bit) & 1);
        private static uint Word(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
    }
}

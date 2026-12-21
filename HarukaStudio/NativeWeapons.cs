using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;

namespace HarukaStudio
{
    public sealed record NativeWeapon(uint Id, uint NameHash, uint DescHash,
        string Icon, int RankLevel, uint PromoteId, int Offset);

    /// <summary>Verified weapon identity fields in the 7.2.0 native layout.</summary>
    public static class NativeWeapons
    {
        private const int MaxRowSize = 4096;

        public static IReadOnlyList<NativeWeapon> Inspect(ReadOnlySpan<byte> data)
        {
            if (data.Length is < 128 or > 8 * 1024 * 1024 || !IsRowStart(data[4..])) return null;

            var rows = new List<NativeWeapon>();
            var ids = new HashSet<uint>();
            int offset = 4;
            // The first word is opaque metadata. Boundaries require both a verified
            // row tag and the encoded icon prefix; neither row counts nor IDs are fixed.
            while (offset < data.Length && rows.Count < 16384)
            {
                int end = offset + 1;
                int limit = Math.Min(data.Length, offset + MaxRowSize);
                while (end < limit && !IsRowStart(data[end..])) end++;
                if (end == limit && end != data.Length) return null;
                var row = data[offset..end];
                if (!ReadRow(row, offset, out var weapon) || !ids.Add(weapon.Id)) return null;
                rows.Add(weapon);
                offset = end;
            }
            return offset == data.Length && rows.Count != 0 ? rows : null;
        }

        private static bool IsRowStart(ReadOnlySpan<byte> row)
        {
            const int iconStart = 22;
            if (row.Length < iconStart + 8) return false;
            uint tag = Word(row, 0);
            if (tag is not (0xB1FABED5u or 0xB1FABCD5u)) return false;
            return unchecked(BinaryPrimitives.ReadUInt64LittleEndian(row[iconStart..]) - 0xD1A7515D0A96DEE2ul) == 0x70697571455F4955ul;
        }

        private static bool ReadRow(ReadOnlySpan<byte> row, int offset, out NativeWeapon result)
        {
            result = null;
            if (row.Length is < 128 or > MaxRowSize || !IsRowStart(row)) return false;
            // This terminal marker closes every independently checked record, so
            // truncation or trailing bytes cannot silently shift the tail fields.
            if (Word(row, row.Length - 4) != 0x2223BD27u) return false;

            const int iconStart = 22;
            int length = BinaryPrimitives.ReadUInt16LittleEndian(row[(iconStart - 2)..]) ^ 0x211E;
            if (length is < 14 or > 256 || row.Length - iconStart - length < 24) return false;
            string icon = DecodeIcon(row.Slice(iconStart, length), 0xD1A7515D0A96DEE2ul, false);
            if (icon == null) return false;
            int iconEnd = iconStart + length;

            const ulong awakenKey = 0x4EF1C6388F896F6Ful;
            Span<byte> awakenMarker = stackalloc byte[8];
            BinaryPrimitives.WriteUInt64LittleEndian(awakenMarker, 0x70697571455F4955ul ^ awakenKey);
            int awakenStart = row[iconEnd..].IndexOf(awakenMarker);
            if (awakenStart < 0) return false;
            awakenStart += iconEnd;
            if (awakenStart < 7 || row[(awakenStart + 8)..].IndexOf(awakenMarker) >= 0) return false;
            int awakenLength = BinaryPrimitives.ReadUInt16LittleEndian(row[(awakenStart - 2)..]) - 0x9091;
            if (awakenLength is < 14 or > 256 || row.Length - awakenStart < awakenLength ||
                DecodeIcon(row.Slice(awakenStart, awakenLength), awakenKey, true) == null) return false;

            int rank = 0;
            uint id = unchecked(Word(row, iconEnd) - 0xE8A713A9u);
            uint name = unchecked((Word(row, 4) ^ 0x9F0DB416u) - 0x5F744A98u);
            uint desc = unchecked((Word(row, 12) ^ 0x2F93591Du) - 0x42AE40B8u);
            uint promote = unchecked(Word(row, row.Length - 16) - 0x3C70C6F3u);
            if (!SetRank(ref rank, Word(row, awakenStart - 6) ^ 0xB1AAE3D3u) ||
                !SetRank(ref rank, Word(row, awakenStart - 7) ^ 0xB1AAE3D3u)) return false;
            if (id == 0 || id > 1_000_000 || promote == 0 || promote > 1_000_000 || name == 0 || rank == 0) return false;
            result = new(id, name, desc, icon, rank, promote, offset);
            return true;
        }

        private static bool SetRank(ref int rank, uint value)
        {
            if (value is < 1 or > 5) return true;
            if (rank != 0) return false;
            rank = (int)value;
            return true;
        }

        private static string DecodeIcon(ReadOnlySpan<byte> encoded, ulong key, bool xor)
        {
            Span<byte> decoded = stackalloc byte[encoded.Length];
            for (int offset = 0; offset < encoded.Length; offset += 8)
            {
                int count = Math.Min(8, encoded.Length - offset);
                ulong word = 0;
                for (int i = 0; i < count; i++) word |= (ulong)encoded[offset + i] << (8 * i);
                word = xor ? word ^ key : unchecked(word - key);
                for (int i = 0; i < count; i++)
                {
                    byte ch = (byte)(word >> (8 * i));
                    if (ch != '_' && !(ch is >= (byte)'A' and <= (byte)'Z') &&
                        !(ch is >= (byte)'a' and <= (byte)'z') && !(ch is >= (byte)'0' and <= (byte)'9')) return null;
                    decoded[offset + i] = ch;
                }
            }
            return decoded.StartsWith("UI_EquipIcon_"u8) ? Encoding.ASCII.GetString(decoded) : null;
        }

        private static uint Word(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
    }
}

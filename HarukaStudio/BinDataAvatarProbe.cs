using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;

namespace HarukaStudio
{
    public sealed record BinDataAvatarField(uint Id, uint NameHash, uint DescHash, string Icon, string SideIcon,
        int IdOffset, int NameHashOffset, int DescHashOffset, uint SkillDepotId, IReadOnlyList<uint> CandSkillDepotIds,
        uint AvatarPromoteId = 0);

    public sealed record BinDataAvatarResult(int Count, IReadOnlyList<BinDataAvatarField> Fields, bool IsBeta752 = false);

    public static class BinDataAvatarProbe
    {
        private static ReadOnlySpan<byte> RowMarker => [0xE7, 0x65];
        private static ReadOnlySpan<byte> SideMask => [0x62, 0xAE, 0x99, 0x98, 0x11, 0xA7, 0xAE, 0xF7];
        private static ReadOnlySpan<byte> IconMask => [0x7C, 0xFA, 0x08, 0x35, 0x0D, 0x94, 0x28, 0x04];
        // First eight bytes of UI_AvatarIcon_ in the main icon field.
        private static ReadOnlySpan<byte> EncodedIconStart => [0x29, 0xB3, 0x57, 0x74, 0x7B, 0xF5, 0x5C, 0x65];

        public static BinDataAvatarResult Inspect(ReadOnlySpan<byte> data)
        {
            const int limit = 256 * 1024;
            const int firstRow = 4;
            const int expectedCount = 169;
            if (Beta752AvatarProbe.HasHeader(data))
                return Beta752AvatarProbe.Inspect(data);
            // This header/row-count pair is verified in the 7.2.0 table. The general
            // count encoding is unknown, so a row-aligned prefix is not a complete table.
            if (data.Length > limit || data.Length < firstRow + 2 ||
                BinaryPrimitives.ReadUInt32LittleEndian(data) != 0x36F2A080 || !data[firstRow..].StartsWith(RowMarker))
                return null;
            var fields = new List<BinDataAvatarField>();
            var ids = new HashSet<uint>();
            int start = firstRow;
            while (start < data.Length)
            {
                var remaining = data[start..];
                int next = remaining[RowMarker.Length..].IndexOf(RowMarker);
                int size = next < 0 ? remaining.Length : RowMarker.Length + next;
                var field = ReadRow(remaining[..size], start, next < 0);
                if (field == null || !ids.Add(field.Id) || fields.Count == expectedCount)
                    return null;
                fields.Add(field);
                start += size;
            }
            return fields.Count == expectedCount ? new BinDataAvatarResult(fields.Count, fields) : null;
        }

        private static BinDataAvatarField ReadRow(ReadOnlySpan<byte> row, int start, bool last)
        {
            Span<byte> repeatedDescription = stackalloc byte[4];
            // The three observed layouts have zero, one or two additional 4-byte values
            // before the side icon. ID and name hash precede this variable section.
            for (int sideStart = 130; sideStart <= 138; sideStart += 4)
            {
                string side = ReadIcon(row, sideStart, 0x519E, SideMask, "UI_AvatarIcon_Side_"u8);
                if (side == null) continue;
                int descOffset = sideStart + side.Length;
                if (row.Length < descOffset + 4) continue;
                int searchStart = descOffset + 4;
                int next = row[searchStart..].IndexOf(EncodedIconStart);
                if (next < 0) continue;
                int iconStart = searchStart + next;
                string icon = ReadIcon(row, iconStart, 0x0584, IconMask, "UI_AvatarIcon_"u8);
                if (icon == null || row.Length - iconStart - icon.Length < 36) continue;
                // The opaque tail ends with one of two verified markers. In the final
                // 7.2.0 record the tail occupies exactly 57 bytes through end of file.
                ushort tail = BinaryPrimitives.ReadUInt16LittleEndian(row[^2..]);
                if (tail is not (0x9D34 or 0x596A)) continue;
                if (last && (row.Length - iconStart - icon.Length != 57 || tail != 0x596A)) continue;
                var suffix = side.AsSpan("UI_AvatarIcon_Side_".Length);
                if (side != icon && !icon.AsSpan("UI_AvatarIcon_".Length).SequenceEqual(suffix)) continue;

                uint id = unchecked(BinaryPrimitives.ReadUInt32LittleEndian(row[2..]) - 0x1E56284Fu);
                uint name = unchecked(BinaryPrimitives.ReadUInt32LittleEndian(row[22..]) - 0xB37BFAECu);
                uint desc = unchecked(BinaryPrimitives.ReadUInt32LittleEndian(row[descOffset..]) - 0x2A82EEA2u);
                if (id == 0 || name == 0 || desc == 0) continue;
                // A second encoding of the same hash occurs after the main icon in all 169 rows.
                BinaryPrimitives.WriteUInt32LittleEndian(repeatedDescription, desc ^ 0xBDB5D1D3u);
                if (row[(iconStart + icon.Length + 28)..].IndexOf(repeatedDescription) < 0) continue;
                if (!ReadDepotFields(row[descOffset..iconStart], out uint depotId, out var candidates)) continue;
                // The optional four-byte tail follows avatarPromoteId in the long layout.
                int promoteOffset = row.Length - (tail == 0x596A ? 4 : 8);
                uint promoteId = BinaryPrimitives.ReadUInt32LittleEndian(row[promoteOffset..]) ^ 0x596A3972u;
                if (promoteId == 0) continue;
                return new(id, name, desc, icon, side, start + 2, start + 22, start + descOffset, depotId, candidates, promoteId);
            }
            return null;
        }

        private static bool ReadDepotFields(ReadOnlySpan<byte> fields, out uint depotId, out uint[] candidates)
        {
            depotId = 0;
            candidates = Array.Empty<uint>();
            if (fields.Length < 60) return false;
            // The promotion reward list adds 16 bytes. Two 7.2 records carry another
            // 8-byte value in this section; the following scalar identifies its end.
            int depot = 24, candidateOffset = 16;
            if (BinaryPrimitives.ReadUInt32LittleEndian(fields[12..]) == 0x5E51F866u)
            {
                bool extra = BinaryPrimitives.ReadUInt32LittleEndian(fields[32..]) != 0x64567837u;
                depot = extra ? 48 : 40;
                candidateOffset = extra ? 32 : 24;
                if (BinaryPrimitives.ReadUInt32LittleEndian(fields[(depot - 8)..]) != 0x64567837u) return false;
            }
            depotId = BinaryPrimitives.ReadUInt32LittleEndian(fields[depot..]) ^ 0xACE0D260u;
            if (depotId == 0 || fields.Length - depot - candidateOffset < 4) return false;

            var list = fields[(depot + candidateOffset)..];
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(list) ^ 0x4B784C97u;
            if (length is not (1 or 8)) return true; // Optional array is absent.
            if (list.Length < 4 + (int)length * 4) return false;
            candidates = new uint[length];
            for (int i = 0; i < candidates.Length; i++)
                candidates[i] = unchecked(BinaryPrimitives.ReadUInt32LittleEndian(list[(4 + 4 * i)..]) - 0x05D85825u);
            return true;
        }

        internal static string ReadIcon(ReadOnlySpan<byte> row, int offset, int lengthBias, ReadOnlySpan<byte> mask,
            ReadOnlySpan<byte> prefix)
        {
            if (offset > row.Length) return null;
            int length = BinaryPrimitives.ReadUInt16LittleEndian(row[(offset - 2)..]) - lengthBias;
            if (length <= prefix.Length || length > 64 || length > row.Length - offset) return null;
            Span<byte> decoded = stackalloc byte[length];
            for (int i = 0; i < length; i++)
            {
                byte b = (byte)(row[offset + i] ^ mask[i % mask.Length]);
                if (i < prefix.Length ? b != prefix[i] : b != '_' && !char.IsAsciiLetterOrDigit((char)b)) return null;
                decoded[i] = b;
            }
            return Encoding.ASCII.GetString(decoded);
        }
    }
}

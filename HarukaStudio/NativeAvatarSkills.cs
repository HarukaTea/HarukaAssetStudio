using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;

namespace HarukaStudio
{
    public sealed record NativeAvatarSkill(uint Id, uint NameHash, uint DescHash, uint ProudSkillGroupId,
        string Icon, float? CdTime);

    public static class NativeAvatarSkills
    {
        public static bool IsBeta752(ReadOnlySpan<byte> data) => Beta752SkillTables.ReadSkills(data) != null;

        private const int RowCount = 1176;
        private static ReadOnlySpan<byte> Marker => [0xC5, 0x8C, 0x66, 0x0F, 0x88, 0xEB, 0x2C, 0x16, 0x88, 0xEB, 0x2C, 0x16];
        private static ReadOnlySpan<byte> IconMask => [0x9B, 0xA2, 0xC3, 0x51, 0x1A, 0x75, 0xF3, 0xDC];

        public static IReadOnlyList<NativeAvatarSkill> Inspect(ReadOnlySpan<byte> data)
        {
            var beta = Beta752SkillTables.ReadSkills(data);
            if (beta != null) return beta;
            // The 7.2.0 table header, size and record count were verified together.
            if (data.Length != 141702 || BinaryPrimitives.ReadUInt32LittleEndian(data) != 0x99403300 ||
                !IsRowHeader(data[4..])) return null;

            var skills = new List<NativeAvatarSkill>(RowCount);
            var ids = new HashSet<uint>();
            int start = 4;
            for (int end = start + 8; end <= data.Length; end++)
            {
                if (end < data.Length && !IsRowHeader(data[end..])) continue;
                var skill = ReadRow(data[start..end]);
                if (skill == null || !ids.Add(skill.Id) || skills.Count == RowCount) return null;
                skills.Add(skill);
                start = end;
            }
            return skills.Count == RowCount ? skills : null;
        }

        private static bool IsRowHeader(ReadOnlySpan<byte> row) =>
            row.Length >= 8 && (BinaryPrimitives.ReadUInt64LittleEndian(row) & 0x0F8CBBE621BDA20Ful) == 0x0800120421858001ul;

        private static int Bit(ReadOnlySpan<byte> row, int index, int bit) => (row[index] >> bit) & 1;

        private static NativeAvatarSkill ReadRow(ReadOnlySpan<byte> row)
        {
            if (row.Length < 74) return null;
            int marker = row.IndexOf(Marker);
            int descOffset = 9 + Bit(row, 0, 6) - Bit(row, 2, 1) + 4 * Bit(row, 3, 3);
            if (marker < descOffset + 4) return null;

            // The presence bits select fixed-width optional fields around the internal marker.
            int idOffset = marker + 26 - Bit(row, 0, 5) + Bit(row, 3, 2) - Bit(row, 3, 7) +
                4 * Bit(row, 5, 2) + Bit(row, 6, 1) + Bit(row, 7, 5);
            if (Bit(row, 5, 6) != 0)
            {
                int abilityOffset = idOffset - (5 - Bit(row, 0, 5) + Bit(row, 7, 6));
                if (abilityOffset > row.Length - 2) return null;
                int size = BinaryPrimitives.ReadUInt16LittleEndian(row[abilityOffset..]) ^ 0x1A0B;
                idOffset += 2 + size;
            }

            bool hasGroup = Bit(row, 1, 2) == 0;
            int tail = 4 * (Bit(row, 1, 3) + Bit(row, 3, 1) + Bit(row, 4, 3) + Bit(row, 6, 5)) + Bit(row, 6, 6);
            int nameOffset = row.Length - tail - (hasGroup ? 8 : 4);
            int iconEnd = nameOffset - 4;
            if (idOffset > iconEnd - 4) return null;

            int afterCooldown = iconEnd;
            string icon = null;
            if (Bit(row, 0, 7) != 0)
            {
                // In all 1,116 named icons the length and identifier end at this boundary.
                int minOffset = Math.Max(idOffset + 4, iconEnd - 66);
                for (int offset = minOffset; offset <= iconEnd - 3; offset++)
                {
                    int length = iconEnd - offset - 2;
                    if (BinaryPrimitives.ReadUInt16LittleEndian(row[offset..]) != 0x5D65 + length) continue;
                    icon = ReadIcon(row[(offset + 2)..iconEnd]);
                    if (icon == null) continue;
                    afterCooldown = offset;
                    break;
                }
                if (icon == null) return null;
            }
            float? cdTime = null;
            if (Bit(row, 7, 4) != 0)
            {
                int cdOffset = afterCooldown - 4 - 4 * (1 - Bit(row, 1, 4));
                if (cdOffset < idOffset + 4) return null;
                cdTime = BitConverter.UInt32BitsToSingle(BinaryPrimitives.ReadUInt32LittleEndian(row[cdOffset..]) ^ 0x07F5C0D7u);
                if (!float.IsFinite(cdTime.Value) || cdTime.Value < 0) return null;
            }
            uint id = BinaryPrimitives.ReadUInt32LittleEndian(row[idOffset..]) ^ 0xD5F9B2FFu;
            uint name = unchecked((BinaryPrimitives.ReadUInt32LittleEndian(row[nameOffset..]) ^ 0x619201E9u) - 0x35A664F7u);
            uint desc = unchecked(BinaryPrimitives.ReadUInt32LittleEndian(row[descOffset..]) - 0x6701F2C4u);
            uint group = hasGroup ? unchecked(BinaryPrimitives.ReadUInt32LittleEndian(row[(nameOffset + 4)..]) - 0xD5F869E3u) : 0;
            return id == 0 || name == 0 || desc == 0 || hasGroup && group == 0 ? null : new(id, name, desc, group, icon, cdTime);
        }

        private static string ReadIcon(ReadOnlySpan<byte> bytes)
        {
            Span<byte> result = stackalloc byte[bytes.Length];
            for (int i = 0; i < result.Length; i++)
            {
                byte value = (byte)(bytes[i] ^ IconMask[i % IconMask.Length]);
                if (value != '_' && !char.IsAsciiLetterOrDigit((char)value)) return null;
                result[i] = value;
            }
            return Encoding.ASCII.GetString(result);
        }
    }
}

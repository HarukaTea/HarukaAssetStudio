using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace HarukaStudio
{
    public sealed record NativeProudSkillOpen(uint GroupId, uint PromoteLevel);
    public sealed record NativeSkillDepotRow(uint Id, IReadOnlyList<uint> Skills, uint EnergySkill,
        IReadOnlyList<NativeProudSkillOpen> InherentProudSkills);

    public static class NativeSkillDepot
    {
        public static bool IsBeta752(ReadOnlySpan<byte> data) => Beta752SkillTables.ReadDepots(data) != null;

        private static ReadOnlySpan<byte> RowPrefix => [0x8F, 0x5F, 0x72, 0x7A, 0x42, 0x3B, 0x42, 0x3B, 0x42, 0x3B];
        private static ReadOnlySpan<byte> FourSkills => [0x20, 0xFC, 0xB7, 0xB3];
        private static ReadOnlySpan<byte> FiveInherentSlots => [0x50, 0x09, 0xD8, 0xAE];

        public static IReadOnlyList<NativeSkillDepotRow> Inspect(ReadOnlySpan<byte> data)
        {
            var beta = Beta752SkillTables.ReadDepots(data);
            if (beta != null) return beta;
            // This header and 171 records were verified together in the 7.2.0 payload.
            if (data.Length < 4 || data.Length > 256 * 1024 || ReadUInt(data) != 0xBBC7B8C5u) return null;
            var rows = new List<NativeSkillDepotRow>(171);
            var ids = new HashSet<uint>();
            int offset = 4;
            while (rows.Count < 171)
            {
                ReadOnlySpan<byte> row = data[offset..];
                if (row.Length < 18 || !row[4..].StartsWith(RowPrefix) ||
                    row[0] is not (0x2B or 0x2D or 0x1B or 0x1D) || row[1] is not (0x57 or 0x5F or 0x6F)) return null;
                uint id = unchecked(ReadUInt(row[14..]) - 0x7AF4E7ACu);
                if (id == 0 || !ids.Add(id)) return null;

                int skillOffset = Find(row, FourSkills, 18, 66);
                if (skillOffset < 0 || row.Length - skillOffset < 20) return null;
                var skills = new uint[4];
                for (int i = 0; i < skills.Length; i++)
                    skills[i] = unchecked(ReadUInt(row[(skillOffset + 4 + i * 4)..]) - 0xD26295D2u);

                int inherentOffset = Find(row, FiveInherentSlots, skillOffset + 56, skillOffset + 146);
                if (inherentOffset < 0) return null;
                bool hasEnergySkill = (row[0] & 0x20) != 0;
                uint energySkill = hasEnergySkill
                    ? unchecked((ReadUInt(row[(inherentOffset - 4)..]) ^ 0x9CABu) - 0xC9236701u) : 0;
                int cursor = inherentOffset + 4;
                var inherent = new NativeProudSkillOpen[5];
                for (int i = 0; i < inherent.Length; i++)
                {
                    if (row.Length - cursor < 2) return null;
                    ushort tag = BinaryPrimitives.ReadUInt16LittleEndian(row[cursor..]);
                    cursor += 2;
                    uint group = 0, promoteLevel = 0;
                    if (tag is 0xB83F or 0xB837)
                    {
                        if (row.Length - cursor < 4) return null;
                        group = ReadUInt(row[cursor..]) ^ 0x7220C69Eu;
                        cursor += 4;
                        if (tag == 0xB837)
                        {
                            if (row.Length - cursor < 4) return null;
                            // Only promotion levels 1 and 4 occur with this field.
                            promoteLevel = ReadUInt(row[cursor..]) switch
                            {
                                0x1A755055 => 1,
                                0x1A75505A => 4,
                                _ => 0
                            };
                            if (promoteLevel == 0) return null;
                            cursor += 4;
                        }
                    }
                    else if (tag != 0xB83E) return null;
                    inherent[i] = new(group, promoteLevel);
                }
                rows.Add(new(id, skills, energySkill, inherent));
                offset += cursor;
            }
            return offset == data.Length ? rows : null;
        }

        private static uint ReadUInt(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadUInt32LittleEndian(data);

        private static int Find(ReadOnlySpan<byte> row, ReadOnlySpan<byte> marker, int first, int last)
        {
            if (row.Length - first < marker.Length) return -1;
            int end = Math.Min(row.Length, last + marker.Length);
            int index = row[first..end].IndexOf(marker);
            return index < 0 ? -1 : first + index;
        }
    }
}

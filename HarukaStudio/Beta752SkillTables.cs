using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;

namespace HarukaStudio
{
    // CN 7.2.52 layouts. Boundaries and presence bits, rather than known IDs,
    // absolute offsets, payload digests or table sizes, select the fields.
    internal static class Beta752SkillTables
    {
        private static ReadOnlySpan<byte> FourSkills => [0x1F, 0x33, 0x4C, 0x5E];
        private static ReadOnlySpan<byte> BeforeSkills => [0x8A, 0xAF, 0x9C, 0x21, 0xC7, 0xE5, 0xC7, 0xE5, 0xC7, 0xE5];
        private static ReadOnlySpan<byte> FiveSlots => [0xE9, 0x33, 0x8B, 0x16];
        private static ReadOnlySpan<byte> SkillHead => [0x57, 0x30, 0x12, 0xC4, 0x1E, 0x00, 0xA1];
        private static ReadOnlySpan<byte> SkillTail => [0xA7, 0x24, 0xA2, 0x9A, 0xFC, 0x14, 0xC9, 0x81, 0xFC, 0x14, 0xC9, 0x81];

        internal static bool IsSkillHeader(ReadOnlySpan<byte> data) => data.Length >= 8 &&
            (BinaryPrimitives.ReadUInt64LittleEndian(data) & 0xE7AD2F31706D1839ul) == 0x20002001702D1001ul;

        internal static IReadOnlyList<NativeSkillDepotRow> ReadDepots(ReadOnlySpan<byte> data)
        {
            if (data.Length < 64 || data.Length > 2 * 1024 * 1024) return null;
            var rows = new List<NativeSkillDepotRow>();
            var ids = new HashSet<uint>();
            int start = 4;
            while (start < data.Length)
            {
                if (rows.Count >= 10000) return null;
                var remaining = data[start..];
                int marker = Find(remaining, FourSkills, 10, 512);
                if (marker < 14 || marker + 20 > remaining.Length ||
                    !remaining.Slice(marker - 10, 10).SequenceEqual(BeforeSkills)) return null;

                // Optional strings/arrays before this four-byte flag word vary in size.
                // Its bit 21 records whether energySkill is present (159 old depots).
                int flags = -1;
                for (int p = 0; p <= marker - 14; p++)
                {
                    if ((Word(remaining, p) & 0xFFD9003Fu) != 0x1DC10030u) continue;
                    if (flags >= 0) return null;
                    flags = p;
                }
                if (flags < 0) return null;
                bool hasEnergy = (remaining[flags + 2] & 0x20) == 0;
                uint energy = hasEnergy ? unchecked(Word(remaining, marker - 14) - 0x18F06Au) : 0;
                if (hasEnergy && energy == 0) return null;
                var skills = new uint[4];
                for (int i = 0; i < skills.Length; i++) skills[i] = Word(remaining, marker + 4 + 4 * i) ^ 0x120378F6u;

                int inherent = Find(remaining, FiveSlots, marker + 20, marker + 128);
                if (inherent < 0) return null;
                int cursor = inherent + 4;
                var opens = new NativeProudSkillOpen[5];
                for (int i = 0; i < opens.Length; i++)
                {
                    if (cursor + 2 > remaining.Length) return null;
                    ushort tag = BinaryPrimitives.ReadUInt16LittleEndian(remaining[cursor..]);
                    cursor += 2;
                    uint group = 0, promote = 0;
                    if (tag is 0x9F3A or 0x9F42)
                    {
                        if (cursor + 4 > remaining.Length) return null;
                        group = unchecked(Word(remaining, cursor) + 0x842u) ^ 0x07710A97u;
                        cursor += 4;
                        if (group == 0) return null;
                        if (tag == 0x9F3A)
                        {
                            if (cursor + 4 > remaining.Length) return null;
                            promote = Word(remaining, cursor) switch { 0x4026D330u => 1u, 0x4026D335u => 4u, _ => 0u };
                            if (promote == 0) return null;
                            cursor += 4;
                        }
                    }
                    else if (tag != 0x9F41) return null;
                    opens[i] = new(group, promote);
                }
                // Traveler depots contain one optional word between the five slots and ID.
                if ((remaining[flags + 1] & 2) == 0) cursor += 4;
                if (cursor + 4 > remaining.Length) return null;
                uint id = Word(remaining, cursor) ^ 0x0A40A46Cu;
                if (id == 0 || !ids.Add(id)) return null;
                rows.Add(new(id, skills, energy, opens));
                start += cursor + 4;
            }
            return rows.Count > 0 ? rows : null;
        }

        internal static IReadOnlyList<NativeAvatarSkill> ReadSkills(ReadOnlySpan<byte> data)
        {
            if (data.Length < 64 || data.Length > 8 * 1024 * 1024 || !IsSkillHeader(data[4..])) return null;
            var rows = new List<NativeAvatarSkill>();
            var ids = new HashSet<uint>();
            int start = 4;
            for (int end = start + 8; end <= data.Length; end++)
            {
                if (end < data.Length && !IsSkillHeader(data[end..])) continue;
                var row = ReadSkill(data[start..end]);
                if (row == null || !ids.Add(row.Id) || rows.Count >= 100000) return null;
                rows.Add(row);
                start = end;
            }
            return rows.Count > 0 ? rows : null;
        }

        private static NativeAvatarSkill ReadSkill(ReadOnlySpan<byte> row)
        {
            if (row.Length < 48 || row.Length > 4096) return null;
            int head = row.IndexOf(SkillHead), tail = row.IndexOf(SkillTail);
            if (head < 9 || head > 512 || tail < head + 20 ||
                row.Length - tail != 21 + 4 * Bit(row, 2, 1) + 4 * Bit(row, 5, 7) - Bit(row, 1, 2)) return null;

            int iconEnd = tail - Bit(row, 1, 7) - Bit(row, 0, 1) - Bit(row, 0, 6) - Bit(row, 4, 3);
            int afterFields = iconEnd;
            string icon = null;
            if (Bit(row, 3, 3) == 0)
            {
                // The encrypted identifier ends at a boundary selected by optional bits.
                for (int p = Math.Max(head + 7, iconEnd - 514); p < iconEnd - 2; p++)
                {
                    int length = BinaryPrimitives.ReadUInt16LittleEndian(row[p..]) ^ 0xD31F;
                    if (length <= 0 || p + 2 + length != iconEnd) continue;
                    string candidate = ReadIcon(row.Slice(p + 2, length));
                    if (candidate == null) continue;
                    if (icon != null) return null;
                    icon = candidate;
                    afterFields = p;
                }
                if (icon == null) return null;
            }
            int idOffset = afterFields - (16 - 4 * Bit(row, 1, 1) + 4 * Bit(row, 1, 5));
            byte flags = row[head - 1];
            int descOffset = head + 26 + 4 * Bit(row, 5, 6) + 4 * ((flags >> 2) & 1) - 2 * ((flags >> 1) & 1)
                - 8 * ((flags >> 3) & 1) + 4 * Bit(row, 6, 1) + 8 * Bit(row, 6, 6) + 4 * Bit(row, 4, 7)
                - Bit(row, 0, 2) - (flags & 1) + Bit(row, 7, 3) + Bit(row, 4, 6) - Bit(row, 1, 6);
            if (descOffset < head + 7 || descOffset + 4 > idOffset || idOffset + 8 > afterFields) return null;

            uint id = Word(row, idOffset) ^ 0x2F6D531Eu;
            uint name = unchecked(Word(row, idOffset + 4) - 0xD4226E20u);
            uint desc = unchecked((Word(row, descOffset) ^ 0x095A06ABu) - 0xD89E9474u);
            uint group = 0;
            if (Bit(row, 2, 1) != 0)
            {
                if (tail + 24 > row.Length) return null;
                group = unchecked((Word(row, tail + 20) ^ 0x05C088E9u) - 0x5C9Au);
                if (group == 0) return null;
            }
            float? cooldown = null;
            if (Bit(row, 5, 6) != 0)
            {
                int offset = descOffset - (10 + 4 * Bit(row, 6, 1) - Bit(row, 0, 2) + 4 * Bit(row, 4, 7) - Bit(row, 1, 6));
                if (offset < head + 7 || offset + 4 > descOffset) return null;
                uint bits = unchecked((Word(row, offset) ^ 0x6C77B21Fu) - 0x09295B54u);
                cooldown = BitConverter.UInt32BitsToSingle(bits);
                if (!float.IsFinite(cooldown.Value) || cooldown.Value < 0) return null;
            }
            return id == 0 || name == 0 || desc == 0 ? null : new(id, name, desc, group, icon, cooldown);
        }

        private static string ReadIcon(ReadOnlySpan<byte> encoded)
        {
            if (encoded.Length > 512) return null;
            Span<byte> decoded = stackalloc byte[encoded.Length];
            Span<byte> word = stackalloc byte[8];
            for (int i = 0; i < encoded.Length; i += 8)
            {
                word.Clear();
                int length = Math.Min(8, encoded.Length - i);
                encoded.Slice(i, length).CopyTo(word);
                ulong value = unchecked(BinaryPrimitives.ReadUInt64LittleEndian(word) - 0x33481FE24C4E2CE1ul);
                BinaryPrimitives.WriteUInt64LittleEndian(word, value);
                word[..length].CopyTo(decoded[i..]);
            }
            foreach (byte value in decoded)
                if (value != '_' && !char.IsAsciiLetterOrDigit((char)value)) return null;
            return Encoding.ASCII.GetString(decoded);
        }

        private static int Bit(ReadOnlySpan<byte> row, int index, int bit) => (row[index] >> bit) & 1;
        private static uint Word(ReadOnlySpan<byte> row, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(row[offset..]);
        private static int Find(ReadOnlySpan<byte> row, ReadOnlySpan<byte> marker, int first, int last)
        {
            if (first < 0 || first + marker.Length > row.Length) return -1;
            int end = Math.Min(row.Length, last + marker.Length);
            int relative = row[first..end].IndexOf(marker);
            return relative < 0 ? -1 : first + relative;
        }
    }
}

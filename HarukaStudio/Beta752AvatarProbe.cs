using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;

namespace HarukaStudio
{
    internal static class Beta752AvatarProbe
    {
        private const int MaxRows = 4096;
        private static ReadOnlySpan<byte> SideStart => [0x9A, 0xF1, 0x90, 0xE1, 0x29, 0x7C, 0xC6, 0xB4];
        private static ReadOnlySpan<byte> SideKey => [0xCF, 0xB8, 0xCF, 0xA0, 0x5F, 0x1D, 0xB2, 0xD5];
        private static ReadOnlySpan<byte> IconStart => [0x3F, 0x3E, 0xC6, 0xDF, 0x0D, 0xC3, 0x33, 0x9F];

        // Match the record encoding, not a particular table size or character count.
        // The opaque count word is not used to infer a schema for another build.
        internal static bool HasHeader(ReadOnlySpan<byte> bytes) =>
            bytes.Length is >= 300 and <= 2 * 1024 * 1024 && IsRowStart(bytes[4..]);

        internal static BinDataAvatarResult Inspect(ReadOnlySpan<byte> data)
        {
            var fields = new List<BinDataAvatarField>();
            var ids = new HashSet<uint>();
            for (int start = 4; start < data.Length;)
            {
                var remaining = data[start..];
                if (fields.Count == MaxRows || !IsRowStart(remaining)) return null;

                // Three in-field byte pairs also match the marker in this table.
                // Validate the ID at the next candidate before using it as a boundary.
                int end = 14;
                while (end < remaining.Length && !IsRowStart(remaining[end..])) end++;
                var field = ReadRow(remaining[..end], start);
                if (field == null || !ids.Add(field.Id)) return null;
                fields.Add(field);
                start += end;
            }
            return fields.Count > 0 ? new(fields.Count, fields, IsBeta752: true) : null;
        }

        private static uint Word(ReadOnlySpan<byte> row, int offset) =>
            BinaryPrimitives.ReadUInt32LittleEndian(row[offset..]);

        private static bool IsRowStart(ReadOnlySpan<byte> row) =>
            row.Length >= 14 && row[0] == 0x89 && row[1] == 0x17 &&
            (Word(row, 10) ^ 0x55AA97A5u) is >= 10000000 and <= 11100000;

        private static BinDataAvatarField ReadRow(ReadOnlySpan<byte> row, int start)
        {
            if (row.Length is < 296 or > 504) return null;
            int sideStart = row.IndexOf(SideStart);
            if (sideStart is < 152 or > 166) return null;
            string side = BinDataAvatarProbe.ReadIcon(row, sideStart, 0x4731, SideKey, "UI_AvatarIcon_Side_"u8);
            if (side == null) return null;
            int sideEnd = sideStart + side.Length;
            int iconStart = row.IndexOf(IconStart);
            if (iconStart < sideEnd + 32) return null;
            string icon = ReadMainIcon(row, iconStart);
            if (icon == null || (icon != side && icon != "UI_AvatarIcon_" + side["UI_AvatarIcon_Side_".Length..])) return null;

            // Optional fields put the two encodings of descTextMapHash at different
            // positions. Require both to decode to the same value.
            int descOffset = -1;
            uint desc = 0;
            ReadOnlySpan<int> positions = [4, 12];
            foreach (int position in positions)
            {
                int candidate = sideEnd + position;
                uint hash = Word(row, candidate) ^ 0x2247750Cu;
                uint repeated = hash ^ 0x163B920Eu;
                if (Word(row, row.Length - 4) != repeated && Word(row, row.Length - 5) != repeated &&
                    Word(row, row.Length - 12) != repeated) continue;
                if (descOffset != -1 || hash == 0) return null;
                descOffset = candidate;
                desc = hash;
            }
            if (descOffset == -1) return null;

            // The short layout stores the depot immediately after the description.
            // The long layouts add 8 or 12 bytes. Only one position may decode
            // to a depot ID in the range observed in this build.
            int depotOffset = descOffset + 4;
            if (descOffset == sideEnd + 12)
            {
                depotOffset = sideEnd + 24;
                bool first = IsDepot(Word(row, depotOffset) ^ 0x6FB37AAEu);
                bool second = IsDepot(Word(row, depotOffset + 4) ^ 0x6FB37AAEu);
                if (first == second) return null;
                if (second) depotOffset += 4;
            }
            uint depot = Word(row, depotOffset) ^ 0x6FB37AAEu;
            var candidates = ReadCandidates(row[depotOffset..iconStart]);
            uint name = unchecked(Word(row, 14) + 0x3F18E1E8u) ^ 0x0CE037C4u;
            if (!IsDepot(depot) || candidates == null || name == 0) return null;
            // Avatar promotion groups are independent of both avatar and skill-depot IDs.
            // This marker and field matched all 169 shared rows, including travelers.
            ReadOnlySpan<byte> promoteMarker = [0xD1, 0xF1, 0x7A, 0xA7];
            var betweenDepotAndIcon = row[depotOffset..iconStart];
            int promoteOffset = betweenDepotAndIcon.IndexOf(promoteMarker);
            if (promoteOffset < 0 || promoteOffset + 8 > betweenDepotAndIcon.Length ||
                betweenDepotAndIcon[(promoteOffset + 4)..].IndexOf(promoteMarker) >= 0) return null;
            uint promoteId = Word(betweenDepotAndIcon, promoteOffset + 4) ^ 0xE5A9D38Bu;
            if (promoteId == 0) return null;
            return new(Word(row, 10) ^ 0x55AA97A5u, name, desc, icon, side,
                start + 10, start + 14, start + descOffset, depot, candidates, promoteId);
        }

        private static bool IsDepot(uint value) => value is > 0 and < 100000;

        private static uint[] ReadCandidates(ReadOnlySpan<byte> segment)
        {
            uint[] result = Array.Empty<uint>();
            ReadOnlySpan<int> positions = [12, 28];
            foreach (int at in positions)
            {
                if (at + 4 > segment.Length) continue;
                int count = Word(segment, at) switch { 0x5DE90126 => 1, 0x5DE9012D => 8, _ => 0 };
                if (count == 0) continue;
                if (result.Length != 0 || at + 4 + count * 4 > segment.Length) return null;
                result = new uint[count];
                for (int i = 0; i < count; i++)
                {
                    uint depot = Word(segment, at + 4 + i * 4) ^ 0x6DF01741u;
                    if (!IsDepot(depot)) return null;
                    result[i] = depot;
                }
            }
            return result;
        }

        private static string ReadMainIcon(ReadOnlySpan<byte> row, int offset)
        {
            int length = BinaryPrimitives.ReadUInt16LittleEndian(row[(offset - 2)..]) ^ 0x0B16;
            if (length is < 15 or > 64 || length > row.Length - offset) return null;
            Span<byte> plain = stackalloc byte[64];
            plain.Clear();
            row.Slice(offset, length).CopyTo(plain);
            for (int i = 0; i < length; i += 8)
            {
                var word = plain.Slice(i, 8);
                ulong value = BinaryPrimitives.ReadUInt64LittleEndian(word);
                BinaryPrimitives.WriteUInt64LittleEndian(word, unchecked(value - 0x3DBF61979E66F4EAul));
            }
            return Encoding.ASCII.GetString(plain[..length]);
        }
    }
}

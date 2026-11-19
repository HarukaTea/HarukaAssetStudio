using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace HarukaStudio
{
    // CN beta 7.2.52 record layout. The 6,371 shared rows were checked against
    // their earlier exports; new rows use exactly the same field rules.
    internal static class Beta752ProudSkills
    {
        private static ReadOnlySpan<byte> RowSuffix => [0x61, 0x30, 0xCD, 0x2C, 0x79];
        private static ReadOnlySpan<byte> ParametersMarker => [0xE7, 0x34, 0xD3, 0x08];
        private static ReadOnlySpan<byte> DescriptionsMarker => [0xA5, 0xA5, 0xFD, 0x86];
        private static ReadOnlySpan<byte> AfterName => [0x00, 0x70, 0xA6, 0x6F, 0xAF, 0xD7, 0x68];

        internal static bool MatchesEnvelope(ReadOnlySpan<byte> data, byte xorKey)
        {
            // The leading word encodes table metadata. Do not freeze that word,
            // the byte length, or the row count when recognizing an expanded table.
            if (data.Length < 300 || data.Length > 32 * 1024 * 1024 || (data[4] ^ xorKey) is not (8 or 9))
                return false;
            for (int i = 0; i < RowSuffix.Length; i++)
                if ((data[5 + i] ^ xorKey) != RowSuffix[i]) return false;
            return true;
        }

        internal static IReadOnlyList<NativeProudSkill> Read(ReadOnlySpan<byte> data)
        {
            if (!MatchesEnvelope(data, 0)) return null;
            var rows = new List<NativeProudSkill>();
            var ids = new HashSet<uint>();
            int offset = 4;
            while (offset < data.Length)
            {
                var remaining = data[offset..];
                if (remaining.Length < 6 || remaining[0] is not (8 or 9) || !remaining[1..].StartsWith(RowSuffix))
                    return null;
                int next = remaining[6..].IndexOf(RowSuffix);
                int size = next < 0 ? remaining.Length : next + 5;
                // Bound work and reject malformed, concatenated or truncated rows.
                if (size is < 290 or > 4096) return null;
                var row = ReadRow(remaining[..size], offset);
                if (row == null || !ids.Add(row.Id)) return null;
                rows.Add(row);
                offset += size;
            }
            return rows.Count > 0 && offset == data.Length ? rows : null;
        }

        private static NativeProudSkill ReadRow(ReadOnlySpan<byte> row, int offset)
        {
            // The first 25 values matched every shared row's prior export. This
            // build has five additional zero-valued float slots before the flags.
            const int parameterCount = 30;
            const int descriptionCount = 20;
            int marker = row.IndexOf(ParametersMarker);
            int list = row.IndexOf(DescriptionsMarker);
            if (marker < 10 || list < 8 ||
                row[(marker + 4)..].IndexOf(ParametersMarker) >= 0 ||
                row[(list + 4)..].IndexOf(DescriptionsMarker) >= 0) return null;
            int parameters = marker + 4;
            int presence = parameters + parameterCount * 4;
            int descriptions = list + 4;
            if (presence + 4 > list - 8 || descriptions + descriptionCount * 4 + 17 > row.Length)
                return null;

            // These flags follow the parameter array. One optional byte before
            // the name hash is absent when bit 1 of the third flag byte is set.
            int name = descriptions + descriptionCount * 4 + 4 + (1 - ((row[presence + 2] >> 1) & 1));
            if (name + 12 > row.Length || row[name + 4] is < 0xFA or > 0xFD ||
                !row[(name + 5)..].StartsWith(AfterName)) return null;

            uint id = unchecked(Word(row, row.Length - 4) - 0x5672BC4Fu);
            uint group = Word(row, list - 4) ^ 0xDBF51E68u;
            uint level = unchecked(Word(row, row.Length - 12) - 0xEB61C1EBu);
            // The group is read independently: some real rows do not use Id/100.
            if (id == 0 || group == 0 || level is 0 or > 99 || id % 100 != level || name + 12 > row.Length - 12)
                return null;

            var values = new float[parameterCount];
            for (int i = 0; i < values.Length; i++)
            {
                uint bits = unchecked(Word(row, parameters + i * 4) + 0x25310CB2u) ^ 0x604875FEu;
                values[i] = BitConverter.UInt32BitsToSingle(bits);
                if (!float.IsFinite(values[i])) return null;
            }
            var hashes = new uint[descriptionCount];
            for (int i = 0; i < hashes.Length; i++)
                hashes[i] = unchecked(Word(row, descriptions + i * 4) - 0x9B96CEF7u);
            return new(id, group, (int)level,
                unchecked(Word(row, name) - 0x720EAC55u),
                unchecked(Word(row, list - 8) - 0x47C9E39Bu), values, hashes, offset);
        }

        private static uint Word(ReadOnlySpan<byte> data, int offset) =>
            BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
    }
}

using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace HarukaStudio
{
    public sealed record NativeProudSkill(uint Id, uint GroupId, int Level, uint NameHash, uint DescHash,
        float[] Parameters, uint[] ParameterDescriptions, int Offset);

    public static class NativeProudSkills
    {
        // CN 7.2 ProudSkillExcelConfigData. The six-byte row prefix has two
        // observed variants, differing only in its first byte.
        private static ReadOnlySpan<byte> RowSuffix => [0x6C, 0x1A, 0xD8, 0xC5, 0x49];
        private static ReadOnlySpan<byte> AfterName =>
            [0x82, 0x21, 0xE8, 0x8B, 0x71, 0xE8, 0xE7, 0x70, 0x71, 0xE8, 0xE7, 0x70];
        private static ReadOnlySpan<byte> BeforeDescriptions => [0x61, 0x81, 0x22, 0x6D];

        internal static bool MatchesEnvelope(ReadOnlySpan<byte> data, byte xorKey)
        {
            if (Beta752ProudSkills.MatchesEnvelope(data, xorKey)) return true;
            uint mask = xorKey * 0x01010101u;
            return data.Length == 2132778 && (Word(data, 0) ^ mask) == 0xC702E177 &&
                (Word(data, data.Length - 4) ^ mask) == 0x440CFCD0;
        }

        public static IReadOnlyList<NativeProudSkill> Read(ReadOnlySpan<byte> data)
        {
            if (Beta752ProudSkills.MatchesEnvelope(data, 0)) return Beta752ProudSkills.Read(data);
            const int rowCount = 6371;
            if (!MatchesEnvelope(data, 0))
                return null;

            var records = new List<NativeProudSkill>(rowCount);
            var ids = new HashSet<uint>();
            int offset = 4;
            while (offset < data.Length)
            {
                var remaining = data[offset..];
                if (records.Count == rowCount || remaining.Length < 6 || remaining[0] is not (0x16 or 0x17)
                    || !remaining[1..].StartsWith(RowSuffix))
                    return null;
                int nextSuffix = remaining[6..].IndexOf(RowSuffix);
                int rowSize = nextSuffix < 0 ? remaining.Length : nextSuffix + 5;
                var record = ReadRow(remaining[..rowSize], offset);
                if (record == null || !ids.Add(record.Id))
                    return null;
                records.Add(record);
                offset += rowSize;
            }
            return records.Count == rowCount ? records : null;
        }

        private static NativeProudSkill ReadRow(ReadOnlySpan<byte> row, int offset)
        {
            const int paramCount = 25;
            const int descCount = 20;
            const int afterParams = 6 + paramCount * 4;
            if (row.Length < afterParams)
                return null;
            int marker = row[afterParams..].IndexOf(AfterName);
            if (marker < 4)
                return null;
            int nameOffset = afterParams + marker - 4;
            if (nameOffset + 36 > row.Length)
                return null;
            int relative = row[(nameOffset + 32)..].IndexOf(BeforeDescriptions);
            if (relative < 4)
                return null;
            int listMarker = nameOffset + 32 + relative;
            int descriptions = listMarker + BeforeDescriptions.Length;
            if (descriptions + descCount * 4 > row.Length)
                return null;

            // Optional fields shift the ID and level independently. Read both and
            // check the level against the decimal suffix of the native record ID.
            for (int idOffset = nameOffset + 24; idOffset <= nameOffset + 28; idOffset += 4)
            {
                uint id = Word(row, idOffset) ^ 0x3735B1D5u;
                uint group = Word(row, idOffset + 4) ^ 0xF6FDB5F0u;
                int level = (int)(id % 100);
                if (id is 0 or > 9999999 || group is 0 or > 65535 || level is < 1 or > 15)
                    continue;
                uint levelWord = 0x43457C7Bu + (uint)level;
                if (Word(row, listMarker - 4) != levelWord && Word(row, listMarker - 5) != levelWord)
                    continue;
                uint beforeId = Word(row, idOffset - 4);
                int descOffset = beforeId is 0x911A42BF or 0x911A42BD or 0x911A42BA ? idOffset - 8 : idOffset - 4;

                var parameters = new float[paramCount];
                for (int i = 0; i < parameters.Length; i++)
                {
                    parameters[i] = BitConverter.UInt32BitsToSingle(Word(row, 6 + i * 4) ^ 0xF4A5719Bu);
                    if (!float.IsFinite(parameters[i]))
                        return null;
                }
                var textHashes = new uint[descCount];
                for (int i = 0; i < textHashes.Length; i++)
                    textHashes[i] = Word(row, descriptions + i * 4) ^ 0x79DE8E23u;
                return new(id, group, level, Word(row, nameOffset) ^ 0x0EE3A93Du,
                    unchecked(Word(row, descOffset) - 0x17740F91u), parameters, textHashes, offset);
            }
            return null;
        }

        private static uint Word(ReadOnlySpan<byte> data, int offset) =>
            BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
    }
}

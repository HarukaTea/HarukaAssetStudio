using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace HarukaStudio
{
    public sealed record NativeMaterialSource(uint Id, uint[] TextHashes, uint[] JumpHashes,
        uint[] DungeonIds, uint[] DungeonGroup, int Offset);

    public static class NativeMaterialSources
    {
        // These are fixed-size array tags, not a digest or encoded table row count.
        public static bool IsBeta752(ReadOnlySpan<byte> data) => data.Length >= 10 && Word(data, 6) == 0x9F61C7B3;

        internal static bool MatchesEnvelope(ReadOnlySpan<byte> data, byte xor)
        {
            if (data.Length < 112 || data.Length > 8 * 1024 * 1024) return false;
            uint tag = Word(data, 6) ^ ((uint)xor * 0x01010101u);
            return tag == 0x9F61C7B3 || tag == 0xD8E94FA7;
        }

        public static IReadOnlyList<NativeMaterialSource> Read(ReadOnlySpan<byte> data)
        {
            if (!MatchesEnvelope(data, 0)) return null;
            bool beta = IsBeta752(data);
            uint marker = beta ? 0x9F61C7B3u : 0xD8E94FA7u;
            var starts = new List<int>();
            for (int p = 6; p <= data.Length - 4; p++)
                if (Word(data, p) == marker) starts.Add(p);
            if (starts.Count == 0 || starts.Count > 100000) return null;
            var rows = new List<NativeMaterialSource>(starts.Count);
            var ids = new HashSet<uint>();
            for (int index = 0; index < starts.Count; index++)
            {
                int start = starts[index], end = index + 1 < starts.Count ? starts[index + 1] : data.Length;
                var row = data[start..end];
                if (row.Length < 106 || row.Length > 16384) return null;
                int jump = Find(row, beta ? 0x31C9FA83u : 0xC89869DFu, 32);
                int text = beta ? 4 : Find(row, 0x408EB68Bu, 32) + 4;
                int dungeon = beta ? Find(row, 0x5D31C3FEu, jump + 32) + 4 : 4;
                if (jump < 4 || jump > row.Length - 32 || text < 4 || text > row.Length - 32 ||
                    dungeon < 4 || dungeon > row.Length - 24) return null;
                // Both releases contain two empty jumpList objects. A changed layout is rejected.
                int list = beta ? 36 : 28;
                if (Word(row, list) != (beta ? 0x4A2B83F6u : 0xDF6EFBD9u) ||
                    Word(row, list + 4) != (beta ? 0x1D771D77u : 0x8AFB8AFBu)) return null;
                uint id;
                if (beta) id = unchecked((Word(row, jump - 4) ^ 0xD27B1F87u) - 0x1E017Fu);
                else
                {
                    if (jump > row.Length - 36) return null;
                    id = unchecked(Word(row, jump + 32) + 0x14495u) ^ 0x5F400000u;
                }
                if (id == 0 || !ids.Add(id)) return null;
                var texts = new uint[8];
                var jumps = new uint[7];
                var dungeons = new uint[6];
                for (int i = 0; i < texts.Length; i++)
                    texts[i] = beta ? Word(row, text + 4 * i) ^ 0xB16430CFu : unchecked(Word(row, text + 4 * i) - 0x0AA88533u);
                for (int i = 0; i < jumps.Length; i++)
                    jumps[i] = beta ? unchecked(Word(row, jump + 4 + 4 * i) + 0x3F425D10u) ^ 0xC0692C5Du : unchecked(Word(row, jump + 4 + 4 * i) + 0x5F0684E9u);
                for (int i = 0; i < dungeons.Length; i++)
                    dungeons[i] = beta ? unchecked(Word(row, dungeon + 4 * i) + 0x97Cu) ^ 0xD39DDFDDu : unchecked(Word(row, dungeon + 4 * i) + 0x1380u) ^ 0x0D147BF0u;
                uint[] group = [];
                int offset = start;
                if (beta)
                {
                    int gap = dungeon - 4 - (jump + 32);
                    if (gap != 0 && gap != 20) return null;
                    if (gap == 20)
                    {
                        if (Word(row, jump + 32) != 0xD89B399Cu) return null;
                        group = new uint[4];
                        for (int i = 0; i < 4; i++) group[i] = Word(row, jump + 36 + 4 * i) ^ 0x04F88004u;
                    }
                    // The final field is dungeonList; truncation cannot silently discard its tail.
                    if (index == starts.Count - 1 && dungeon + 24 != row.Length) return null;
                }
                else
                {
                    // In 7.2.0 the optional four-domain group precedes dungeonList.
                    // Offset identifies the verified array tag, rather than guessing a row header.
                    if (start >= 18 && BinaryPrimitives.ReadUInt16LittleEndian(data[(start - 18)..]) == 0x1613)
                    {
                        group = new uint[4];
                        for (int i = 0; i < 4; i++) group[i] = unchecked(Word(data, start - 16 + 4 * i) - 0x27F884F5u);
                        offset = start - 18;
                    }
                    if (index == starts.Count - 1 && jump + 36 != row.Length) return null;
                }
                rows.Add(new NativeMaterialSource(id, texts, jumps, dungeons, group, offset));
            }
            return rows;
        }

        private static uint Word(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
        private static int Find(ReadOnlySpan<byte> data, uint marker, int from)
        {
            for (int p = Math.Max(0, from); p <= data.Length - 4; p++) if (Word(data, p) == marker) return p;
            return -1;
        }
    }
}

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace HarukaStudio
{
    public sealed record NativePromotionCost(uint Id, uint Count);
    public sealed record NativePromotionRow(uint GroupId, uint PromoteLevel, uint CoinCost,
        uint UnlockMaxLevel, uint RequiredPlayerLevel, IReadOnlyList<NativePromotionCost> CostItems, int Offset);
    public sealed record NativePromotionResult(bool IsWeapon, bool IsBeta752, IReadOnlyList<NativePromotionRow> Rows);

    public static class NativePromotions
    {
        private enum Format { None, LiveAvatar, LiveWeapon, BetaAvatar, BetaWeapon }

        public static NativePromotionResult Inspect(ReadOnlySpan<byte> data)
        {
            if (data.Length is < 50 or > 8 * 1024 * 1024) return null;
            Format format = Classify(BinaryPrimitives.ReadUInt16LittleEndian(data[4..]));
            if (format == Format.None) return null;
            bool beta = format is Format.BetaAvatar or Format.BetaWeapon;
            bool weapon = format is Format.LiveWeapon or Format.BetaWeapon;
            var rows = new List<NativePromotionRow>();
            var keys = new HashSet<(uint Group, uint Level)>();
            int position = 4;
            try
            {
                // The initial metadata word is opaque. Validate complete records
                // through EOF without freezing a table length, row count or ID list.
                while (position < data.Length)
                {
                    int start = position;
                    ushort tag = Half(data, ref position);
                    if (Classify(tag) != format) return null;
                    int fields = Fields(tag);
                    bool hasLevel = (fields & 1) != 0;
                    bool hasPlayerLevel = (fields & 2) != 0;
                    bool hasCoin = (fields & 4) != 0;
                    uint group, level = 0, coin = 0, unlock, player = 0;
                    IReadOnlyList<NativePromotionCost> items;
                    if (!weapon)
                    {
                        if (beta) SkipProperties(data, ref position, beta, 4);
                        uint groupWord = Word(data, ref position);
                        group = beta ? unchecked(groupWord + 0x30Au) ^ 0xDDF1786Au
                            : unchecked(groupWord - 0xA896DCEBu);
                        unlock = beta ? Word(data, ref position) ^ 0x51B97998u : 0;
                        items = ReadItems(data, ref position, beta, 4);
                        if (hasCoin)
                        {
                            uint word = Word(data, ref position);
                            coin = beta ? word ^ 0xFE5709A9u : unchecked(word - 0x6E7DDA4Bu);
                        }
                        if (!beta) unlock = Word(data, ref position) ^ 0xDF00CDC8u;
                        if (hasPlayerLevel)
                        {
                            uint word = Word(data, ref position);
                            player = beta ? unchecked((word ^ 0x413AC595u) - 0x3Eu) : word ^ 0x762A94E1u;
                        }
                        if (!beta) SkipProperties(data, ref position, beta, 4);
                        if (hasLevel) level = Word(data, ref position) ^ (beta ? 0x0B0FEE70u : 0x4890F667u);
                    }
                    else
                    {
                        if (beta && hasCoin) coin = Word(data, ref position) ^ 0xFA8ED674u;
                        if (!beta && hasLevel) level = Word(data, ref position) ^ 0x8AEFE61Cu;
                        if (beta && hasPlayerLevel) player = unchecked(Word(data, ref position) - 0x18A13676u);
                        if (beta && hasLevel) level = unchecked(Word(data, ref position) - 0x05D92D7Du);
                        uint unlockWord = Word(data, ref position);
                        unlock = beta ? unlockWord ^ 0x3FDA2782u : unchecked((unlockWord ^ 0x17E3B608u) - 6u);
                        if (!beta && hasCoin) coin = Word(data, ref position) ^ 0xD88A82FBu;
                        if (!beta && hasPlayerLevel) player = Word(data, ref position) ^ 0xCBC45615u;
                        group = !beta ? unchecked(Word(data, ref position) - 0x9D27A660u) : 0;
                        items = ReadItems(data, ref position, beta, 3);
                        if (beta) group = unchecked(Word(data, ref position) - 0xF796F0DCu);
                        SkipProperties(data, ref position, beta, 5);
                    }
                    if (group == 0 || level > 99 || unlock is 0 or > 1000 || player > 1000 || !keys.Add((group, level)))
                        return null;
                    rows.Add(new(group, level, coin, unlock, player, items, start));
                }
            }
            catch (InvalidDataException)
            {
                return null;
            }
            return rows.Count > 0 ? new(weapon, beta, rows) : null;
        }

        private static Format Classify(ushort tag) => tag switch
        {
            0xDFE2 or 0xDFFA or 0xDE3A or 0xDE5A => Format.LiveAvatar,
            0x39D8 or 0x3A20 or 0x3AA0 => Format.LiveWeapon,
            0x337F or 0x339F or 0x33A3 or 0x33B3 => Format.BetaAvatar,
            0x5872 or 0x5866 or 0x586E => Format.BetaWeapon,
            _ => Format.None
        };

        // Presence combinations observed and verified across both complete tables.
        // Bits in the returned mask mean promotion level, player level, coin cost.
        private static int Fields(ushort tag) => tag switch
        {
            0xDFE2 or 0x39D8 or 0x337F or 0x5872 => 0,
            0xDFFA or 0x339F => 1,
            0xDE3A or 0x3A20 or 0x33A3 or 0x5866 => 3,
            _ => 7
        };

        private static IReadOnlyList<NativePromotionCost> ReadItems(ReadOnlySpan<byte> data, ref int position, bool beta, int count)
        {
            Expect(data, ref position, beta ? (count == 4 ? 0x58668D79u : 0x58668D7Eu)
                : (count == 4 ? 0x08072C00u : 0x08072C07u));
            var items = new NativePromotionCost[count];
            for (int i = 0; i < items.Length; i++)
            {
                ushort tag = Half(data, ref position);
                bool empty = tag == (beta ? 0x1C4A : 0x3F87);
                bool onlyCount = tag == (beta ? 0x1C5A : 0x3F83);
                bool both = tag == (beta ? 0x1CDA : 0x3F03);
                if (!empty && !onlyCount && !both) throw new InvalidDataException("Unknown promotion item flags.");
                uint id = 0, value = 0;
                if (beta && both) id = Word(data, ref position) ^ 0xF45B8C0Au;
                if (!empty) value = unchecked(Word(data, ref position) - (beta ? 0x7C66B076u : 0xDF9EFAC4u));
                if (!beta && both) id = unchecked(Word(data, ref position) + 0x3FD7u) ^ 0xDFB537E4u;
                // Some real placeholder rows retain a count while omitting the item ID.
                items[i] = new(id, value);
            }
            return items;
        }

        private static void SkipProperties(ReadOnlySpan<byte> data, ref int position, bool beta, int count)
        {
            Expect(data, ref position, beta ? (count == 4 ? 0x792CCD36u : 0x792CCD35u)
                : (count == 4 ? 0x7AEF199Du : 0x7AEF199Cu));
            for (int i = 0; i < count; i++)
            {
                ushort tag = Half(data, ref position);
                bool noValue = tag == (beta ? 0xBF2B : 0x90E0);
                bool hasValue = tag == (beta ? 0xBFAB : 0x9160);
                if (!noValue && !hasValue) throw new InvalidDataException("Unknown promotion property flags.");
                _ = Word(data, ref position); // Property type; outside the material-cost preview.
                if (hasValue) _ = Word(data, ref position);
            }
        }

        private static ushort Half(ReadOnlySpan<byte> data, ref int position)
        {
            if (position > data.Length - 2) throw new InvalidDataException("Truncated promotion record.");
            ushort result = BinaryPrimitives.ReadUInt16LittleEndian(data[position..]);
            position += 2;
            return result;
        }

        private static uint Word(ReadOnlySpan<byte> data, ref int position)
        {
            if (position > data.Length - 4) throw new InvalidDataException("Truncated promotion record.");
            uint result = BinaryPrimitives.ReadUInt32LittleEndian(data[position..]);
            position += 4;
            return result;
        }

        private static void Expect(ReadOnlySpan<byte> data, ref int position, uint value)
        {
            if (Word(data, ref position) != value) throw new InvalidDataException("Promotion list marker mismatch.");
        }
    }
}

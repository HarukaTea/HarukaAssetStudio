using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace HarukaStudio
{
    public sealed record NativePromotionCost(uint Id, uint Count);
    public sealed record NativePromotionRow(uint GroupId, uint PromoteLevel, uint CoinCost,
        uint UnlockMaxLevel, uint RequiredPlayerLevel, IReadOnlyList<NativePromotionCost> CostItems, int Offset);
    public sealed record NativePromotionResult(bool IsWeapon, IReadOnlyList<NativePromotionRow> Rows);

    public static class NativePromotions
    {
        private enum Format { None, LiveAvatar, LiveWeapon }

        public static NativePromotionResult Inspect(ReadOnlySpan<byte> data)
        {
            if (data.Length is < 50 or > 8 * 1024 * 1024) return null;
            Format format = Classify(BinaryPrimitives.ReadUInt16LittleEndian(data[4..]));
            if (format == Format.None) return null;
            bool weapon = format == Format.LiveWeapon;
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
                        group = unchecked(Word(data, ref position) - 0xA896DCEBu);
                        items = ReadItems(data, ref position, 4);
                        if (hasCoin) coin = unchecked(Word(data, ref position) - 0x6E7DDA4Bu);
                        unlock = Word(data, ref position) ^ 0xDF00CDC8u;
                        if (hasPlayerLevel) player = Word(data, ref position) ^ 0x762A94E1u;
                        SkipProperties(data, ref position, 4);
                        if (hasLevel) level = Word(data, ref position) ^ 0x4890F667u;
                    }
                    else
                    {
                        if (hasLevel) level = Word(data, ref position) ^ 0x8AEFE61Cu;
                        unlock = unchecked((Word(data, ref position) ^ 0x17E3B608u) - 6u);
                        if (hasCoin) coin = Word(data, ref position) ^ 0xD88A82FBu;
                        if (hasPlayerLevel) player = Word(data, ref position) ^ 0xCBC45615u;
                        group = unchecked(Word(data, ref position) - 0x9D27A660u);
                        items = ReadItems(data, ref position, 3);
                        SkipProperties(data, ref position, 5);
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
            return rows.Count > 0 ? new(weapon, rows) : null;
        }

        private static Format Classify(ushort tag) => tag switch
        {
            0xDFE2 or 0xDFFA or 0xDE3A or 0xDE5A => Format.LiveAvatar,
            0x39D8 or 0x3A20 or 0x3AA0 => Format.LiveWeapon,
            _ => Format.None
        };

        // Presence combinations observed and verified across both complete tables.
        // Bits in the returned mask mean promotion level, player level, coin cost.
        private static int Fields(ushort tag) => tag switch
        {
            0xDFE2 or 0x39D8 => 0,
            0xDFFA => 1,
            0xDE3A or 0x3A20 => 3,
            _ => 7
        };

        private static IReadOnlyList<NativePromotionCost> ReadItems(ReadOnlySpan<byte> data, ref int position, int count)
        {
            Expect(data, ref position, count == 4 ? 0x08072C00u : 0x08072C07u);
            var items = new NativePromotionCost[count];
            for (int i = 0; i < items.Length; i++)
            {
                ushort tag = Half(data, ref position);
                bool empty = tag == 0x3F87;
                bool onlyCount = tag == 0x3F83;
                bool both = tag == 0x3F03;
                if (!empty && !onlyCount && !both) throw new InvalidDataException("Unknown promotion item flags.");
                uint id = 0, value = 0;
                if (!empty) value = unchecked(Word(data, ref position) - 0xDF9EFAC4u);
                if (both) id = unchecked(Word(data, ref position) + 0x3FD7u) ^ 0xDFB537E4u;
                // Some real placeholder rows retain a count while omitting the item ID.
                items[i] = new(id, value);
            }
            return items;
        }

        private static void SkipProperties(ReadOnlySpan<byte> data, ref int position, int count)
        {
            Expect(data, ref position, count == 4 ? 0x7AEF199Du : 0x7AEF199Cu);
            for (int i = 0; i < count; i++)
            {
                ushort tag = Half(data, ref position);
                bool noValue = tag == 0x90E0;
                bool hasValue = tag == 0x9160;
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

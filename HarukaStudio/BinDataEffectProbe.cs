using System;
using System.Collections.Generic;
using System.Text;

namespace HarukaStudio
{
    public sealed record BinDataEffectField(int Offset, int Length, string Name, string Action);

    public sealed record BinDataEffectResult(bool HasSignature, int Count, IReadOnlyList<BinDataEffectField> Fields)
    {
        public bool Recognized => HasSignature && Count >= 2;
    }

    public static class BinDataEffectProbe
    {
        // Shared bytes at offsets 1..17 in the 7.2.0 samples. Byte zero varies.
        private static ReadOnlySpan<byte> Signature =>
            [0x22, 0xE3, 0xE0, 0x69, 0x36, 0xB2, 0x4B, 0x3A, 0xAE, 0x07, 0xB7, 0xB2, 0x15, 0x46, 0xB3, 0x53, 0x6C];

        public static BinDataEffectResult Inspect(ReadOnlySpan<byte> data)
        {
            bool hasSignature = data.Length > Signature.Length && data.Slice(1, Signature.Length).SequenceEqual(Signature);
            var fields = new List<BinDataEffectField>();
            int count = 0;
            for (int i = 0; i + 3 < data.Length; i++)
            {
                // Each observed marker precedes a one-byte length and that many ASCII bytes.
                if (data[i + 2] != 0 || !(data[i] == 0x75 && data[i + 1] == 0x95 || data[i] == 0x13 && data[i + 1] == 0x6B))
                    continue;

                int length = data[i + 3];
                int start = i + 4;
                if (length > data.Length - start)
                    continue;
                var value = data.Slice(start, length);
                if (!IsEffectName(value))
                    continue;

                if (count < 100)
                {
                    // The effectPattern lists for these action types match the same-version
                    // ConfigAbility_UGCAvatar_Beyd and ConfigAbility_UGCAvatar_Beyd_Brawl exports.
                    string action = data[i] == 0x75 ? "FireEffect" : "AttachEffect";
                    fields.Add(new BinDataEffectField(i + 3, length, Encoding.ASCII.GetString(value), action));
                }
                count++;
                i = start + length - 1;
            }
            return new BinDataEffectResult(hasSignature, count, fields);
        }

        private static bool IsEffectName(ReadOnlySpan<byte> value)
        {
            if (value.StartsWith("Beyd_"u8))
                value = value[5..];
            if (!value.StartsWith("Eff_"u8))
                return false;

            bool sawSeparator = false;
            bool hasSegment = false;
            foreach (byte b in value[4..])
            {
                if (b == '_')
                {
                    if (!hasSegment)
                        return false;
                    sawSeparator = true;
                    hasSegment = false;
                }
                else if (char.IsAsciiLetterOrDigit((char)b))
                    hasSegment = true;
                else
                    return false;
            }
            return sawSeparator && hasSegment;
        }
    }
}

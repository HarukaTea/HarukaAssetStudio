using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;

namespace HarukaStudio
{
    public sealed record NativeMaterial(uint Id, uint NameHash, uint DescHash, string Icon, int? RankLevel, int Offset);

    public static class NativeMaterials
    {
        // Callers use this only after Inspect has validated all parsed records.
        public static bool IsBeta752(ReadOnlySpan<byte> data) => data.Length >= 8 && IsHeader(Word(data, 4), true);

        internal static bool MatchesEnvelope(ReadOnlySpan<byte> data, byte xor)
        {
            if (data.Length < 95 || data.Length > 8 * 1024 * 1024) return false;
            uint head = Word(data, 4) ^ ((uint)xor * 0x01010101u);
            return IsHeader(head, true) || IsHeader(head, false);
        }

        public static IReadOnlyList<NativeMaterial> Inspect(ReadOnlySpan<byte> data)
        {
            if (!MatchesEnvelope(data, 0)) return null;
            bool beta = IsBeta752(data);
            var starts = new List<int>();
            for (int p = 4; p <= data.Length - 4; p++)
                if (IsHeader(Word(data, p), beta)) starts.Add(p);
            if (starts.Count == 0 || starts.Count > 100000) return null;
            var rows = new List<NativeMaterial>(starts.Count);
            var ids = new HashSet<uint>();
            for (int index = 0; index < starts.Count; index++)
            {
                int start = starts[index], end = index + 1 < starts.Count ? starts[index + 1] : data.Length;
                var row = data[start..end];
                if (row.Length < 91 || row.Length > 65536) return null;
                uint wireFlags = Word(row, 0), flags = beta ? Normalize(wireFlags) : wireFlags;
                int namePosition, descPosition, iconPosition, idPosition;
                bool hasIcon;
                if (beta)
                {
                    namePosition = 4 + 4 * Bit(flags, 14);
                    iconPosition = namePosition + 8 * Bit(flags, 4) + 4 * Bit(flags, 3) + 4 * Bit(flags, 1);
                    hasIcon = (wireFlags & 0x400) == 0;
                }
                else
                {
                    namePosition = 4;
                    iconPosition = 16 + 4 * (Bit(flags, 6) + Bit(flags, 8));
                    hasIcon = (flags & 0x10) != 0;
                }
                if (iconPosition < namePosition + 4 || iconPosition > row.Length - 4) return null;
                string icon = null;
                int iconEnd = iconPosition;
                if (hasIcon)
                {
                    int encodedLength = BinaryPrimitives.ReadUInt16LittleEndian(row[iconPosition..]);
                    int length = beta ? (encodedLength ^ 0x5D2E) - 0x59 : encodedLength ^ 0x211E;
                    if (length < 1 || length > 1024 || length > row.Length - iconPosition - 2) return null;
                    icon = DecodeIcon(row.Slice(iconPosition + 2, length), beta);
                    if (icon == null) return null;
                    iconEnd += 2 + length;
                }
                if (beta)
                {
                    descPosition = iconEnd + 4;
                    idPosition = iconEnd + 16 - 4 * Bit(flags, 1) - 4 * Bit(flags, 7) + 4 * Bit(flags, 15);
                }
                else
                {
                    descPosition = 8 + 4 * Bit(flags, 6);
                    idPosition = iconEnd;
                }
                if (namePosition > row.Length - 4 || descPosition > row.Length - 4 || idPosition > row.Length - 4) return null;
                uint id = beta ? Word(row, idPosition) ^ 0x478AE3BFu : unchecked(Word(row, idPosition) + 0xEC57u) ^ 0xE8A80000u;
                uint name = beta ? unchecked(Word(row, namePosition) + 0x126848F0u) ^ 0x203u : unchecked((Word(row, namePosition) ^ 0x9F0DB414u) - 0x5F744A94u);
                uint desc = beta ? unchecked((Word(row, descPosition) ^ 0xB5524953u) - 0x1E116508u) : unchecked((Word(row, descPosition) ^ 0x2F93591Du) - 0x42AE40B8u);
                // The leading fields belong to the shared Item base class: weapons,
                // relics and furniture can pass those checks too. Material's itemUse
                // array supplies the positive subclass evidence (three objects with
                // 5/3/2 length-prefixed parameters and an optional useOp per object).
                if (id == 0 || !ids.Add(id) || !HasMaterialItemUse(row, idPosition + 4, beta)) return null;
                // Only identity/text/icon fields are validated. Rank, remaining properties and
                // the unparsed final-record tail are not verified; this is not a full decoder
                // or a guarantee that an otherwise valid payload has not been truncated there.
                rows.Add(new NativeMaterial(id, name, desc, icon, null, start));
            }
            return rows;
        }

        private static uint Normalize(uint flags) => unchecked(flags + ((flags & 0x400) != 0 ? 0x400u : 0));
        private static bool IsHeader(uint flags, bool beta) => beta ?
            (flags & 0x41) == 0x40 && (Normalize(flags) >> 16) == 0xB660 :
            (flags & 0xFFFFECABu) == 0xB1FAAC81u;
        private static int Bit(uint value, int bit) => (int)((value >> bit) & 1);
        private static uint Word(ReadOnlySpan<byte> data, int position) => BinaryPrimitives.ReadUInt32LittleEndian(data[position..]);

        private static bool HasMaterialItemUse(ReadOnlySpan<byte> row, int from, bool beta)
        {
            uint arrayTag = beta ? 0xF9A427DCu : 0x06E1AE7Cu;
            uint firstTag = beta ? 0x2D5A0630u : 0x339C7300u;
            bool found = false;
            for (int position = from; position <= row.Length - 10; position++)
            {
                if (Word(row, position) != arrayTag || Word(row, position + 6) != firstTag) continue;
                int cursor = position + 4;
                if (!ReadUseObject(row, ref cursor, beta, firstTag, 5) ||
                    !ReadUseObject(row, ref cursor, beta, beta ? 0x2D5A0636u : 0x339C72FEu, 3) ||
                    !ReadUseObject(row, ref cursor, beta, beta ? 0x2D5A0637u : 0x339C72FDu, 2) ||
                    cursor > row.Length - (beta ? 4 : 8)) continue;
                if (found) return false;
                found = true;
            }
            return found;
        }

        private static bool ReadUseObject(ReadOnlySpan<byte> row, ref int cursor, bool beta, uint tag, int count)
        {
            if (cursor > row.Length - 6) return false;
            ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(row[cursor..]);
            ushort absent = beta ? (ushort)0xC26E : (ushort)0x9F2A;
            ushort present = beta ? (ushort)0xC2EE : (ushort)0x9F0A;
            if ((flags != absent && flags != present) || Word(row, cursor + 2) != tag) return false;
            cursor += 6;
            for (int i = 0; i < count; i++)
            {
                if (cursor > row.Length - 2) return false;
                int length = BinaryPrimitives.ReadUInt16LittleEndian(row[cursor..]) ^ (beta ? 0x25E2 : 0xC8B2);
                cursor += 2;
                if (length > row.Length - cursor) return false;
                cursor += length;
            }
            if (flags == present)
            {
                if (cursor > row.Length - 4) return false;
                cursor += 4;
            }
            return true;
        }

        private static string DecodeIcon(ReadOnlySpan<byte> data, bool beta)
        {
            ulong key = beta ? 0xFD9A1358FEB2B1D2ul : 0xD1A7515D0A96DEE2ul;
            var result = new byte[data.Length];
            for (int position = 0; position < data.Length; position += 8)
            {
                int length = Math.Min(8, data.Length - position);
                ulong encoded = 0;
                for (int i = 0; i < length; i++) encoded |= (ulong)data[position + i] << (8 * i);
                ulong decoded = unchecked(encoded - key);
                for (int i = 0; i < length; i++)
                {
                    byte value = (byte)(decoded >> (8 * i));
                    if (value != '_' && !(value >= 'A' && value <= 'Z') && !(value >= 'a' && value <= 'z') && !(value >= '0' && value <= '9')) return null;
                    result[position + i] = value;
                }
            }
            return Encoding.ASCII.GetString(result);
        }
    }
}

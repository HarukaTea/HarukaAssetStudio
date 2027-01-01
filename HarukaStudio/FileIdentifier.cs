using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace HarukaStudio
{
    public class FileIdentifier
    {
        public Guid guid;
        public int type; //enum { kNonAssetType = 0, kDeprecatedCachedAssetType = 1, kSerializedAssetType = 2, kMetaAssetType = 3 };
        public string pathName;

        //custom
        public string fileName;

        internal string GetUnityGuid(EndianType endian)
        {
            // SerializedFile stores the original 16 bytes in a Guid. Unity prints
            // each of its four words from the least significant hex digit first.
            Span<byte> bytes = stackalloc byte[16];
            guid.TryWriteBytes(bytes);
            const string hex = "0123456789abcdef";
            Span<char> text = stackalloc char[32];
            for (int i = 0; i < bytes.Length; i++)
            {
                byte value = bytes[endian == EndianType.BigEndian ? i ^ 3 : i];
                text[2 * i] = hex[value & 15];
                text[2 * i + 1] = hex[value >> 4];
            }
            return new string(text);
        }

        public override string ToString()
        {
            var sb = new StringBuilder();
            sb.Append($"Guid: {guid} | ");
            sb.Append($"type: {type} | ");
            sb.Append($"pathName: {pathName} | ");
            sb.Append($"fileName: {fileName}");
            return sb.ToString();
        }
    }
}

using System;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HarukaStudio
{
    public enum MiHoYoBinDataType
    {
        None,
        Bytes,
        JSON
    }
    public sealed class MiHoYoBinData : Object
    {
        private static readonly Regex ASCII = new Regex("[^\u0020-\u007E]", RegexOptions.Compiled);

        public static bool Exportable;
        public static bool Encrypted;
        public static byte Key;

        public byte[] RawData;

        public MiHoYoBinData(byte[] rawData)
        {
            RawData = rawData ?? throw new ArgumentNullException(nameof(rawData));
            type = ClassIDType.MiHoYoBinData;
            byteSize = checked((uint)rawData.Length);
        }

        public MiHoYoBinData(ObjectReader reader) : base(reader)
        {
            int length = reader.ReadInt32();
            int remaining = (int)(reader.byteSize - (reader.Position - reader.byteStart));
            if (length <= 0 || length > remaining)
                length = remaining;
            RawData = reader.ReadBytes(length);
        }

        private static readonly JsonSerializerOptions JsonFormat = new()
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        public string AsString => Dump() switch
        {
            string json => json,
            byte[] bytes => ASCII.Replace(Encoding.UTF8.GetString(bytes), string.Empty),
            _ => string.Empty
        };

        public new object Dump()
        {
            var bytes = ResolveData(out var json);
            return json.ValueKind == JsonValueKind.Undefined ? bytes : JsonSerializer.Serialize(json, JsonFormat);
        }

        public MiHoYoBinDataType Type
        {
            get
            {
                ResolveData(out var json);
                return json.ValueKind == JsonValueKind.Undefined ? MiHoYoBinDataType.Bytes : MiHoYoBinDataType.JSON;
            }
        }

        private byte[] ResolveData(out JsonElement json)
        {
            byte key = Encrypted ? Key : (byte)0;
            if (BinDataInspector.TryReadJson(RawData, out json) || key == 0 ||
                BinDataInspector.Inspect(RawData, 0).Recognized)
                return RawData;

            var decoded = new byte[RawData.Length];
            for (int i = 0; i < decoded.Length; i++)
                decoded[i] = (byte)(RawData[i] ^ key);
            BinDataInspector.TryReadJson(decoded, out json);
            return decoded;
        }
    }
}

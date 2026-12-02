using Newtonsoft.Json;
using System.Collections.Specialized;

namespace HarukaStudio
{
    public class Object
    {
        [JsonIgnore]
        public SerializedFile assetsFile;
        [JsonIgnore]
        public ObjectReader reader;
        [JsonIgnore]
        public long m_PathID;
        [JsonIgnore]
        public int[] version;
        [JsonIgnore]
        protected BuildType buildType;
        [JsonIgnore]
        public BuildTarget platform;
        [JsonIgnore]
        public ClassIDType type;
        [JsonIgnore]
        public SerializedType serializedType;
        [JsonIgnore]
        public uint byteSize;

        public virtual string Name => string.Empty;

        // Payload-only assets have no Unity serialization envelope or object reader.
        protected Object() { }

        public Object(ObjectReader reader)
        {
            this.reader = reader;
            reader.Reset();
            assetsFile = reader.assetsFile;
            type = reader.type;
            m_PathID = reader.m_PathID;
            version = reader.version;
            buildType = reader.buildType;
            platform = reader.platform;
            serializedType = reader.serializedType;
            byteSize = reader.byteSize;

            Logger.Verbose($"Reading {type} in {assetsFile.fileName}, PathID {m_PathID}, offset 0x{reader.byteStart:X8}, size 0x{byteSize:X8}.");

            if (platform == BuildTarget.NoTarget)
            {
                var m_ObjectHideFlags = reader.ReadUInt32();
            }
        }

        public virtual string GetHash(bool overrides = false)
        {
            if (type == ClassIDType.Texture2D && overrides)
            {
                var pos = reader.Position;
                reader.Reset();
                var hash = Texture2DExtensions.GetImageHash(new Texture2D(reader));
                reader.Position = pos;
                return hash;
            }

            return ComputeRawHash().ToString("x");
        }

        /// <summary>
        /// Stream object bytes through xxHash without allocating a full raw-data buffer.
        /// Avoids multi-GB LOH pressure when building asset maps over large games .
        /// </summary>
        private ulong ComputeRawHash()
        {
            Logger.Verbose($"Hashing raw data for object {m_PathID} in {assetsFile.fileName}...");
            long pos = reader.Position;
            reader.Reset();

            try { return reader.BaseStream.ComputeHash(byteSize); }
            finally { reader.Position = pos; }
        }

        public string Dump()
        {
            if (serializedType?.m_Type != null)
            {
                return TypeTreeHelper.ReadTypeString(serializedType.m_Type, reader);
            }
            return null;
        }

        public string Dump(TypeTree m_Type)
        {
            if (m_Type != null)
            {
                return TypeTreeHelper.ReadTypeString(m_Type, reader);
            }
            return null;
        }

        public OrderedDictionary ToType()
        {
            if (serializedType?.m_Type != null)
            {
                return TypeTreeHelper.ReadType(serializedType.m_Type, reader);
            }
            return null;
        }

        public OrderedDictionary ToType(TypeTree m_Type)
        {
            if (m_Type != null)
            {
                return TypeTreeHelper.ReadType(m_Type, reader);
            }
            return null;
        }

        public byte[] GetRawData()
        {
            Logger.Verbose($"Dumping raw data for object {m_PathID} in {assetsFile.fileName}...");
            long pos = reader.Position;
            try { return new ResourceReader(reader, reader.byteStart, byteSize).GetData(); }
            finally { reader.Position = pos; }
        }

        public void WriteRawData(string path)
        {
            long pos = reader.Position;
            try { new ResourceReader(reader, reader.byteStart, byteSize).WriteData(path, overwrite: false); }
            finally { reader.Position = pos; }
        }
    }
}

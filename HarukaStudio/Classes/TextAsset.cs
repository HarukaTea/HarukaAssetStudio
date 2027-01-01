using System;
using System.IO;
using System.Text;

namespace HarukaStudio
{
    public sealed class TextAsset : NamedObject
    {
        public byte[] m_Script;

        public TextAsset(ObjectReader reader) : base(reader)
        {
            m_Script = reader.ReadUInt8Array();
        }

        public string GetPreviewText()
        {
            using var bytes = new MemoryStream(m_Script ?? [], writable: false);
            using var reader = new StreamReader(bytes, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return reader.ReadToEnd().Replace("\0", "");
        }
    }
}

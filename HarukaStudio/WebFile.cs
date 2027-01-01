using System.Collections.Generic;
using System.IO;
using System.Text;

namespace HarukaStudio
{
    public class WebFile
    {
        public List<StreamFile> fileList;

        public WebFile(EndianBinaryReader reader)
        {
            fileList = StreamFile.ReadEntries(reader.BaseStream, ReadDirectory(reader));
        }

        internal static List<BundleFile.Node> ReadDirectory(EndianBinaryReader reader)
        {
            reader.Endian = EndianType.LittleEndian;
            if (reader.ReadStringToNull() != "UnityWebData1.0")
                throw new InvalidDataException("Invalid UnityWebData signature.");
            int headerEnd = reader.ReadInt32();
            if (headerEnd < reader.Position || headerEnd > reader.Length)
                throw new InvalidDataException("Invalid UnityWebData header length.");

            var entries = new List<BundleFile.Node>();
            while (reader.Position < headerEnd)
            {
                if (headerEnd - reader.Position < 12)
                    throw new InvalidDataException("Incomplete UnityWebData entry header.");
                int offset = reader.ReadInt32();
                int size = reader.ReadInt32();
                int pathLength = reader.ReadInt32();
                if (offset < headerEnd || size < 0 || offset > reader.Length - size ||
                    pathLength <= 0 || pathLength > headerEnd - reader.Position)
                    throw new InvalidDataException("Invalid UnityWebData entry.");
                var pathBytes = new byte[pathLength];
                reader.BaseStream.ReadExactly(pathBytes);
                entries.Add(new BundleFile.Node { offset = offset, size = size, path = Encoding.UTF8.GetString(pathBytes) });
            }

            return entries;
        }
    }
}

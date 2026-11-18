using System.Collections.Generic;
using System.IO;
using System.Text;

namespace HarukaStudio
{
    public class WebFile
    {
        public List<StreamFile> fileList;

        private class WebData
        {
            public int dataOffset;
            public int dataLength;
            public string path;

            public override string ToString()
            {
                var sb = new StringBuilder();
                sb.Append($"dataOffset: 0x{dataOffset:X8} | ");
                sb.Append($"dataOffset: 0x{dataLength:X8} | ");
                sb.Append($"path: {path}");
                return sb.ToString();
            }
        }

        public WebFile(EndianBinaryReader reader)
        {
            reader.Endian = EndianType.LittleEndian;
            var signature = reader.ReadStringToNull();
            var headLength = reader.ReadInt32();
            var dataList = new List<WebData>();
            Logger.Verbose($"文件头大小：0x{headLength:X8}");
            while (reader.BaseStream.Position < headLength)
            {
                var data = new WebData();
                data.dataOffset = reader.ReadInt32();
                data.dataLength = reader.ReadInt32();
                var pathLength = reader.ReadInt32();
                Logger.Verbose($"路径长度：{pathLength}");
                data.path = Encoding.UTF8.GetString(reader.ReadBytes(pathLength));
                Logger.Verbose($"网页资源数据：{data}");
                dataList.Add(data);
            }
            Logger.Verbose("正在将文件写入数据流…");
            fileList = new List<StreamFile>();
            for (int i = 0; i < dataList.Count; i++)
            {
                var data = dataList[i];
                var file = new StreamFile();
                file.path = data.path;
                file.fileName = Path.GetFileName(data.path);
                reader.BaseStream.Position = data.dataOffset;
                file.stream = new MemoryStream(reader.ReadBytes(data.dataLength));
                fileList[i] = file;
            }
        }
    }
}

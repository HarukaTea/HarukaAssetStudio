using System;
using System.IO;
using System.Linq;
using static AnimeStudio.ImportHelper;

namespace AnimeStudio
{
    public class FileReader : EndianBinaryReader
    {
        public string FullPath;
        public string FileName;
        public FileType FileType;

        private static readonly byte[] gzipMagic = { 0x1f, 0x8b };
        private static readonly byte[] brotliMagic = { 0x62, 0x72, 0x6F, 0x74, 0x6C, 0x69 };
        private static readonly byte[] zipMagic = { 0x50, 0x4B, 0x03, 0x04 };
        private static readonly byte[] zipSpannedMagic = { 0x50, 0x4B, 0x07, 0x08 };
        private static readonly byte[] mhy0Magic = { 0x6D, 0x68, 0x79, 0x30 };
        private static readonly byte[] mhy1Magic = { 0x6D, 0x68, 0x79, 0x31 };


        public FileReader(string path) : this(path, File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) { }

        public FileReader(string path, Stream stream, bool leaveOpen = false) : base(stream, EndianType.BigEndian, leaveOpen)
        {
            FullPath = Path.GetFullPath(path);
            FileName = Path.GetFileName(path);
            FileType = CheckFileType();
            Logger.Verbose($"文件 {path} 的类型为 {FileType}。");
        }

        private FileType CheckFileType()
        {
            var signature = this.ReadStringToNull(20);
            Position = 0;
            Logger.Verbose($"解析到的文件标识：{signature}");
            switch (signature)
            {
                case "UnityWeb":
                case "UnityRaw":
                case "UnityArchive":
                case "UnityFS":
                    return FileType.BundleFile;
                case "UnityWebData1.0":
                    return FileType.WebFile;
                case "blk":
                    return FileType.BlkFile;
                default:
                    {
                        Logger.Verbose("文件标识与支持的字符串标识均不匹配，正在检查字节标识。");
                        Position = 0;
                        byte[] magic = ReadBytes(2);
                        Position = 0;
                        Logger.Verbose($"解析到的文件标识：{Convert.ToHexString(magic)}");
                        if (gzipMagic.SequenceEqual(magic))
                        {
                            return FileType.GZipFile;
                        }
                        Logger.Verbose($"文件标识与预期的 {Convert.ToHexString(gzipMagic)} 不匹配。");
                        Position = 0x20;
                        magic = ReadBytes(6);
                        Position = 0;
                        Logger.Verbose($"解析到的文件标识：{Convert.ToHexString(magic)}");
                        if (brotliMagic.SequenceEqual(magic))
                        {
                            return FileType.BrotliFile;
                        }
                        Logger.Verbose($"文件标识与预期的 {Convert.ToHexString(brotliMagic)} 不匹配。");
                        if (IsSerializedFile())
                        {
                            return FileType.AssetsFile;
                        }
                        magic = ReadBytes(4);
                        Position = 0;
                        Logger.Verbose($"解析到的文件标识：{Convert.ToHexString(magic)}");
                        if (zipMagic.SequenceEqual(magic) || zipSpannedMagic.SequenceEqual(magic))
                        {
                            return FileType.ZipFile;
                        }
                        Logger.Verbose($"文件标识与预期的 {Convert.ToHexString(zipMagic)} 或 {Convert.ToHexString(zipSpannedMagic)} 不匹配。");
                        if (mhy0Magic.SequenceEqual(magic) || mhy1Magic.SequenceEqual(magic))
                        {
                            return FileType.MhyFile;
                        }
                        Logger.Verbose($"文件标识与预期的 {Convert.ToHexString(mhy0Magic)} 或 {Convert.ToHexString(mhy1Magic)} 不匹配。");
                        return FileType.ResourceFile;
                    }
            }
        }

        private bool IsSerializedFile()
        {
            Logger.Verbose($"正在检查是否为序列化文件…");

            var fileSize = BaseStream.Length;
            if (fileSize < 20)
            {
                Logger.Verbose($"文件大小 0x{fileSize:X8} 小于最低要求 0x14，检查已中止。");
                return false;
            }
            var m_MetadataSize = ReadUInt32();
            long m_FileSize = ReadUInt32();
            var m_Version = ReadUInt32();
            long m_DataOffset = ReadUInt32();
            var m_Endianess = ReadByte();
            var m_Reserved = ReadBytes(3);
            if (m_Version >= 22)
            {
                if (fileSize < 48)
                {
                    Logger.Verbose($"版本 {m_Version} 的文件大小 0x{fileSize:X8} 小于最低要求 0x30，检查已中止。");
                    Position = 0;
                    return false;
                }
                m_MetadataSize = ReadUInt32();
                m_FileSize = ReadInt64();
                m_DataOffset = ReadInt64();
            }
            Position = 0;
            if (m_FileSize != fileSize)
            {
                Logger.Verbose($"文件大小 0x{m_FileSize:X8} 与数据流大小 {fileSize} 不匹配，文件可能已损坏，检查已中止。");
                return false;
            }
            if (m_DataOffset > fileSize)
            {
                Logger.Verbose($"数据偏移量 0x{m_DataOffset:X8} 超出数据流大小 {fileSize}，文件可能已损坏，检查已中止。");
                return false;
            }
            Logger.Verbose($"已确认是有效的序列化文件。");
            return true;
        }
    }

    public static class FileReaderExtensions
    {
        public static FileReader PreProcessing(this FileReader reader, Game game)
        {
            Logger.Verbose($"正在预处理文件 {reader.FileName}。");
            switch (game.Type)
            {
                case GameType.GI_Pack:
                    reader = DecryptPack(reader, game);
                    break;
                case GameType.GI_CB1:
                    reader = DecryptMark(reader);
                    break;
            }
            if (reader.FileType == FileType.BundleFile && game.Type.IsBlockFile())
            {
                Logger.Verbose("文件可能包含多个资源包。");
                try
                {
                    var signature = reader.ReadStringToNull();
                    reader.ReadInt32();
                    reader.ReadStringToNull();
                    reader.ReadStringToNull();
                    var size = reader.ReadInt64();
                    if (size != reader.BaseStream.Length)
                    {
                        Logger.Verbose($"找到文件标识 {signature}，预期资源包大小为 0x{size:X8}，实际为 0x{reader.BaseStream.Length}。");
                        Logger.Verbose("正在按分块文件加载。");
                        reader.FileType = FileType.BlockFile;
                    }
                }
                catch (Exception) { }
                reader.Position = 0;
            }

            Logger.Verbose("无需预处理。");
            return reader;
        }
    } 
}

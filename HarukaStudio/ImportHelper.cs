using Org.Brotli.Dec;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;

namespace HarukaStudio
{
    public static class ImportHelper
    {
        public static void MergeSplitAssets(string path, bool allDirectories = false)
        {
            // Split files (.split0, .split1, ...) are now read in place via SplitFileStream
            // without writing merged files into the game directory.
            Logger.Verbose($"Split assets in {path} will be read in place via SplitFileStream.");
        }

        internal static bool IsSplitPart(string path)
        {
            var extension = Path.GetExtension(path);
            return extension.StartsWith(".split", StringComparison.OrdinalIgnoreCase)
                && extension.Length > 6 && extension.AsSpan(6).IndexOfAnyExceptInRange('0', '9') < 0;
        }

        public static string[] ProcessingSplitFiles(List<string> selectFile)
        {
            var parts = selectFile.Where(IsSplitPart)
                .Select(path => Path.ChangeExtension(path, null)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var files = selectFile.Where(path => !IsSplitPart(path) && !path.EndsWith(".split.sha256", StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var destination in parts)
            {
                files.Add(destination);
            }
            return files.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }

        public static FileReader DecompressGZip(FileReader reader)
        {
            Logger.Verbose($"Decompressing GZip file {reader.FileName} into memory");
            using (reader)
            {
                var stream = new MemoryStream();
                using (var gs = new GZipStream(reader.BaseStream, CompressionMode.Decompress))
                {
                    gs.CopyTo(stream);
                }
                stream.Position = 0;
                return new FileReader(reader.FullPath, stream);
            }
        }

        public static FileReader DecompressBrotli(FileReader reader)
        {
            Logger.Verbose($"Decompressing Brotli file {reader.FileName} into memory");
            using (reader)
            {
                var stream = new MemoryStream();
                using (var brotliStream = new BrotliInputStream(reader.BaseStream))
                {
                    brotliStream.CopyTo(stream);
                }
                stream.Position = 0;
                return new FileReader(reader.FullPath, stream);
            }
        }
    }
}

using Org.Brotli.Dec;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;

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
            if (string.IsNullOrEmpty(path)) return false;
            var extension = Path.GetExtension(path);
            return extension.StartsWith(".split", StringComparison.OrdinalIgnoreCase)
                && extension.Length > 6 && extension.AsSpan(6).IndexOfAnyExceptInRange('0', '9') < 0;
        }

        public static string GetLogicalPath(string path) =>
            IsSplitPart(path) ? Path.ChangeExtension(path, null) : path;

        public static bool AssetFileExists(string path) =>
            File.Exists(path) || SplitFileStream.HasSplitParts(path);

        public static long GetAssetFileSize(string path)
        {
            if (File.Exists(path)) return new FileInfo(path).Length;
            if (!SplitFileStream.HasSplitParts(path)) return 0;
            using var parts = SplitFileStream.Open(path);
            return parts.Length;
        }

        internal static IEnumerable<string> FindAssetFiles(string directory, string name)
        {
            var firstPart = name + ".split0";
            foreach (var path in Directory.EnumerateFiles(directory, name + "*", SearchOption.AllDirectories))
            {
                var file = Path.GetFileName(path);
                if (file.Equals(name, StringComparison.OrdinalIgnoreCase))
                    yield return path;
                else if (file.Equals(firstPart, StringComparison.OrdinalIgnoreCase))
                {
                    var logical = Path.ChangeExtension(path, null);
                    if (!File.Exists(logical)) yield return logical;
                }
            }
        }

        public static string[] ProcessingSplitFiles(List<string> selectFile) => selectFile
            .Where(path => !path.EndsWith(".split.sha256", StringComparison.OrdinalIgnoreCase))
            .Select(GetLogicalPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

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

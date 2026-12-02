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
            Logger.Verbose($"Processing split assets (.splitX) prior to loading files...");
            var splitFiles = Directory.GetFiles(path, "*.split0", allDirectories ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly);
            Logger.Verbose($"Found {splitFiles.Length} split files, attempting to merge...");
            foreach (var splitFile in splitFiles)
            {
                MergeParts(Path.ChangeExtension(splitFile, null));
            }
        }

        internal static bool IsSplitPart(string path)
        {
            var extension = Path.GetExtension(path);
            return extension.StartsWith(".split", StringComparison.OrdinalIgnoreCase)
                && extension.Length > 6 && extension.AsSpan(6).IndexOfAnyExceptInRange('0', '9') < 0;
        }

        private static void MergeParts(string destination)
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(destination));
            int partCount = Directory.EnumerateFiles(directory, Path.GetFileName(destination) + ".split*").Count(IsSplitPart);
            if (partCount == 0) throw new FileNotFoundException("Missing split parts.", destination);
            // Opening the expected numeric names catches gaps before publishing anything.
            long expectedLength = 0;
            for (int i = 0; i < partCount; i++)
                expectedLength += new FileInfo(destination + ".split" + i).Length;

            string marker = destination + ".split.sha256";
            if (File.Exists(destination))
            {
                using var previous = File.OpenRead(destination);
                if (previous.Length == expectedLength && MatchesParts(previous, destination, partCount))
                    return;
            }

            var temporary = Path.Combine(directory, Path.GetRandomFileName());
            var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            try
            {
                string digest;
                using (output)
                {
                    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    var buffer = new byte[65536];
                    for (int i = 0; i < partCount; i++)
                    {
                        using var part = File.OpenRead(destination + ".split" + i);
                        int count;
                        while ((count = part.Read(buffer)) > 0)
                        {
                            output.Write(buffer, 0, count);
                            hash.AppendData(buffer, 0, count);
                        }
                    }
                    if (output.Length != expectedLength)
                        throw new IOException($"Split files changed while merging {destination}.");
                    digest = Convert.ToHexString(hash.GetHashAndReset());
                }

                bool replace = File.Exists(destination);
                string previousDigest = null;
                if (replace)
                {
                    using var previous = File.OpenRead(destination);
                    using var merged = File.OpenRead(temporary);
                    // Old releases sometimes left a partial prefix. A different full file
                    // can only be replaced if it is the merge we previously published.
                    bool prefix = previous.Length <= merged.Length && IsPrefix(previous, merged);
                    if (!prefix)
                    {
                        previous.Position = 0;
                        previousDigest = Convert.ToHexString(SHA256.HashData(previous));
                        if (!File.Exists(marker) || !File.ReadLines(marker).Take(2).Contains(previousDigest))
                            throw new IOException($"Existing file differs from its split parts: {destination}");
                    }
                }
                // Record both sides before replacing the data so an interrupted move can be retried.
                var stamp = Path.Combine(directory, Path.GetRandomFileName());
                try
                {
                    File.WriteAllLines(stamp, previousDigest == null ? [digest] : [digest, previousDigest]);
                    File.Move(stamp, marker, overwrite: true);
                }
                finally { File.Delete(stamp); }
                try
                {
                    File.Move(temporary, destination, overwrite: replace);
                }
                catch (IOException) when (!replace && File.Exists(destination))
                {
                    using var winner = File.OpenRead(destination);
                    if (winner.Length != expectedLength || Convert.ToHexString(SHA256.HashData(winner)) != digest) throw;
                }
            }
            finally
            {
                File.Delete(temporary);
            }
        }

        private static bool MatchesParts(Stream existing, string destination, int partCount)
        {
            for (int i = 0; i < partCount; i++)
            {
                using var part = File.OpenRead(destination + ".split" + i);
                if (!IsPrefix(part, existing)) return false;
            }
            return existing.Position == existing.Length;
        }

        private static bool IsPrefix(Stream previous, Stream merged)
        {
            byte[] left = new byte[65536], right = new byte[left.Length];
            int count;
            while ((count = previous.Read(left)) > 0)
            {
                merged.ReadExactly(right.AsSpan(0, count));
                if (!left.AsSpan(0, count).SequenceEqual(right.AsSpan(0, count))) return false;
            }
            return true;
        }

        public static string[] ProcessingSplitFiles(List<string> selectFile)
        {
            var parts = selectFile.Where(IsSplitPart)
                .Select(path => Path.ChangeExtension(path, null)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var files = selectFile.Where(path => !IsSplitPart(path) && !path.EndsWith(".split.sha256", StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var file in files)
                if (!parts.Contains(file) && File.Exists(file + ".split0")) parts.Add(file);
            foreach (var destination in parts)
            {
                MergeParts(destination);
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

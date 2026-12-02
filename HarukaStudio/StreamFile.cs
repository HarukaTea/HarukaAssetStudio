using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace HarukaStudio
{
    public class StreamFile
    {
        public string path;
        public string fileName;
        public Stream stream;

        internal static string EntryPath(string directory, string relative)
        {
            if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || relative.Contains(':') ||
                Array.Exists(relative.Split('/', '\\'), part => part.TrimEnd(' ') == ".."))
                throw new InvalidDataException("Invalid archive entry path.");
            return Path.Combine(directory, relative);
        }

        internal static FileStream OpenTemporary()
        {
            var temp = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
            return new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.DeleteOnClose);
        }

        internal static Stream CreateBuffer(long length) =>
            length < int.MaxValue ? new MemoryStream(checked((int)length)) : OpenTemporary();

        internal static List<StreamFile> ReadEntries(Stream source, List<BundleFile.Node> nodes, ArraySegment<byte> shared = default)
        {
            var files = new List<StreamFile>(nodes.Count);
            try
            {
                foreach (var node in nodes)
                {
                    if (node.offset < 0 || node.size < 0 || node.offset > source.Length - node.size)
                        throw new InvalidDataException("Bundle entry is outside the decompressed data.");
                    var file = new StreamFile { path = node.path, fileName = Path.GetFileName(node.path) };
                    files.Add(file);
                    if (shared.Array != null && node.offset + node.size <= shared.Count && node.size < int.MaxValue)
                    {
                        file.stream = new MemoryStream(shared.Array, shared.Offset + (int)node.offset, (int)node.size, false, true);
                    }
                    else
                    {
                        file.stream = CreateBuffer(node.size);
                        source.Position = node.offset;
                        source.CopyTo(file.stream, node.size);
                        file.stream.Position = 0;
                    }
                }
                return files;
            }
            catch
            {
                foreach (var file in files) file.stream?.Dispose();
                throw;
            }
        }

        public static int ExtractAll(string directory, List<StreamFile> files) => ExtractAll(directory, files, default);

        public static int ExtractAll(string directory, List<StreamFile> files, CancellationToken cancellationToken)
        {
            if (files == null) return 0;
            int extracted = 0, next = 0;
            try
            {
                while (next < files.Count && !cancellationToken.IsCancellationRequested)
                {
                    var entry = files[next++];
                    using var input = entry.stream;
                    var target = EntryPath(directory, entry.path);
                    if (input == null || File.Exists(target)) continue;

                    var parent = Path.GetDirectoryName(Path.GetFullPath(target));
                    Directory.CreateDirectory(parent);
                    var temporary = Path.Combine(parent, Path.GetRandomFileName());
                    var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    try
                    {
                        using (output) input.CopyTo(output);
                        try { File.Move(temporary, target); }
                        catch (IOException) when (File.Exists(target)) { continue; }
                        extracted++;
                    }
                    finally { File.Delete(temporary); }
                }
                return extracted;
            }
            finally
            {
                while (next < files.Count) files[next++].stream?.Dispose();
            }
        }
    }
}

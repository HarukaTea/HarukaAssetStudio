using System;
using System.IO;

namespace HarukaStudio
{
    public class ResourceReader
    {
        private string path;
        private SerializedFile assetsFile;
        private long offset;
        private long size;
        private BinaryReader reader;

        public int Size => checked((int)size);

        public ResourceReader(string path, SerializedFile assetsFile, long offset, long size)
        {
            this.path = path;
            this.assetsFile = assetsFile;
            this.offset = offset;
            this.size = size;
        }

        public ResourceReader(BinaryReader reader, long offset, long size)
        {
            this.reader = reader;
            this.offset = offset;
            this.size = size;
        }

        private BinaryReader GetReader()
        {
            if (reader != null) return reader;
            var manager = assetsFile.assetsManager;
            var directory = Path.GetDirectoryName(assetsFile.fullName);
            var name = Path.GetFileName(path);
            const string archivePrefix = "archive:/";
            bool archive = path.StartsWith(archivePrefix, System.StringComparison.OrdinalIgnoreCase);
            var relative = archive ? path[archivePrefix.Length..].TrimStart('/', '\\') :
                Path.IsPathRooted(path) ? name : path;
            // Older assets also store authoring-machine paths. Retain the local filename fallback.
            if (System.Array.Exists(relative.Split('/', '\\'), part => part.TrimEnd(' ') == "..")) relative = name;
            var root = assetsFile.resourceRoot ?? directory;
            var requested = Path.GetFullPath(StreamFile.EntryPath(archive ? root : directory, relative));
            reader = manager.OpenResource(requested) ?? manager.OpenResource(Path.Combine(directory, name));
            if (reader != null) return reader;
            if (assetsFile.resourceRoot != null && (reader = manager.OpenResource(Path.Combine(root, name))) != null)
                return reader;
            if (assetsFile.archivePath != null)
            {
                // A bundle can share media with siblings in its enclosing ZIP or WebData.
                // Try both archive URIs and ordinary paths before falling back to disk or global names.
                reader = FindArchiveSibling(archive ? root : directory, relative);
                if (reader == null && relative != name) reader = FindArchiveSibling(root, name);
                if (reader != null) return reader;
            }
            var diskDirectory = Path.GetDirectoryName(assetsFile.SourcePath);
            reader = manager.OpenResource(Path.GetFullPath(StreamFile.EntryPath(diskDirectory, relative))) ??
                manager.OpenResource(Path.Combine(diskDirectory, name));
            if (reader != null) return reader;
            if (archive && manager.uniqueArchiveResources.TryGetValue(name, out var external) && external != null)
                return reader = external;
            if (Directory.Exists(diskDirectory))
            {
                using var files = ImportHelper.FindAssetFiles(diskDirectory, name).GetEnumerator();
                if (files.MoveNext())
                {
                    var resolved = files.Current;
                    if (files.MoveNext()) throw new IOException($"Multiple resource files named {name} under {diskDirectory}.");
                    return reader = manager.OpenResource(resolved) ?? throw new FileNotFoundException("Resource disappeared.", resolved);
                }
            }
            throw new FileNotFoundException($"Can't find the resource file {name}", path);
        }

        private BinaryReader FindArchiveSibling(string root, string relative)
        {
            for (var parent = Path.GetDirectoryName(root);
                 parent != null && parent.StartsWith(assetsFile.archivePath, StringComparison.OrdinalIgnoreCase);
                 parent = Path.GetDirectoryName(parent))
            {
                var candidate = Path.GetFullPath(StreamFile.EntryPath(parent, relative));
                var resource = assetsFile.assetsManager.GetCachedResource(candidate);
                if (resource != null) return resource;
            }
            return null;
        }

        // Inline resources share the serialized file's cursor. Keep the seek, read and
        // restore together, including when an underlying read or write fails.
        private void ReadRange(Action<Stream> read)
        {
            var stream = GetReader().BaseStream;
            lock (stream)
            {
                ArgumentOutOfRangeException.ThrowIfNegative(offset);
                ArgumentOutOfRangeException.ThrowIfNegative(size);
                if (reader is ObjectReader owner)
                    owner.EnsureRange(offset, size);
                if (size > stream.Length - offset)
                    throw new EndOfStreamException("Resource range extends beyond the source stream.");

                long previous = stream.Position;
                try
                {
                    stream.Position = offset;
                    read(stream);
                }
                finally { stream.Position = previous; }
            }
        }

        public byte[] GetData()
        {
            byte[] data = null;
            ReadRange(stream =>
            {
                data = new byte[Size];
                stream.ReadExactly(data);
            });
            return data;
        }

        public void GetData(byte[] buff) => ReadRange(stream => stream.ReadExactly(buff, 0, Size));

        internal ulong ComputeHash()
        {
            ulong hash = 0;
            ReadRange(stream => hash = stream.ComputeHash(size));
            return hash;
        }

        public void WriteData(string path) => WriteData(path, true);

        public void WriteData(string path, bool overwrite)
            => AtomicFile.Write(path, writer => ReadRange(stream => stream.CopyTo(writer, size)), overwrite);
    }
}

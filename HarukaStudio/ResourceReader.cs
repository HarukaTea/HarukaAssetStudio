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

        public int Size { get => (int)size; }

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
            var diskDirectory = Path.GetDirectoryName(assetsFile.SourcePath);
            reader = manager.OpenResource(Path.GetFullPath(StreamFile.EntryPath(diskDirectory, relative))) ??
                manager.OpenResource(Path.Combine(diskDirectory, name));
            if (reader != null) return reader;
            if (archive && manager.uniqueArchiveResources.TryGetValue(name, out var external) && external != null)
                return reader = external;
            if (Directory.Exists(diskDirectory))
            {
                using var files = Directory.EnumerateFiles(diskDirectory, name, SearchOption.AllDirectories).GetEnumerator();
                if (files.MoveNext())
                {
                    var resolved = files.Current;
                    if (files.MoveNext()) throw new IOException($"Multiple resource files named {name} under {diskDirectory}.");
                    return reader = manager.OpenResource(resolved) ?? throw new FileNotFoundException("Resource disappeared.", resolved);
                }
            }
            throw new FileNotFoundException($"Can't find the resource file {name}", path);
        }

        public byte[] GetData()
        {
            var data = new byte[checked((int)size)];
            GetData(data);
            return data;
        }

        public void GetData(byte[] buff)
        {
            var stream = GetReader().BaseStream;
            stream.Position = offset;
            stream.ReadExactly(buff, 0, checked((int)size));
        }

        internal ulong ComputeHash()
        {
            var stream = GetReader().BaseStream;
            long previous = stream.Position;
            try
            {
                stream.Position = offset;
                return stream.ComputeHash(size);
            }
            finally { stream.Position = previous; }
        }

        public void WriteData(string path) => WriteData(path, true);

        public void WriteData(string path, bool overwrite)
        {
            var stream = GetReader().BaseStream;
            var temporary = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path)), Path.GetRandomFileName());
            var writer = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            try
            {
                using (writer)
                {
                    stream.Position = offset;
                    stream.CopyTo(writer, size);
                }
                File.Move(temporary, path, overwrite);
            }
            catch
            {
                File.Delete(temporary);
                throw;
            }
        }
    }
}

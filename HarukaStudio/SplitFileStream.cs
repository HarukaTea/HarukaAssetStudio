using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace HarukaStudio
{
    /// <summary>
    /// Read-only seekable stream over Unity .split0, .split1, ... files in place
    /// without writing merged copies or hash markers into the game folder.
    /// </summary>
    public sealed class SplitFileStream : Stream
    {
        private readonly struct Part
        {
            public readonly string Path;
            public readonly long Start;
            public readonly long Length;

            public Part(string path, long start, long length)
            {
                Path = path;
                Start = start;
                Length = length;
            }
        }

        private readonly Part[] _parts;
        private readonly long _length;
        private long _position;
        private int _openPartIndex = -1;
        private FileStream _openStream;
        private bool _disposed;

        private SplitFileStream(Part[] parts, long length)
        {
            _parts = parts;
            _length = length;
        }

        public static bool HasSplitParts(string basePath) => FindFirstPart(basePath) != null;

        internal static bool IsFirstPartName(string fileName, string firstPart) =>
            fileName.StartsWith(firstPart, StringComparison.OrdinalIgnoreCase) &&
            fileName.AsSpan(firstPart.Length).IndexOfAnyExcept('0') < 0;

        public static string FindFirstPart(string basePath)
        {
            if (string.IsNullOrEmpty(basePath) || basePath.Contains('\0'))
                return null;
            var first = basePath + ".split0";
            if (File.Exists(first)) return first;

            // Open parses part numbers numerically, including zero-padded names.
            // Probe only the parent directory when the standard first part is absent.
            var directory = Path.GetDirectoryName(first);
            if (string.IsNullOrEmpty(directory)) directory = ".";
            if (!Directory.Exists(directory)) return null;
            var firstPart = Path.GetFileName(first);
            try
            {
                foreach (var path in Directory.EnumerateFiles(directory, firstPart + "0*", SearchOption.TopDirectoryOnly))
                    if (IsFirstPartName(Path.GetFileName(path), firstPart)) return path;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Match File.Exists when the source disappears or cannot be listed.
            }
            return null;
        }

        public static SplitFileStream Open(string basePath)
        {
            // Discover later parts too: stopping at the first gap silently truncates the input.
            var file = new FileInfo(basePath);
            var prefix = file.Name + ".split";
            var files = new Dictionary<int, FileInfo>();
            foreach (var part in file.Directory.EnumerateFiles(prefix + "*"))
            {
                if (!part.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                var suffix = part.Name.AsSpan(prefix.Length);
                if (suffix.IsEmpty || suffix.IndexOfAnyExceptInRange('0', '9') >= 0) continue;
                if (!int.TryParse(suffix, NumberStyles.None, CultureInfo.InvariantCulture, out int index) ||
                    !files.TryAdd(index, part))
                    throw new InvalidDataException($"Invalid or duplicate split part: {part.FullName}");
            }

            if (!files.ContainsKey(0))
                throw new FileNotFoundException("Missing first split part.", basePath + ".split0");
            var parts = new Part[files.Count];
            long offset = 0;
            for (int i = 0; i < parts.Length; i++)
            {
                if (!files.TryGetValue(i, out var part))
                    throw new InvalidDataException($"Missing split part: {basePath}.split{i}");
                parts[i] = new Part(part.FullName, offset, part.Length);
                offset = checked(offset + part.Length);
            }
            return new SplitFileStream(parts, offset);
        }

        public override bool CanRead => !_disposed;
        public override bool CanSeek => !_disposed;
        public override bool CanWrite => false;
        public override long Length
        {
            get
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                return _length;
            }
        }

        public override long Position
        {
            get
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                return _position;
            }
            set => Seek(value, SeekOrigin.Begin);
        }

        public override int Read(byte[] buffer, int offset, int count)
            => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (buffer.Length == 0 || _position >= _length)
                return 0;

            int totalRead = 0;
            while (buffer.Length > 0 && _position < _length)
            {
                int partIndex = FindPartIndex(_position);
                ref readonly var part = ref _parts[partIndex];
                long localPos = _position - part.Start;
                long available = part.Length - localPos;
                if (available <= 0)
                    break;

                var stream = EnsurePartOpen(partIndex);
                if (stream.Position != localPos)
                    stream.Position = localPos;

                int toRead = (int)Math.Min(buffer.Length, available);
                int read = stream.Read(buffer.Slice(0, toRead));
                if (read == 0)
                    throw new EndOfStreamException($"Split part was truncated: {part.Path}");

                _position += read;
                totalRead += read;
                buffer = buffer.Slice(read);
            }

            return totalRead;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            long target = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => _position + offset,
                SeekOrigin.End => _length + offset,
                _ => throw new ArgumentOutOfRangeException(nameof(origin))
            };
            if (target < 0)
                throw new IOException("Attempted to seek before the beginning of the split stream.");
            _position = target;
            return _position;
        }

        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        private int FindPartIndex(long position)
        {
            int lo = 0, hi = _parts.Length - 1;
            while (lo <= hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                ref readonly var p = ref _parts[mid];
                if (position < p.Start)
                    hi = mid - 1;
                else if (position >= p.Start + p.Length)
                    lo = mid + 1;
                else
                    return mid;
            }
            return _parts.Length - 1;
        }

        private FileStream EnsurePartOpen(int index)
        {
            if (_openPartIndex == index && _openStream != null)
                return _openStream;

            var next = File.Open(_parts[index].Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            _openStream?.Dispose();
            _openStream = next;
            _openPartIndex = index;
            return _openStream;
        }

        protected override void Dispose(bool disposing)
        {
            if (!_disposed)
            {
                if (disposing)
                {
                    _openStream?.Dispose();
                    _openStream = null;
                    _openPartIndex = -1;
                }
                _disposed = true;
            }
            base.Dispose(disposing);
        }
    }
}

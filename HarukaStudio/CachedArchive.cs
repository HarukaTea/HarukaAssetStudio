using System;
using System.IO;
using System.Threading;

namespace HarukaStudio
{
    public interface IBlockSource : IDisposable
    {
        void ReadRaw(long offset, Span<byte> destination);
    }

    /// <summary>
    /// Reads raw bytes directly from a disk file (or .split parts) through an OpenFilePool.
    /// </summary>
    public sealed class FileBlockSource : IBlockSource
    {
        private readonly OpenFilePool _pool;
        private readonly string _filePath;

        public FileBlockSource(OpenFilePool pool, string filePath)
        {
            _pool = pool ?? throw new ArgumentNullException(nameof(pool));
            _filePath = Path.GetFullPath(filePath);
        }

        public void ReadRaw(long offset, Span<byte> destination)
            => _pool.ReadAt(_filePath, offset, destination);

        public void Dispose() { }
    }

    /// <summary>
    /// Reads and XOR-decrypts bytes on demand from a Genshin .blk file.
    /// Retains only the 4 KB xorpad instead of decompressing/copying the entire .blk into memory.
    /// </summary>
    public sealed class BlkBlockSource : IBlockSource
    {
        private readonly OpenFilePool _pool;
        private readonly string _filePath;
        private readonly long _xorBaseOffset;
        private readonly byte[] _xorpad;

        public BlkBlockSource(OpenFilePool pool, string filePath, long xorBaseOffset, byte[] xorpad)
        {
            _pool = pool ?? throw new ArgumentNullException(nameof(pool));
            _filePath = Path.GetFullPath(filePath);
            _xorBaseOffset = xorBaseOffset;
            _xorpad = xorpad ?? throw new ArgumentNullException(nameof(xorpad));
        }

        public void ReadRaw(long fileOffset, Span<byte> destination)
        {
            _pool.ReadAt(_filePath, fileOffset, destination);
            long xorIndex = fileOffset - _xorBaseOffset;
            if (xorIndex < 0)
                return;
            int padLen = _xorpad.Length;
            for (int i = 0; i < destination.Length; i++)
            {
                destination[i] ^= _xorpad[(xorIndex + i) % padLen];
            }
        }

        public void Dispose() { }
    }

    /// <summary>
    /// Reads raw bytes from an existing seekable Stream (e.g. a bundle extracted from a ZIP/WebFile).
    /// </summary>
    public sealed class StreamBlockSource : IBlockSource
    {
        private readonly object _gate = new();
        private readonly Stream _stream;
        private readonly bool _ownsStream;
        private bool _disposed;

        public StreamBlockSource(Stream stream, bool ownsStream = true)
        {
            _stream = stream ?? throw new ArgumentNullException(nameof(stream));
            _ownsStream = ownsStream;
        }

        public void ReadRaw(long offset, Span<byte> destination)
        {
            if (destination.Length == 0) return;
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_stream.Position != offset)
                    _stream.Position = offset;
                _stream.ReadExactly(destination);
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                if (_ownsStream)
                    _stream.Dispose();
            }
        }
    }

    public readonly struct CachedBlockInfo
    {
        public readonly long UncompressedOffset;
        public readonly int UncompressedSize;
        public readonly long CompressedOffset;
        public readonly int CompressedSize;
        public readonly StorageBlockFlags Flags;

        public CachedBlockInfo(long uncompressedOffset, int uncompressedSize, long compressedOffset, int compressedSize, StorageBlockFlags flags)
        {
            UncompressedOffset = uncompressedOffset;
            UncompressedSize = uncompressedSize;
            CompressedOffset = compressedOffset;
            CompressedSize = compressedSize;
            Flags = flags;
        }
    }

    public delegate byte[] CachedBlockDecoder(IBlockSource source, in CachedBlockInfo block, int blockIndex);

    /// <summary>
    /// Represents a block-compressed archive (MhyFile, UnityFS BundleFile, BLB3, HYG) whose
    /// storage blocks are decoded lazily on demand and cached in BlockCache.
    /// </summary>
    public sealed class CachedArchive : IDisposable
    {
        private static long _nextArchiveId;

        public long ArchiveId { get; }
        public long UncompressedLength { get; }

        private readonly IBlockSource _source;
        private readonly bool _ownsSource;
        private readonly CachedBlockInfo[] _blocks;
        private readonly CachedBlockDecoder _decoder;
        private readonly BlockCache _cache;
        private bool _disposed;

        public CachedArchive(
            IBlockSource source,
            CachedBlockInfo[] blocks,
            CachedBlockDecoder decoder,
            bool ownsSource = false,
            BlockCache cache = null)
        {
            ArchiveId = Interlocked.Increment(ref _nextArchiveId);
            _source = source ?? throw new ArgumentNullException(nameof(source));
            _blocks = blocks ?? throw new ArgumentNullException(nameof(blocks));
            _decoder = decoder ?? throw new ArgumentNullException(nameof(decoder));
            _ownsSource = ownsSource;
            _cache = cache ?? BlockCache.Shared;
            UncompressedLength = blocks.Length == 0
                ? 0
                : blocks[^1].UncompressedOffset + blocks[^1].UncompressedSize;
        }

        public int BlockCount => _blocks.Length;

        public ArchiveEntryStream OpenEntry(long entryOffset, long entryLength)
        {
            if (entryOffset < 0 || entryLength < 0 || entryOffset > UncompressedLength - entryLength)
                throw new InvalidDataException("Archive entry is outside the uncompressed block range.");
            return new ArchiveEntryStream(this, entryOffset, entryLength);
        }

        internal int ReadRange(long uncompressedOffset, Span<byte> destination)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (destination.Length == 0 || uncompressedOffset >= UncompressedLength)
                return 0;

            int totalRead = 0;
            long pos = uncompressedOffset;
            int blockIdx = FindBlockIndex(pos);

            while (destination.Length > 0 && blockIdx < _blocks.Length)
            {
                ref readonly var block = ref _blocks[blockIdx];
                if (block.UncompressedSize == 0)
                {
                    blockIdx++;
                    continue;
                }

                int localOffset = (int)(pos - block.UncompressedOffset);
                int available = block.UncompressedSize - localOffset;
                if (available <= 0)
                {
                    blockIdx++;
                    continue;
                }

                int idxCopy = blockIdx;
                byte[] blockBytes = _cache.GetOrAdd(ArchiveId, idxCopy, () => _decoder(_source, in _blocks[idxCopy], idxCopy));
                int toCopy = Math.Min(destination.Length, available);
                blockBytes.AsSpan(localOffset, toCopy).CopyTo(destination);

                pos += toCopy;
                totalRead += toCopy;
                destination = destination.Slice(toCopy);
                blockIdx++;
            }

            return totalRead;
        }

        private int FindBlockIndex(long offset)
        {
            int lo = 0, hi = _blocks.Length - 1;
            while (lo <= hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                ref readonly var b = ref _blocks[mid];
                if (offset < b.UncompressedOffset)
                    hi = mid - 1;
                else if (offset >= b.UncompressedOffset + b.UncompressedSize)
                    lo = mid + 1;
                else
                    return mid;
            }
            return _blocks.Length;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _cache.EvictArchive(ArchiveId);
            if (_ownsSource)
                _source.Dispose();
        }
    }

    /// <summary>
    /// Lightweight seekable read-only stream over a single CAB or .resS entry inside a CachedArchive.
    /// Holds no uncompressed payload buffer; reads trigger on-demand block decompression via BlockCache.
    /// </summary>
    public sealed class ArchiveEntryStream : Stream
    {
        private readonly CachedArchive _archive;
        private readonly long _entryOffset;
        private readonly long _entryLength;
        private long _position;

        internal ArchiveEntryStream(CachedArchive archive, long entryOffset, long entryLength)
        {
            _archive = archive;
            _entryOffset = entryOffset;
            _entryLength = entryLength;
        }

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => _entryLength;

        public override long Position
        {
            get => _position;
            set => Seek(value, SeekOrigin.Begin);
        }

        public override int Read(byte[] buffer, int offset, int count)
            => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (buffer.Length == 0 || _position >= _entryLength)
                return 0;

            long remaining = _entryLength - _position;
            int toRead = (int)Math.Min(buffer.Length, remaining);
            int read = _archive.ReadRange(_entryOffset + _position, buffer.Slice(0, toRead));
            _position += read;
            return read;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            long target = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => _position + offset,
                SeekOrigin.End => _entryLength + offset,
                _ => throw new ArgumentOutOfRangeException(nameof(origin))
            };
            if (target < 0)
                throw new IOException("Attempted to seek before the beginning of the archive entry stream.");
            _position = target;
            return _position;
        }

        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

using System;
using System.Collections.Generic;
using System.IO;

namespace HarukaStudio
{
    public class OffsetStream : Stream
    {
        private Stream _baseStream;
        private Stream Source => _baseStream ?? throw new ObjectDisposedException(nameof(OffsetStream));
        private long _offset;

        public override bool CanRead => _baseStream?.CanRead == true;
        public override bool CanSeek => _baseStream?.CanSeek == true;
        public override bool CanWrite => false;

        public long Offset
        {
            get
            {
                ObjectDisposedException.ThrowIf(_baseStream == null, this);
                return _offset;
            }
            set
            {
                if (value < 0 || value > Source.Length)
                {
                    throw new IOException($"{nameof(Offset)} is out of stream bound");
                }
                _offset = value;
                Seek(0, SeekOrigin.Begin);
            }
        }
        public long AbsolutePosition => Source.Position;
        public long Remaining => Length - Position;

        public override long Length => Source.Length - _offset;
        public override long Position
        {
            get => Source.Position - _offset;
            set => Seek(value, SeekOrigin.Begin);
        }

        public OffsetStream(Stream stream, long offset)
        {
            _baseStream = stream ?? throw new ArgumentNullException(nameof(stream));

            Offset = offset;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            long target = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => Position + offset,
                SeekOrigin.End => Length + offset,
                _ => throw new ArgumentOutOfRangeException(nameof(origin))
            };
            if (target < 0 || target > Length)
                throw new IOException("Unable to seek outside the offset stream range.");

            Source.Position = _offset + target;
            return target;
        }
        public override int Read(byte[] buffer, int offset, int count) => Source.Read(buffer, offset, count);
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Flush() => ObjectDisposedException.ThrowIf(_baseStream == null, this);

        protected override void Dispose(bool disposing)
        {
            // The outer reader owns the source. Only this view is being closed.
            _baseStream = null;
            base.Dispose(disposing);
        }

        public IEnumerable<long> GetOffsets(string path)
        {
            ObjectDisposedException.ThrowIf(_baseStream == null, this);
            if (AssetsHelper.TryGet(path, out var offsets))
            {
                foreach (var offset in offsets)
                {
                    Offset = offset;
                    yield return offset;
                }
            }
            else
            {
                while (Remaining > 0)
                {
                    Offset = AbsolutePosition;
                    yield return AbsolutePosition;
                    if (Offset == AbsolutePosition)
                    {
                        break;
                    }
                }
            }
        }
    }
}

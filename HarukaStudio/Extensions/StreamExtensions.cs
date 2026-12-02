using K4os.Hash.xxHash;
using System;
using System.Buffers;
using System.IO;

namespace HarukaStudio
{
    public static class StreamExtensions
    {
        private const int BufferSize = 81920;

        public static void CopyTo(this Stream source, Stream destination, long size)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(size);
            if (size == 0) return;
            var buffer = ArrayPool<byte>.Shared.Rent((int)Math.Min(size, BufferSize));
            try
            {
                while (size > 0)
                {
                    int count = (int)Math.Min(size, buffer.Length);
                    source.ReadExactly(buffer, 0, count);
                    destination.Write(buffer, 0, count);
                    size -= count;
                }
            }
            finally { ArrayPool<byte>.Shared.Return(buffer); }
        }

        internal static ulong ComputeHash(this Stream source, long size)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(size);
            var hasher = new XXH64();
            var buffer = ArrayPool<byte>.Shared.Rent(0x10000);
            try
            {
                while (size > 0)
                {
                    int count = (int)Math.Min(size, buffer.Length);
                    source.ReadExactly(buffer, 0, count);
                    hasher.Update(buffer, 0, count);
                    size -= count;
                }
                return hasher.Digest();
            }
            finally { ArrayPool<byte>.Shared.Return(buffer); }
        }

        public static void AlignStream(this Stream stream)
        {
            stream.AlignStream(4);
        }

        public static void AlignStream(this Stream stream, int alignment)
        {
            var pos = stream.Position;
            var mod = pos % alignment;
            if (mod != 0)
            {
                var rem = alignment - mod;
                for (int _ = 0; _ < rem; _++)
                {
                    if (!stream.CanWrite)
                    {
                        throw new IOException("End of stream");
                    }

                    stream.WriteByte(0);
                }
            }
        }
    }
}

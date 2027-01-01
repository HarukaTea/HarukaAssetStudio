using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace HarukaStudio
{
    public class EndianBinaryReader : BinaryReader
    {
        private readonly byte[] buffer;

        public EndianType Endian;

        public EndianBinaryReader(Stream stream, EndianType endian = EndianType.BigEndian, bool leaveOpen = false) : base(stream, Encoding.UTF8, leaveOpen)
        {
            Endian = endian;
            buffer = new byte[8];
        }

        public long Position
        {
            get => BaseStream.Position;
            set => BaseStream.Position = value;
        }

        public long Length => BaseStream.Length;
        public virtual long Remaining => Length - Position;

        private ReadOnlySpan<byte> ReadNumber(int size)
        {
            // Use the virtual Read so ObjectReader can enforce the object's byte range.
            int filled = 0;
            while (filled < size)
            {
                int read = Read(buffer, filled, size - filled);
                if (read == 0) throw new EndOfStreamException();
                filled += read;
            }
            return buffer.AsSpan(0, size);
        }

        public override short ReadInt16() => Endian == EndianType.BigEndian
            ? BinaryPrimitives.ReadInt16BigEndian(ReadNumber(sizeof(short)))
            : BinaryPrimitives.ReadInt16LittleEndian(ReadNumber(sizeof(short)));

        public override int ReadInt32() => Endian == EndianType.BigEndian
            ? BinaryPrimitives.ReadInt32BigEndian(ReadNumber(sizeof(int)))
            : BinaryPrimitives.ReadInt32LittleEndian(ReadNumber(sizeof(int)));

        public override long ReadInt64() => Endian == EndianType.BigEndian
            ? BinaryPrimitives.ReadInt64BigEndian(ReadNumber(sizeof(long)))
            : BinaryPrimitives.ReadInt64LittleEndian(ReadNumber(sizeof(long)));

        public override ushort ReadUInt16() => Endian == EndianType.BigEndian
            ? BinaryPrimitives.ReadUInt16BigEndian(ReadNumber(sizeof(ushort)))
            : BinaryPrimitives.ReadUInt16LittleEndian(ReadNumber(sizeof(ushort)));

        public override uint ReadUInt32() => Endian == EndianType.BigEndian
            ? BinaryPrimitives.ReadUInt32BigEndian(ReadNumber(sizeof(uint)))
            : BinaryPrimitives.ReadUInt32LittleEndian(ReadNumber(sizeof(uint)));

        public override ulong ReadUInt64() => Endian == EndianType.BigEndian
            ? BinaryPrimitives.ReadUInt64BigEndian(ReadNumber(sizeof(ulong)))
            : BinaryPrimitives.ReadUInt64LittleEndian(ReadNumber(sizeof(ulong)));

        public override float ReadSingle() => Endian == EndianType.BigEndian
            ? BinaryPrimitives.ReadSingleBigEndian(ReadNumber(sizeof(float)))
            : BinaryPrimitives.ReadSingleLittleEndian(ReadNumber(sizeof(float)));

        public override double ReadDouble() => Endian == EndianType.BigEndian
            ? BinaryPrimitives.ReadDoubleBigEndian(ReadNumber(sizeof(double)))
            : BinaryPrimitives.ReadDoubleLittleEndian(ReadNumber(sizeof(double)));

        public override byte[] ReadBytes(int count)
        {
            if (count == 0)
            {
                return Array.Empty<byte>();
            }

            // Single destination buffer — avoids List growth + final ToArray copy that
            // previously doubled peak memory for large reads (object hashing, etc.).
            var result = new byte[count];
            int offset = 0;
            int remaining = count;
            while (remaining > 0)
            {
                int n = Read(result, offset, remaining);
                if (n == 0)
                {
                    if (offset == 0)
                    {
                        return Array.Empty<byte>();
                    }
                    if (offset < count)
                    {
                        Array.Resize(ref result, offset);
                    }
                    break;
                }
                offset += n;
                remaining -= n;
            }
            return result;
        }

        public void AlignStream()
        {
            AlignStream(4);
        }

        public void AlignStream(int alignment)
        {
            var pos = Position;
            var mod = pos % alignment;
            if (mod != 0)
            {
                Position += alignment - mod;
            }
        }

        public string ReadAlignedString()
        {
            var length = ReadInt32();
            if (length < 0)
                throw new InvalidDataException($"Invalid string length {length}.");

            // Alignment is relative to the stream, even if the length field was unaligned.
            long padding = (-(Position + length)) & 3;
            if (length + padding > Remaining)
                throw new EndOfStreamException($"Not enough bytes for an aligned string of length {length}.");

            var data = ReadBytes(length);
            if (data.Length != length)
                throw new EndOfStreamException($"Expected {length} string bytes, got {data.Length}.");
            if (padding != 0) Position += padding;
            return Encoding.UTF8.GetString(data);
        }

        public string ReadStringToNull(int maxLength = 32767)
        {
            var bytes = new List<byte>();
            int count = 0;
            while (Remaining > 0 && count < maxLength)
            {
                var b = ReadByte();
                if (b == 0)
                {
                    break;
                }
                bytes.Add(b);
                count++;
            }
            return Encoding.UTF8.GetString(bytes.ToArray());
        }

        public Quaternion ReadQuaternion()
        {
            return new Quaternion(ReadSingle(), ReadSingle(), ReadSingle(), ReadSingle());
        }

        public Vector2 ReadVector2()
        {
            return new Vector2(ReadSingle(), ReadSingle());
        }

        public Vector4 ReadVector4()
        {
            return new Vector4(ReadSingle(), ReadSingle(), ReadSingle(), ReadSingle());
        }

        public Color ReadColor4()
        {
            return new Color(ReadSingle(), ReadSingle(), ReadSingle(), ReadSingle());
        }

        public Matrix4x4 ReadMatrix()
        {
            return new Matrix4x4(ReadSingleArray(16));
        }

        public Float ReadFloat()
        {
            return new Float(ReadSingle());
        }

        public int ReadMhyInt()
        {
            var buffer = ReadBytes(6);
            return buffer[2] | (buffer[4] << 8) | (buffer[0] << 0x10) | (buffer[5] << 0x18);
        }

        public uint ReadMhyUInt()
        {
            var buffer = ReadBytes(7);
            return (uint)(buffer[1] | (buffer[6] << 8) | (buffer[3] << 0x10) | (buffer[2] << 0x18));
        }

        public string ReadMhyString()
        {
            var pos = BaseStream.Position;
            var str = ReadStringToNull();
            BaseStream.Position += 0x105 - (BaseStream.Position - pos);
            return str;
        }

        private int ReadArrayLength(int length, int minElementBytes)
        {
            if (length == -1)
                length = ReadInt32();
            if (length < 0)
                throw new InvalidDataException($"Invalid array length {length}.");
            // Even empty strings and nested arrays require a length prefix per element.
            if (length > 0 && BaseStream.CanSeek && (long)length * minElementBytes > Remaining)
                throw new EndOfStreamException($"Not enough bytes for {length} array elements.");
            return length;
        }

        internal T[] ReadArray<T>(Func<T> del, int length, int minElementBytes)
        {
            length = ReadArrayLength(length, minElementBytes);
            if (length < 0x1000)
            {
                var array = new T[length];
                for (int i = 0; i < length; i++)
                {
                    array[i] = del();
                }
                return array;
            }
            else
            {
                var list = new List<T>();
                for (int i = 0; i < length; i++)
                {
                    list.Add(del());
                }
                return list.ToArray();
            }
        }

        public bool[] ReadBooleanArray(int length = -1) => ReadArray(ReadBoolean, length, 1);

        public byte[] ReadUInt8Array(int length = -1)
        {
            length = ReadArrayLength(length, 1);
            var data = ReadBytes(length);
            if (data.Length != length)
                throw new EndOfStreamException($"Expected {length} array bytes, got {data.Length}.");
            return data;
        }

        public short[] ReadInt16Array(int length = -1) => ReadArray(ReadInt16, length, sizeof(short));

        public ushort[] ReadUInt16Array(int length = -1) => ReadArray(ReadUInt16, length, sizeof(ushort));

        public int[] ReadInt32Array(int length = -1) => ReadArray(ReadInt32, length, sizeof(int));

        public uint[] ReadUInt32Array(int length = -1) => ReadArray(ReadUInt32, length, sizeof(uint));

        public ulong[] ReadUInt64Array(int length = -1) => ReadArray(ReadUInt64, length, sizeof(ulong));

        public uint[][] ReadUInt32ArrayArray(int length = -1) => ReadArray(() => ReadUInt32Array(), length, sizeof(int));

        public float[] ReadSingleArray(int length = -1) => ReadArray(ReadSingle, length, sizeof(float));

        public string[] ReadStringArray(int length = -1) => ReadArray(ReadAlignedString, length, sizeof(int));

        public Vector2[] ReadVector2Array(int length = -1) => ReadArray(ReadVector2, length, 2 * sizeof(float));

        public Vector4[] ReadVector4Array(int length = -1) => ReadArray(ReadVector4, length, 4 * sizeof(float));

        public Matrix4x4[] ReadMatrixArray(int length = -1) => ReadArray(ReadMatrix, length, 16 * sizeof(float));
    }
}

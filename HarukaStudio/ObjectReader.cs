using System;
using System.IO;

namespace HarukaStudio
{
    public class ObjectReader : EndianBinaryReader
    {
        public SerializedFile assetsFile;
        public Game Game;
        public long m_PathID;
        public long byteStart;
        public uint byteSize;
        public ClassIDType type;
        public SerializedType serializedType;
        public BuildTarget platform;
        public SerializedFileFormatVersion m_Version;

        public override long Remaining => Math.Min(base.Remaining, byteSize - (Position - byteStart));
        public int[] version => assetsFile.version;
        public BuildType buildType => assetsFile.buildType;

        public ObjectReader(EndianBinaryReader reader, SerializedFile assetsFile, ObjectInfo objectInfo, Game game) : base(reader.BaseStream, reader.Endian, leaveOpen: true)
        {
            this.assetsFile = assetsFile;
            Game = game;
            m_PathID = objectInfo.m_PathID;
            byteStart = objectInfo.byteStart;
            byteSize = objectInfo.byteSize;
            if (Enum.IsDefined(typeof(ClassIDType), objectInfo.classID))
            {
                type = (ClassIDType)objectInfo.classID;
            }
            else
            {
                type = ClassIDType.UnknownType;
                Logger.Warning($"Object {m_PathID} in {assetsFile.fileName} has unknown class ID {objectInfo.classID}.");
            }
            serializedType = objectInfo.serializedType;
            platform = assetsFile.m_TargetPlatform;
            m_Version = assetsFile.header.m_Version;

            Logger.Verbose($"Initialized the reader for {type} in {assetsFile.fileName}, PathID {m_PathID}.");
        }

        internal void EnsureRange(long offset, long count)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(count);
            if (offset < byteStart || offset - byteStart > byteSize - count)
                throw new EndOfStreamException($"Read outside {type} object {m_PathID} in {assetsFile.fileName}.");
        }

        public override int Read(byte[] buffer, int index, int count)
        {
            EnsureRange(Position, count);
            return base.Read(buffer, index, count);
        }

        public override int Read(Span<byte> buffer)
        {
            EnsureRange(Position, buffer.Length);
            return base.Read(buffer);
        }

        public override byte[] ReadBytes(int count)
        {
            EnsureRange(Position, count);
            return base.ReadBytes(count);
        }

        public override byte ReadByte()
        {
            EnsureRange(Position, 1);
            return base.ReadByte();
        }

        public override sbyte ReadSByte() => unchecked((sbyte)ReadByte());
        public override bool ReadBoolean() => ReadByte() != 0;

        public void Reset()
        {
            Logger.Verbose($"Resetting reader position to object offset 0x{byteStart:X8}...");
            Position = byteStart;
        }

        public int BytesLeft()
        {
            return (int)(byteSize - (Position - byteStart));
        }

        // Pre-5.4 objects store an extra float after each three-component vector.
        private bool HasCompactVector3 => version[0] > 5 || (version[0] == 5 && version[1] >= 4);
        private int Vector3Bytes => (HasCompactVector3 ? 3 : 4) * sizeof(float);

        public Vector3 ReadVector3()
        {
            if (HasCompactVector3)
            {
                return new Vector3(ReadSingle(), ReadSingle(), ReadSingle());
            }
            else
            {
                return new Vector4(ReadSingle(), ReadSingle(), ReadSingle(), ReadSingle());
            }
        }

        public XForm ReadXForm()
        {
            var t = ReadVector3();
            var q = ReadQuaternion();
            var s = ReadVector3();

            return new XForm(t, q, s);
        }

        public XForm ReadXForm4()
        {
            var t = ReadVector4();
            var q = ReadQuaternion();
            var s = ReadVector4();

            return new XForm(t, q, s);
        }

        public Vector3[] ReadVector3Array(int length = -1) => ReadArray(ReadVector3, length, Vector3Bytes);

        public XForm[] ReadXFormArray()
        {
            return ReadArray(ReadXForm, -1, 2 * Vector3Bytes + 4 * sizeof(float));
        }
    }
}

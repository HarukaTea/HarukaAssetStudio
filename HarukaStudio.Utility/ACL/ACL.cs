using System;
using System.IO;
using System.Runtime.InteropServices;
using HarukaStudio.PInvoke;

namespace ACLLibs
{
    public struct DecompressedClip
    {
        public IntPtr Values;
        public int ValuesCount;
        public IntPtr Times;
        public int TimesCount;
    }
    public static class ACL
    {
        private const string DLL_NAME = "HarukaStudio.ACL.MHY";
        static ACL()
        {
            DllLoader.PreloadDll(DLL_NAME, archSpecific: false);
        }
        public static void DecompressClip(byte[] data, out float[] values, out float[] times)
        {
            var decompressedClip = new DecompressedClip();
            DecompressClip(data, ref decompressedClip);

            values = new float[decompressedClip.ValuesCount];
            Marshal.Copy(decompressedClip.Values, values, 0, decompressedClip.ValuesCount);

            times = new float[decompressedClip.TimesCount];
            Marshal.Copy(decompressedClip.Times, times, 0, decompressedClip.TimesCount);

            Dispose(ref decompressedClip);
        }

        #region importfunctions

        [DllImport(DLL_NAME, CallingConvention = CallingConvention.Cdecl)]
        private static extern void DecompressClip(byte[] data, ref DecompressedClip decompressedClip);

        [DllImport(DLL_NAME, CallingConvention = CallingConvention.Cdecl)]
        private static extern void Dispose(ref DecompressedClip decompressedClip);

        #endregion
    }

    public static class DBACL
    {
        private const string DLL_NAME = "HarukaStudio.ACL.DB";
        static DBACL()
        {
            // x64 only, so they live in the application directory rather than in x86/x64.
            DllLoader.PreloadDll(DLL_NAME, archSpecific: false);
        }
        public static unsafe void DecompressTracks(byte[] data, byte[] db, out float[] values, out float[] times)
        {
            // A transform-only clip has no scalar track set. The native reader probes
            // the next aligned header, which must be readable and have an invalid tag.
            int paddedLength = checked(((data.Length + 15) & ~15) + 32);
            var tracks = (byte*)NativeMemory.AlignedAlloc((nuint)paddedLength, 16);
            byte* database = null;
            var clip = new DecompressedClip();
            try
            {
                data.AsSpan().CopyTo(new Span<byte>(tracks, data.Length));
                new Span<byte>(tracks + data.Length, paddedLength - data.Length).Clear();
                if (db.Length > 0)
                {
                    database = (byte*)NativeMemory.AlignedAlloc((nuint)db.Length, 16);
                    db.AsSpan().CopyTo(new Span<byte>(database, db.Length));
                }
                // Medium and low tier samples follow the database header in external .resS data.
                nint streamer = TryGetDatabaseBulkOffset(db, out var offset) ? (nint)(database + offset) : 0;
                DecompressTracks((nint)tracks, (nint)database, streamer, ref clip);
                values = new float[clip.ValuesCount];
                times = new float[clip.TimesCount];
                if (values.Length > 0) Marshal.Copy(clip.Values, values, 0, values.Length);
                if (times.Length > 0) Marshal.Copy(clip.Times, times, 0, times.Length);
            }
            finally
            {
                if (clip.Values != 0 || clip.Times != 0) Dispose(ref clip);
                NativeMemory.AlignedFree(database);
                NativeMemory.AlignedFree(tracks);
            }
        }

        // Serialized database layout (acl): [raw_buffer_header: 8 bytes, size + hash]
        // [database_header: 56 bytes, tag 0xAC11DB01 first] [chunk descriptions: 8 * (numChunks0 + numChunks1)]
        // [clip metadata: 8 * numClips]. When the bulk data is not stored inline the clip reader
        // re-appends the streamed bulk right behind that structure, so its offset is the end
        // of the serialized structure:
        //   bulk offset = 8 + 56 + 8 * (numChunks0 + numChunks1 + numClips)
        // Field offsets within the database byte array (little endian): tag @ 8,
        // misc_packed @ 14 (bit 0 = bulk data inline), numChunks0 @ 16, numChunks1 @ 20,
        // numClips @ 28, bulk_data_size @ 40 / 44.
        private static bool TryGetDatabaseBulkOffset(byte[] db, out long bulkDataOffset)
        {
            bulkDataOffset = 0;
            if (db == null || db.Length < 64)
                return false;

            if (BitConverter.ToUInt32(db, 8) != 0xAC11DB01)
                return false;

            if ((BitConverter.ToUInt16(db, 14) & 1) != 0)
                return false;   // bulk data inline: keep the current behavior

            var numChunks0 = BitConverter.ToUInt32(db, 16);
            var numChunks1 = BitConverter.ToUInt32(db, 20);
            var numClips = BitConverter.ToUInt32(db, 28);
            var mediumSize = BitConverter.ToUInt32(db, 40);
            var lowSize = BitConverter.ToUInt32(db, 44);

            bulkDataOffset = 64 + 8L * ((long)numChunks0 + numChunks1 + numClips);

            // the native side reads the medium bulk at the pointer and the low bulk right
            // behind it (aligned to 4); keep both inside the buffer
            var mediumEnd = (mediumSize + 3L) & ~3L;
            return bulkDataOffset + mediumEnd + lowSize <= db.Length;
        }

        #region importfunctions

        [DllImport(DLL_NAME, CallingConvention = CallingConvention.Cdecl)]
        private static extern void DecompressTracks(nint data, nint db, nint streamer, ref DecompressedClip decompressedClip);

        [DllImport(DLL_NAME, CallingConvention = CallingConvention.Cdecl)]
        private static extern void Dispose(ref DecompressedClip decompressedClip);

        #endregion
    }
}

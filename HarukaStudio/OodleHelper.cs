using System;
using System.IO;
using System.Runtime.InteropServices;

namespace HarukaStudio;
public static class OodleHelper
{
    [DllImport(@"HarukaStudio.Ooz.dll", CallingConvention = CallingConvention.StdCall)]
    static extern int Ooz_Decompress(ref byte compressedBuffer, int compressedBufferSize, ref byte decompressedBuffer, int decompressedBufferSize, int fuzzSafe, int checkCRC, int verbosity, IntPtr rawBuffer, int rawBufferSize, IntPtr fpCallback, IntPtr callbackUserData, IntPtr decoderMemory, IntPtr decoderMemorySize, int threadPhase);

    public static int Decompress(Span<byte> compressed, Span<byte> decompressed)
    {
        int numWrite = -1;
        try
        {
            numWrite = Ooz_Decompress(ref compressed[0], compressed.Length, ref decompressed[0], decompressed.Length, 1, 0, 0, 0, 0, 0, 0, 0, 0, 3);
        }
        catch (Exception e)
        {
            throw new IOException($"Oodle 解压错误：实际写入 {numWrite} 字节，预期为 {decompressed.Length} 字节。", e);
        }

        return numWrite;
    }
}

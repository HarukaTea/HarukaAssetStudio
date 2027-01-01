using System;
using System.Runtime.InteropServices;

namespace HarukaStudio
{
    /// <summary>
    /// Helper class for Half conversions and some low level operations.
    /// This class is internally used in the Half class.
    /// </summary>
    [ComVisible(false)]
    internal static class HalfHelper
    {
        // Bit casts preserve the serialized payload. The runtime handles rounding
        // and NaNs when converting to or from a different floating-point format.
        public static System.Half ToSystemHalf(Half half) => BitConverter.UInt16BitsToHalf(half.value);
        public static Half FromSystemHalf(System.Half half) => Half.ToHalf(BitConverter.HalfToUInt16Bits(half));

        public static Half Negate(Half half)
        {
            return Half.ToHalf((ushort)(half.value ^ 0x8000));
        }
        public static Half Abs(Half half)
        {
            return Half.ToHalf((ushort)(half.value & 0x7fff));
        }

        public static bool IsNaN(Half half)
        {
            return ((half.value & 0x7fff) > 0x7c00);
        }
        public static bool IsInfinity(Half half)
        {
            return ((half.value & 0x7fff) == 0x7c00);
        }
        public static bool IsPositiveInfinity(Half half)
        {
            return (half.value == 0x7c00);
        }
        public static bool IsNegativeInfinity(Half half)
        {
            return (half.value == 0xfc00);
        }
    }
}

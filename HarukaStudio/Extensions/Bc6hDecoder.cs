using System;
using System.Buffers.Binary;

namespace HarukaStudio
{
    /// <summary>
    /// Clean-room software decoder for Direct3D 11 / Khronos BC6H (UF16 unsigned half-float)
    /// block-compressed HDR textures. Outputs linear RGB float values or clamped BGRA8 pixels.
    /// </summary>
    public static class Bc6hDecoder
    {
        private static readonly int[] Weights3 = { 0, 9, 18, 27, 37, 46, 55, 64 };
        private static readonly int[] Weights4 = { 0, 4, 9, 13, 17, 21, 26, 30, 34, 38, 43, 47, 51, 55, 60, 64 };

        // Standard D3D11 BC6H/BC7 2-subset partition table (32 partitions x 16 texels).
        private static readonly byte[,] PartitionTable2 =
        {
            {0,0,1,1,0,0,1,1,0,0,1,1,0,0,1,1}, {0,0,0,1,0,0,0,1,0,0,0,1,0,0,0,1},
            {0,1,1,1,0,1,1,1,0,1,1,1,0,1,1,1}, {0,0,0,1,0,0,1,1,0,0,1,1,0,1,1,1},
            {0,0,0,0,0,0,0,1,0,0,0,1,0,0,1,1}, {0,0,1,1,0,1,1,1,0,1,1,1,1,1,1,1},
            {0,0,0,1,0,0,1,1,0,1,1,1,1,1,1,1}, {0,0,0,0,0,0,0,1,0,0,1,1,0,1,1,1},
            {0,0,0,0,0,0,0,0,0,0,0,1,0,0,1,1}, {0,0,1,1,0,1,1,1,1,1,1,1,1,1,1,1},
            {0,0,0,0,0,0,0,1,0,1,1,1,1,1,1,1}, {0,0,0,0,0,0,0,0,0,0,0,1,0,1,1,1},
            {0,0,0,1,0,1,1,1,1,1,1,1,1,1,1,1}, {0,0,0,0,0,0,0,0,1,1,1,1,1,1,1,1},
            {0,0,0,0,1,1,1,1,1,1,1,1,1,1,1,1}, {0,0,0,0,0,0,0,0,0,0,0,0,1,1,1,1},
            {0,0,0,0,1,0,0,0,1,1,1,0,1,1,1,1}, {0,1,1,1,0,0,0,1,0,0,0,0,0,0,0,0},
            {0,0,0,0,0,0,0,0,1,0,0,0,1,1,1,0}, {0,1,1,1,0,0,1,1,0,0,0,1,0,0,0,0},
            {0,0,1,1,0,0,0,1,0,0,0,0,0,0,0,0}, {0,0,0,0,1,0,0,0,1,1,0,0,1,1,1,0},
            {0,0,0,0,0,0,0,0,1,0,0,0,1,1,0,0}, {0,1,1,1,0,0,1,1,0,0,1,1,0,0,0,1},
            {0,0,1,1,0,0,0,1,0,0,0,1,0,0,0,0}, {0,0,0,0,1,0,0,0,1,0,0,0,1,1,0,0},
            {0,1,1,0,0,1,1,0,0,1,1,0,0,1,1,0}, {0,0,1,1,0,1,1,0,0,1,1,0,1,1,0,0},
            {0,0,0,1,0,1,1,1,1,1,1,0,1,0,0,0}, {0,0,0,0,1,1,1,1,1,1,1,1,0,0,0,0},
            {0,1,1,1,0,0,0,1,1,0,0,0,1,1,1,0}, {0,0,1,1,1,0,0,1,1,0,0,1,1,1,0,0}
        };

        // Anchor index for subset 1 in each of the 32 2-subset partitions (subset 0 anchor is always 0).
        private static readonly byte[] AnchorIndex2 =
        {
            15,15,15,15,15,15,15,15,
            15,15,15,15,15,15,15,15,
            15, 2, 8, 2, 2, 8, 8,15,
             2, 8, 2, 2, 8, 8, 2, 2
        };

        private ref struct BitReader
        {
            private readonly ulong _lo;
            private readonly ulong _hi;
            private int _pos;

            public BitReader(ReadOnlySpan<byte> block)
            {
                _lo = BinaryPrimitives.ReadUInt64LittleEndian(block);
                _hi = BinaryPrimitives.ReadUInt64LittleEndian(block.Slice(8));
                _pos = 0;
            }

            public uint Read(int count)
            {
                if (count == 0) return 0;
                uint result;
                if (_pos < 64)
                {
                    if (_pos + count <= 64)
                    {
                        result = (uint)((_lo >> _pos) & ((1UL << count) - 1UL));
                    }
                    else
                    {
                        int loBits = 64 - _pos;
                        ulong loPart = _lo >> _pos;
                        ulong hiPart = _hi & ((1UL << (count - loBits)) - 1UL);
                        result = (uint)(loPart | (hiPart << loBits));
                    }
                }
                else
                {
                    int shift = _pos - 64;
                    result = (uint)((_hi >> shift) & ((1UL << count) - 1UL));
                }
                _pos += count;
                return result;
            }

            public uint Peek(int bitOffset, int count)
            {
                if (bitOffset < 64)
                {
                    if (bitOffset + count <= 64)
                        return (uint)((_lo >> bitOffset) & ((1UL << count) - 1UL));
                    int loBits = 64 - bitOffset;
                    ulong loPart = _lo >> bitOffset;
                    ulong hiPart = _hi & ((1UL << (count - loBits)) - 1UL);
                    return (uint)(loPart | (hiPart << loBits));
                }
                return (uint)((_hi >> (bitOffset - 64)) & ((1UL << count) - 1UL));
            }
        }

        private static int SignExtend(int value, int bits)
        {
            int shift = 32 - bits;
            return (value << shift) >> shift;
        }

        private static uint ReverseBits(uint value, int bits)
        {
            uint r = 0;
            for (int i = 0; i < bits; i++)
            {
                r = (r << 1) | ((value >> i) & 1u);
            }
            return r;
        }

        private static int UnquantizeUF16(int val, int prec)
        {
            if (prec >= 15) return val;
            if (val == 0) return 0;
            if (val == ((1 << prec) - 1)) return 0xFFFF;
            return ((val << 16) + 0x8000) >> prec;
        }

        private static float FinishUnquantizeUF16(int comp)
        {
            int halfBits = (comp * 31) >> 6;
            if (halfBits < 0) halfBits = 0;
            else if (halfBits > 0x7BFF) halfBits = 0x7BFF;
            return (float)BitConverter.UInt16BitsToHalf((ushort)halfBits);
        }

        public static long RequiredBytes(int width, int height)
        {
            long bw = ((long)width + 3) / 4;
            long bh = ((long)height + 3) / 4;
            return bw * bh * 16;
        }

        /// <summary>
        /// Decodes a BC6H UF16 image into linear RGB float buffer (length >= width * height * 3).
        /// </summary>
        public static bool DecodeToRgbFloat(ReadOnlySpan<byte> input, int width, int height, Span<float> rgbOut)
        {
            if (width <= 0 || height <= 0) return false;
            long needed = RequiredBytes(width, height);
            if (input.Length < needed || rgbOut.Length < (long)width * height * 3)
                return false;

            int blocksX = (width + 3) / 4;
            int blocksY = (height + 3) / 4;
            Span<float> blockRgb = stackalloc float[16 * 3];

            int blockOffset = 0;
            for (int by = 0; by < blocksY; by++)
            {
                int py0 = by * 4;
                int rows = Math.Min(4, height - py0);
                for (int bx = 0; bx < blocksX; bx++)
                {
                    DecodeBlockUF16(input.Slice(blockOffset, 16), blockRgb);
                    blockOffset += 16;

                    int px0 = bx * 4;
                    int cols = Math.Min(4, width - px0);
                    for (int y = 0; y < rows; y++)
                    {
                        int dstRow = ((py0 + y) * width + px0) * 3;
                        int srcRow = y * 4 * 3;
                        blockRgb.Slice(srcRow, cols * 3).CopyTo(rgbOut.Slice(dstRow, cols * 3));
                    }
                }
            }
            return true;
        }

        /// <summary>
        /// Decodes a BC6H UF16 image into clamped BGRA32 bytes (length >= width * height * 4).
        /// </summary>
        public static bool DecodeToBgra32(ReadOnlySpan<byte> input, int width, int height, Span<byte> bgraOut)
        {
            if (width <= 0 || height <= 0) return false;
            long needed = RequiredBytes(width, height);
            if (input.Length < needed || bgraOut.Length < (long)width * height * 4)
                return false;

            int blocksX = (width + 3) / 4;
            int blocksY = (height + 3) / 4;
            Span<float> blockRgb = stackalloc float[16 * 3];

            int blockOffset = 0;
            for (int by = 0; by < blocksY; by++)
            {
                int py0 = by * 4;
                int rows = Math.Min(4, height - py0);
                for (int bx = 0; bx < blocksX; bx++)
                {
                    DecodeBlockUF16(input.Slice(blockOffset, 16), blockRgb);
                    blockOffset += 16;

                    int px0 = bx * 4;
                    int cols = Math.Min(4, width - px0);
                    for (int y = 0; y < rows; y++)
                    {
                        for (int x = 0; x < cols; x++)
                        {
                            int s = (y * 4 + x) * 3;
                            int d = ((py0 + y) * width + (px0 + x)) * 4;
                            bgraOut[d] = FloatToByte(blockRgb[s + 2]);
                            bgraOut[d + 1] = FloatToByte(blockRgb[s + 1]);
                            bgraOut[d + 2] = FloatToByte(blockRgb[s]);
                            bgraOut[d + 3] = 255;
                        }
                    }
                }
            }
            return true;
        }

        private static byte FloatToByte(float v)
        {
            if (float.IsNaN(v) || v <= 0f) return 0;
            if (v >= 1f) return 255;
            return (byte)MathF.Round(v * 255f);
        }

        public static void DecodeBlockUF16(ReadOnlySpan<byte> block, Span<float> rgbOut)
        {
            var br = new BitReader(block);
            uint mode2 = br.Peek(0, 2);
            int mode;
            if (mode2 == 0) mode = 0;
            else if (mode2 == 1) mode = 1;
            else
            {
                uint mode5 = br.Peek(0, 5);
                mode = mode5 switch
                {
                    0b00010 => 2,
                    0b00110 => 3,
                    0b01010 => 4,
                    0b01110 => 5,
                    0b10010 => 6,
                    0b10110 => 7,
                    0b11010 => 8,
                    0b11110 => 9,
                    0b00011 => 10,
                    0b00111 => 11,
                    0b01011 => 12,
                    0b01111 => 13,
                    _ => -1 // Reserved mode -> black
                };
            }

            if (mode < 0)
            {
                rgbOut.Slice(0, 48).Clear();
                return;
            }

            // Endpoints: [subset 0..1][endpoint 0..1][channel 0..2] -> flat 12 ints
            // ep[0..2] = (r0,g0,b0), ep[3..5] = (r1,g1,b1), ep[6..8] = (r2,g2,b2), ep[9..11] = (r3,g3,b3)
            int r0 = 0, g0 = 0, b0 = 0;
            int r1 = 0, g1 = 0, b1 = 0;
            int r2 = 0, g2 = 0, b2 = 0;
            int r3 = 0, g3 = 0, b3 = 0;

            int epBits, dR = 0, dG = 0, dB = 0;
            bool transformed;
            bool twoSubsets = mode < 10;
            int partition = 0;

            // Exact D3D11 BC6H bit packing per mode
            switch (mode)
            {
                case 0: // 2-bit mode 00, 10-bit ep, delta (5,5,5)
                    br.Read(2);
                    g2 = (int)br.Read(1) << 4;
                    b2 = (int)br.Read(1) << 4;
                    b3 = (int)br.Read(1) << 4;
                    r0 = (int)br.Read(10);
                    g0 = (int)br.Read(10);
                    b0 = (int)br.Read(10);
                    r1 = (int)br.Read(5);
                    g3 = (int)br.Read(1) << 4;
                    g2 |= (int)br.Read(4);
                    g1 = (int)br.Read(5);
                    b3 |= (int)br.Read(1);
                    g3 |= (int)br.Read(4);
                    b1 = (int)br.Read(5);
                    b3 |= (int)br.Read(1) << 1;
                    b2 |= (int)br.Read(4);
                    r2 = (int)br.Read(5);
                    b3 |= (int)br.Read(1) << 2;
                    r3 = (int)br.Read(5);
                    b3 |= (int)br.Read(1) << 3;
                    partition = (int)br.Read(5);
                    epBits = 10; dR = 5; dG = 5; dB = 5; transformed = true;
                    break;

                case 1: // 2-bit mode 01, 7-bit ep, delta (6,6,6)
                    br.Read(2);
                    g2 = (int)br.Read(1) << 5;
                    g3 = (int)br.Read(1) << 4;
                    g3 |= (int)br.Read(1) << 5;
                    r0 = (int)br.Read(7);
                    b3 = (int)br.Read(1);
                    b3 |= (int)br.Read(1) << 1;
                    b2 = (int)br.Read(1) << 4;
                    g0 = (int)br.Read(7);
                    b2 |= (int)br.Read(1) << 5;
                    b3 |= (int)br.Read(1) << 2;
                    g2 |= (int)br.Read(1) << 4;
                    b0 = (int)br.Read(7);
                    b3 |= (int)br.Read(1) << 3;
                    b3 |= (int)br.Read(1) << 5;
                    b3 |= (int)br.Read(1) << 4;
                    r1 = (int)br.Read(6);
                    g2 |= (int)br.Read(4);
                    g1 = (int)br.Read(6);
                    g3 |= (int)br.Read(4);
                    b1 = (int)br.Read(6);
                    b2 |= (int)br.Read(4);
                    r2 = (int)br.Read(6);
                    r3 = (int)br.Read(6);
                    partition = (int)br.Read(5);
                    epBits = 7; dR = 6; dG = 6; dB = 6; transformed = true;
                    break;

                case 2: // 5-bit mode 00010, 11-bit ep, delta (5,4,4)
                    br.Read(5);
                    r0 = (int)br.Read(10);
                    g0 = (int)br.Read(10);
                    b0 = (int)br.Read(10);
                    r1 = (int)br.Read(5);
                    r0 |= (int)br.Read(1) << 10;
                    g2 = (int)br.Read(4);
                    g1 = (int)br.Read(4);
                    g0 |= (int)br.Read(1) << 10;
                    b3 = (int)br.Read(1);
                    g3 = (int)br.Read(4);
                    b1 = (int)br.Read(4);
                    b0 |= (int)br.Read(1) << 10;
                    b3 |= (int)br.Read(1) << 1;
                    b2 = (int)br.Read(4);
                    r2 = (int)br.Read(5);
                    b3 |= (int)br.Read(1) << 2;
                    r3 = (int)br.Read(5);
                    b3 |= (int)br.Read(1) << 3;
                    partition = (int)br.Read(5);
                    epBits = 11; dR = 5; dG = 4; dB = 4; transformed = true;
                    break;

                case 3: // 5-bit mode 00110, 11-bit ep, delta (4,5,4)
                    br.Read(5);
                    r0 = (int)br.Read(10);
                    g0 = (int)br.Read(10);
                    b0 = (int)br.Read(10);
                    r1 = (int)br.Read(4);
                    r0 |= (int)br.Read(1) << 10;
                    g3 = (int)br.Read(1) << 4;
                    g2 = (int)br.Read(4);
                    g1 = (int)br.Read(5);
                    g0 |= (int)br.Read(1) << 10;
                    g3 |= (int)br.Read(4);
                    b1 = (int)br.Read(4);
                    b0 |= (int)br.Read(1) << 10;
                    b3 = (int)br.Read(1) << 1;
                    b2 = (int)br.Read(4);
                    r2 = (int)br.Read(4);
                    b3 |= (int)br.Read(1);
                    b3 |= (int)br.Read(1) << 2;
                    r3 = (int)br.Read(4);
                    g2 |= (int)br.Read(1) << 4;
                    b3 |= (int)br.Read(1) << 3;
                    partition = (int)br.Read(5);
                    epBits = 11; dR = 4; dG = 5; dB = 4; transformed = true;
                    break;

                case 4: // 5-bit mode 01010, 11-bit ep, delta (4,4,5)
                    br.Read(5);
                    r0 = (int)br.Read(10);
                    g0 = (int)br.Read(10);
                    b0 = (int)br.Read(10);
                    r1 = (int)br.Read(4);
                    r0 |= (int)br.Read(1) << 10;
                    b2 = (int)br.Read(1) << 4;
                    g2 = (int)br.Read(4);
                    g1 = (int)br.Read(4);
                    g0 |= (int)br.Read(1) << 10;
                    b3 = (int)br.Read(1);
                    g3 = (int)br.Read(4);
                    b1 = (int)br.Read(5);
                    b0 |= (int)br.Read(1) << 10;
                    b2 |= (int)br.Read(4);
                    r2 = (int)br.Read(4);
                    b3 |= (int)br.Read(1) << 1;
                    b3 |= (int)br.Read(1) << 2;
                    r3 = (int)br.Read(4);
                    b3 |= (int)br.Read(1) << 4;
                    b3 |= (int)br.Read(1) << 3;
                    partition = (int)br.Read(5);
                    epBits = 11; dR = 4; dG = 4; dB = 5; transformed = true;
                    break;

                case 5: // 5-bit mode 01110, 9-bit ep, delta (5,5,5)
                    br.Read(5);
                    r0 = (int)br.Read(9);
                    b2 = (int)br.Read(1) << 4;
                    g0 = (int)br.Read(9);
                    g2 = (int)br.Read(1) << 4;
                    b0 = (int)br.Read(9);
                    b3 = (int)br.Read(1) << 4;
                    r1 = (int)br.Read(5);
                    g3 = (int)br.Read(1) << 4;
                    g2 |= (int)br.Read(4);
                    g1 = (int)br.Read(5);
                    b3 |= (int)br.Read(1);
                    g3 |= (int)br.Read(4);
                    b1 = (int)br.Read(5);
                    b3 |= (int)br.Read(1) << 1;
                    b2 |= (int)br.Read(4);
                    r2 = (int)br.Read(5);
                    b3 |= (int)br.Read(1) << 2;
                    r3 = (int)br.Read(5);
                    b3 |= (int)br.Read(1) << 3;
                    partition = (int)br.Read(5);
                    epBits = 9; dR = 5; dG = 5; dB = 5; transformed = true;
                    break;

                case 6: // 5-bit mode 10010, 8-bit ep, delta (6,5,5)
                    br.Read(5);
                    r0 = (int)br.Read(8);
                    g3 = (int)br.Read(1) << 4;
                    b2 = (int)br.Read(1) << 4;
                    g0 = (int)br.Read(8);
                    b3 = (int)br.Read(1) << 2;
                    g2 = (int)br.Read(1) << 4;
                    b0 = (int)br.Read(8);
                    b3 |= (int)br.Read(1) << 3;
                    b3 |= (int)br.Read(1) << 4;
                    r1 = (int)br.Read(6);
                    g2 |= (int)br.Read(4);
                    g1 = (int)br.Read(5);
                    b3 |= (int)br.Read(1);
                    g3 |= (int)br.Read(4);
                    b1 = (int)br.Read(5);
                    b3 |= (int)br.Read(1) << 1;
                    b2 |= (int)br.Read(4);
                    r2 = (int)br.Read(6);
                    r3 = (int)br.Read(6);
                    partition = (int)br.Read(5);
                    epBits = 8; dR = 6; dG = 5; dB = 5; transformed = true;
                    break;

                case 7: // 5-bit mode 10110, 8-bit ep, delta (5,6,5)
                    br.Read(5);
                    r0 = (int)br.Read(8);
                    b3 = (int)br.Read(1);
                    b2 = (int)br.Read(1) << 4;
                    g0 = (int)br.Read(8);
                    g2 = (int)br.Read(1) << 5;
                    g2 |= (int)br.Read(1) << 4;
                    b0 = (int)br.Read(8);
                    g3 = (int)br.Read(1) << 5;
                    b3 |= (int)br.Read(1) << 4;
                    r1 = (int)br.Read(5);
                    g3 |= (int)br.Read(1) << 4;
                    g2 |= (int)br.Read(4);
                    g1 = (int)br.Read(6);
                    g3 |= (int)br.Read(4);
                    b1 = (int)br.Read(5);
                    b3 |= (int)br.Read(1) << 1;
                    b2 |= (int)br.Read(4);
                    r2 = (int)br.Read(5);
                    b3 |= (int)br.Read(1) << 2;
                    r3 = (int)br.Read(5);
                    b3 |= (int)br.Read(1) << 3;
                    partition = (int)br.Read(5);
                    epBits = 8; dR = 5; dG = 6; dB = 5; transformed = true;
                    break;

                case 8: // 5-bit mode 11010, 8-bit ep, delta (5,5,6)
                    br.Read(5);
                    r0 = (int)br.Read(8);
                    b3 = (int)br.Read(1) << 1;
                    b2 = (int)br.Read(1) << 4;
                    g0 = (int)br.Read(8);
                    b2 |= (int)br.Read(1) << 5;
                    g2 = (int)br.Read(1) << 4;
                    b0 = (int)br.Read(8);
                    b3 |= (int)br.Read(1) << 5;
                    b3 |= (int)br.Read(1) << 4;
                    r1 = (int)br.Read(5);
                    g3 = (int)br.Read(1) << 4;
                    g2 |= (int)br.Read(4);
                    g1 = (int)br.Read(5);
                    b3 |= (int)br.Read(1);
                    g3 |= (int)br.Read(4);
                    b1 = (int)br.Read(6);
                    b2 |= (int)br.Read(4);
                    r2 = (int)br.Read(5);
                    b3 |= (int)br.Read(1) << 2;
                    r3 = (int)br.Read(5);
                    b3 |= (int)br.Read(1) << 3;
                    partition = (int)br.Read(5);
                    epBits = 8; dR = 5; dG = 5; dB = 6; transformed = true;
                    break;

                case 9: // 5-bit mode 11110, 6-bit ep, untransformed
                    br.Read(5);
                    r0 = (int)br.Read(6);
                    g3 = (int)br.Read(1) << 4;
                    b3 = (int)br.Read(1);
                    b3 |= (int)br.Read(1) << 1;
                    b2 = (int)br.Read(1) << 4;
                    g0 = (int)br.Read(6);
                    g2 = (int)br.Read(1) << 5;
                    b2 |= (int)br.Read(1) << 5;
                    b3 |= (int)br.Read(1) << 2;
                    g2 |= (int)br.Read(1) << 4;
                    b0 = (int)br.Read(6);
                    g3 |= (int)br.Read(1) << 5;
                    b3 |= (int)br.Read(1) << 3;
                    b3 |= (int)br.Read(1) << 5;
                    b3 |= (int)br.Read(1) << 4;
                    r1 = (int)br.Read(6);
                    g2 |= (int)br.Read(4);
                    g1 = (int)br.Read(6);
                    g3 |= (int)br.Read(4);
                    b1 = (int)br.Read(6);
                    b2 |= (int)br.Read(4);
                    r2 = (int)br.Read(6);
                    r3 = (int)br.Read(6);
                    partition = (int)br.Read(5);
                    epBits = 6; transformed = false;
                    break;

                case 10: // 5-bit mode 00011, 1-subset, 10-bit ep, untransformed
                    br.Read(5);
                    r0 = (int)br.Read(10);
                    g0 = (int)br.Read(10);
                    b0 = (int)br.Read(10);
                    r1 = (int)br.Read(10);
                    g1 = (int)br.Read(10);
                    b1 = (int)br.Read(10);
                    epBits = 10; transformed = false;
                    break;

                case 11: // 5-bit mode 00111, 1-subset, 11-bit ep, delta (9,9,9)
                    br.Read(5);
                    r0 = (int)br.Read(10);
                    g0 = (int)br.Read(10);
                    b0 = (int)br.Read(10);
                    r1 = (int)br.Read(9);
                    r0 |= (int)br.Read(1) << 10;
                    g1 = (int)br.Read(9);
                    g0 |= (int)br.Read(1) << 10;
                    b1 = (int)br.Read(9);
                    b0 |= (int)br.Read(1) << 10;
                    epBits = 11; dR = 9; dG = 9; dB = 9; transformed = true;
                    break;

                case 12: // 5-bit mode 01011, 1-subset, 12-bit ep, delta (8,8,8)
                    br.Read(5);
                    r0 = (int)br.Read(10);
                    g0 = (int)br.Read(10);
                    b0 = (int)br.Read(10);
                    r1 = (int)br.Read(8);
                    r0 |= (int)ReverseBits(br.Read(2), 2) << 10;
                    g1 = (int)br.Read(8);
                    g0 |= (int)ReverseBits(br.Read(2), 2) << 10;
                    b1 = (int)br.Read(8);
                    b0 |= (int)ReverseBits(br.Read(2), 2) << 10;
                    epBits = 12; dR = 8; dG = 8; dB = 8; transformed = true;
                    break;

                default: // case 13: 5-bit mode 01111, 1-subset, 16-bit ep, delta (4,4,4)
                    br.Read(5);
                    r0 = (int)br.Read(10);
                    g0 = (int)br.Read(10);
                    b0 = (int)br.Read(10);
                    r1 = (int)br.Read(4);
                    r0 |= (int)ReverseBits(br.Read(6), 6) << 10;
                    g1 = (int)br.Read(4);
                    g0 |= (int)ReverseBits(br.Read(6), 6) << 10;
                    b1 = (int)br.Read(4);
                    b0 |= (int)ReverseBits(br.Read(6), 6) << 10;
                    epBits = 16; dR = 4; dG = 4; dB = 4; transformed = true;
                    break;
            }

            int mask = (1 << epBits) - 1;
            if (transformed)
            {
                r1 = (r0 + SignExtend(r1, dR)) & mask;
                g1 = (g0 + SignExtend(g1, dG)) & mask;
                b1 = (b0 + SignExtend(b1, dB)) & mask;
                if (twoSubsets)
                {
                    r2 = (r0 + SignExtend(r2, dR)) & mask;
                    g2 = (g0 + SignExtend(g2, dG)) & mask;
                    b2 = (b0 + SignExtend(b2, dB)) & mask;
                    r3 = (r0 + SignExtend(r3, dR)) & mask;
                    g3 = (g0 + SignExtend(g3, dG)) & mask;
                    b3 = (b0 + SignExtend(b3, dB)) & mask;
                }
            }

            r0 = UnquantizeUF16(r0, epBits);
            g0 = UnquantizeUF16(g0, epBits);
            b0 = UnquantizeUF16(b0, epBits);
            r1 = UnquantizeUF16(r1, epBits);
            g1 = UnquantizeUF16(g1, epBits);
            b1 = UnquantizeUF16(b1, epBits);
            if (twoSubsets)
            {
                r2 = UnquantizeUF16(r2, epBits);
                g2 = UnquantizeUF16(g2, epBits);
                b2 = UnquantizeUF16(b2, epBits);
                r3 = UnquantizeUF16(r3, epBits);
                g3 = UnquantizeUF16(g3, epBits);
                b3 = UnquantizeUF16(b3, epBits);

                int anchor1 = AnchorIndex2[partition];
                for (int i = 0; i < 16; i++)
                {
                    int subset = PartitionTable2[partition, i];
                    int idxBits = (i == 0 || i == anchor1) ? 2 : 3;
                    int idx = (int)br.Read(idxBits);
                    int w = Weights3[idx];
                    int invW = 64 - w;

                    int er0 = subset == 0 ? r0 : r2;
                    int eg0 = subset == 0 ? g0 : g2;
                    int eb0 = subset == 0 ? b0 : b2;
                    int er1 = subset == 0 ? r1 : r3;
                    int eg1 = subset == 0 ? g1 : g3;
                    int eb1 = subset == 0 ? b1 : b3;

                    int o = i * 3;
                    rgbOut[o] = FinishUnquantizeUF16((er0 * invW + er1 * w + 32) >> 6);
                    rgbOut[o + 1] = FinishUnquantizeUF16((eg0 * invW + eg1 * w + 32) >> 6);
                    rgbOut[o + 2] = FinishUnquantizeUF16((eb0 * invW + eb1 * w + 32) >> 6);
                }
            }
            else
            {
                for (int i = 0; i < 16; i++)
                {
                    int idxBits = i == 0 ? 3 : 4;
                    int idx = (int)br.Read(idxBits);
                    int w = Weights4[idx];
                    int invW = 64 - w;

                    int o = i * 3;
                    rgbOut[o] = FinishUnquantizeUF16((r0 * invW + r1 * w + 32) >> 6);
                    rgbOut[o + 1] = FinishUnquantizeUF16((g0 * invW + g1 * w + 32) >> 6);
                    rgbOut[o + 2] = FinishUnquantizeUF16((b0 * invW + b1 * w + 32) >> 6);
                }
            }
        }
    }
}

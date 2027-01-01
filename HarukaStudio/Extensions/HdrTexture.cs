using System;
using System.Buffers;
using System.IO;
using System.Text;

namespace HarukaStudio
{
    /// <summary>
    /// Exports HDR Texture2D formats (BC6H, RHalf, RGHalf, RGBAHalf, RFloat, RGFloat, RGBAFloat, RGB9e5Float)
    /// to standard Radiance RGBE (.hdr) files.
    /// </summary>
    public static class HdrTexture
    {
        private static int BytesPerPixel(TextureFormat format) => format switch
        {
            TextureFormat.RHalf => 2,
            TextureFormat.RGHalf or TextureFormat.RFloat or TextureFormat.RGB9e5Float => 4,
            TextureFormat.RGBAHalf or TextureFormat.RGFloat => 8,
            TextureFormat.RGBAFloat => 16,
            _ => 0
        };

        public static bool IsHdrFormat(TextureFormat format) => format == TextureFormat.BC6H || BytesPerPixel(format) != 0;

        public static bool TryWriteHdr(Texture2D texture, string path)
        {
            if (texture == null || !IsHdrFormat(texture.m_TextureFormat))
                return false;

            int width = texture.m_Width;
            int height = texture.m_Height;
            if (width <= 0 || height <= 0 || texture.image_data == null)
                return false;

            long pixelCountLong = (long)width * height;
            if (pixelCountLong > Array.MaxLength / 3 || width > Array.MaxLength / 4)
                return false;
            int pixelCount = (int)pixelCountLong;

            // Reject a truncated first mip before loading the resource or renting a full RGB image.
            long baseBytes = texture.m_TextureFormat == TextureFormat.BC6H
                ? Bc6hDecoder.RequiredBytes(width, height)
                : pixelCountLong * BytesPerPixel(texture.m_TextureFormat);
            if (texture.image_data.Size < baseBytes)
                return false;

            var raw = texture.image_data.GetData();
            float[] rgb = ArrayPool<float>.Shared.Rent(pixelCount * 3);
            try
            {
                if (!DecodeToLinearRgb(texture.m_TextureFormat, raw, width, height, rgb.AsSpan(0, pixelCount * 3)))
                    return false;

                AtomicFile.Write(path, stream => WriteRadianceRgbe(rgb.AsSpan(0, pixelCount * 3), width, height, stream));
                return true;
            }
            finally
            {
                ArrayPool<float>.Shared.Return(rgb);
            }
        }

        private static bool DecodeToLinearRgb(TextureFormat format, byte[] raw, int width, int height, Span<float> rgbOut)
        {
            int pixels = width * height;
            switch (format)
            {
                case TextureFormat.BC6H:
                    return Bc6hDecoder.DecodeToRgbFloat(raw, width, height, rgbOut);

                case TextureFormat.RHalf:
                    for (int i = 0; i < pixels; i++)
                    {
                        float r = Half.ToHalf(raw, i * 2);
                        rgbOut[i * 3] = r;
                        rgbOut[i * 3 + 1] = 0f;
                        rgbOut[i * 3 + 2] = 0f;
                    }
                    return true;

                case TextureFormat.RGHalf:
                    for (int i = 0; i < pixels; i++)
                    {
                        rgbOut[i * 3] = Half.ToHalf(raw, i * 4);
                        rgbOut[i * 3 + 1] = Half.ToHalf(raw, i * 4 + 2);
                        rgbOut[i * 3 + 2] = 0f;
                    }
                    return true;

                case TextureFormat.RGBAHalf:
                    for (int i = 0; i < pixels; i++)
                    {
                        rgbOut[i * 3] = Half.ToHalf(raw, i * 8);
                        rgbOut[i * 3 + 1] = Half.ToHalf(raw, i * 8 + 2);
                        rgbOut[i * 3 + 2] = Half.ToHalf(raw, i * 8 + 4);
                    }
                    return true;

                case TextureFormat.RFloat:
                    for (int i = 0; i < pixels; i++)
                    {
                        rgbOut[i * 3] = BitConverter.ToSingle(raw, i * 4);
                        rgbOut[i * 3 + 1] = 0f;
                        rgbOut[i * 3 + 2] = 0f;
                    }
                    return true;

                case TextureFormat.RGFloat:
                    for (int i = 0; i < pixels; i++)
                    {
                        rgbOut[i * 3] = BitConverter.ToSingle(raw, i * 8);
                        rgbOut[i * 3 + 1] = BitConverter.ToSingle(raw, i * 8 + 4);
                        rgbOut[i * 3 + 2] = 0f;
                    }
                    return true;

                case TextureFormat.RGBAFloat:
                    for (int i = 0; i < pixels; i++)
                    {
                        rgbOut[i * 3] = BitConverter.ToSingle(raw, i * 16);
                        rgbOut[i * 3 + 1] = BitConverter.ToSingle(raw, i * 16 + 4);
                        rgbOut[i * 3 + 2] = BitConverter.ToSingle(raw, i * 16 + 8);
                    }
                    return true;

                case TextureFormat.RGB9e5Float:
                    for (int i = 0; i < pixels; i++)
                    {
                        uint n = BitConverter.ToUInt32(raw, i * 4);
                        int exp = (int)((n >> 27) & 0x1Fu);
                        float scale = MathF.ScaleB(1f, exp - 24);
                        rgbOut[i * 3] = (n & 0x1FFu) * scale;
                        rgbOut[i * 3 + 1] = ((n >> 9) & 0x1FFu) * scale;
                        rgbOut[i * 3 + 2] = ((n >> 18) & 0x1FFu) * scale;
                    }
                    return true;

                default:
                    return false;
            }
        }

        private static void WriteRadianceRgbe(ReadOnlySpan<float> rgb, int width, int height, Stream file)
        {
            var row = new byte[width * 4];
            var header = $"#?RADIANCE\nPRIMARIES=0 0 0 0 0 0 0 0\nFORMAT=32-bit_rle_rgbe\n\n-Y {height} +X {width}\n";
            file.Write(Encoding.ASCII.GetBytes(header));

            // Exponent byte zero is reserved for black. Byte 1 represents
            // normalized values starting at 128 * 2^(-127 - 8) = 2^-128.
            float minNormalized = MathF.ScaleB(1f, -128);
            for (int y = height - 1; y >= 0; y--)
            {
                int src = y * width * 3;
                for (int dst = 0; dst < row.Length; dst += 4, src += 3)
                {
                    float r = SanitizeChannel(rgb[src]);
                    float g = SanitizeChannel(rgb[src + 1]);
                    float b = SanitizeChannel(rgb[src + 2]);
                    float max = MathF.Max(r, MathF.Max(g, b));
                    if (max < minNormalized)
                    {
                        row.AsSpan(dst, 4).Clear();
                        continue;
                    }

                    // RGBE decodes a channel as mantissa * 2^(exponent - 8).
                    // Scale by that exact power of two using the exponent the file can store.
                    int exponent = Math.Min(MathF.ILogB(max) + 1, 127);
                    // The multiplier can be as large as 2^135 for the darkest pixels.
                    double scale = Math.ScaleB(1d, 8 - exponent);
                    row[dst] = ClampToByte(r * scale);
                    row[dst + 1] = ClampToByte(g * scale);
                    row[dst + 2] = ClampToByte(b * scale);
                    row[dst + 3] = (byte)(exponent + 128);
                }
                file.Write(row);
            }
        }

        private static float SanitizeChannel(float v) => float.IsFinite(v) && v > 0f ? v : 0f;

        private static byte ClampToByte(double v)
        {
            if (v <= 0f) return 0;
            if (v >= 255f) return 255;
            return (byte)v;
        }
    }
}

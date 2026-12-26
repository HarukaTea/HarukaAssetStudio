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
        public static bool IsHdrFormat(TextureFormat format) => format is
            TextureFormat.BC6H or
            TextureFormat.RHalf or
            TextureFormat.RGHalf or
            TextureFormat.RGBAHalf or
            TextureFormat.RFloat or
            TextureFormat.RGFloat or
            TextureFormat.RGBAFloat or
            TextureFormat.RGB9e5Float;

        public static bool TryWriteHdr(Texture2D texture, string path)
        {
            if (texture == null || !IsHdrFormat(texture.m_TextureFormat))
                return false;

            int width = texture.m_Width;
            int height = texture.m_Height;
            if (width <= 0 || height <= 0 || texture.image_data == null || texture.image_data.Size <= 0)
                return false;

            long pixelCountLong = (long)width * height;
            if (pixelCountLong > int.MaxValue / 3)
                return false;
            int pixelCount = (int)pixelCountLong;

            var raw = texture.image_data.GetData();
            if (raw == null || raw.Length == 0)
                return false;

            float[] rgb = ArrayPool<float>.Shared.Rent(pixelCount * 3);
            try
            {
                if (!DecodeToLinearRgb(texture.m_TextureFormat, raw, width, height, rgb.AsSpan(0, pixelCount * 3)))
                    return false;

                WriteRadianceRgbe(rgb.AsSpan(0, pixelCount * 3), width, height, path);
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
                    if (raw.Length < (long)pixels * 2) return false;
                    for (int i = 0; i < pixels; i++)
                    {
                        float r = Half.ToHalf(raw, i * 2);
                        rgbOut[i * 3] = r;
                        rgbOut[i * 3 + 1] = 0f;
                        rgbOut[i * 3 + 2] = 0f;
                    }
                    return true;

                case TextureFormat.RGHalf:
                    if (raw.Length < (long)pixels * 4) return false;
                    for (int i = 0; i < pixels; i++)
                    {
                        rgbOut[i * 3] = Half.ToHalf(raw, i * 4);
                        rgbOut[i * 3 + 1] = Half.ToHalf(raw, i * 4 + 2);
                        rgbOut[i * 3 + 2] = 0f;
                    }
                    return true;

                case TextureFormat.RGBAHalf:
                    if (raw.Length < (long)pixels * 8) return false;
                    for (int i = 0; i < pixels; i++)
                    {
                        rgbOut[i * 3] = Half.ToHalf(raw, i * 8);
                        rgbOut[i * 3 + 1] = Half.ToHalf(raw, i * 8 + 2);
                        rgbOut[i * 3 + 2] = Half.ToHalf(raw, i * 8 + 4);
                    }
                    return true;

                case TextureFormat.RFloat:
                    if (raw.Length < (long)pixels * 4) return false;
                    for (int i = 0; i < pixels; i++)
                    {
                        rgbOut[i * 3] = BitConverter.ToSingle(raw, i * 4);
                        rgbOut[i * 3 + 1] = 0f;
                        rgbOut[i * 3 + 2] = 0f;
                    }
                    return true;

                case TextureFormat.RGFloat:
                    if (raw.Length < (long)pixels * 8) return false;
                    for (int i = 0; i < pixels; i++)
                    {
                        rgbOut[i * 3] = BitConverter.ToSingle(raw, i * 8);
                        rgbOut[i * 3 + 1] = BitConverter.ToSingle(raw, i * 8 + 4);
                        rgbOut[i * 3 + 2] = 0f;
                    }
                    return true;

                case TextureFormat.RGBAFloat:
                    if (raw.Length < (long)pixels * 16) return false;
                    for (int i = 0; i < pixels; i++)
                    {
                        rgbOut[i * 3] = BitConverter.ToSingle(raw, i * 16);
                        rgbOut[i * 3 + 1] = BitConverter.ToSingle(raw, i * 16 + 4);
                        rgbOut[i * 3 + 2] = BitConverter.ToSingle(raw, i * 16 + 8);
                    }
                    return true;

                case TextureFormat.RGB9e5Float:
                    if (raw.Length < (long)pixels * 4) return false;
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

        private static void WriteRadianceRgbe(ReadOnlySpan<float> rgb, int width, int height, string path)
        {
            var row = new byte[width * 4];
            var header = $"#?RADIANCE\nPRIMARIES=0 0 0 0 0 0 0 0\nFORMAT=32-bit_rle_rgbe\n\n-Y {height} +X {width}\n";
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            file.Write(Encoding.ASCII.GetBytes(header));

            for (int y = height - 1; y >= 0; y--)
            {
                int src = y * width * 3;
                for (int dst = 0; dst < row.Length; dst += 4, src += 3)
                {
                    float r = SanitizeChannel(rgb[src]);
                    float g = SanitizeChannel(rgb[src + 1]);
                    float b = SanitizeChannel(rgb[src + 2]);
                    float max = MathF.Max(r, MathF.Max(g, b));
                    if (max < 1e-32f)
                    {
                        row.AsSpan(dst, 4).Clear();
                        continue;
                    }

                    float scale = (float)Double.Frexp(max, out int exponent);
                    int biasedExp = exponent + 128;
                    if (biasedExp <= 0)
                    {
                        row.AsSpan(dst, 4).Clear();
                        continue;
                    }
                    if (biasedExp > 255)
                        biasedExp = 255;

                    scale *= 256.0f / max;
                    row[dst] = ClampToByte(r * scale);
                    row[dst + 1] = ClampToByte(g * scale);
                    row[dst + 2] = ClampToByte(b * scale);
                    row[dst + 3] = (byte)biasedExp;
                }
                file.Write(row);
            }
        }

        private static float SanitizeChannel(float v) => float.IsFinite(v) && v > 0f ? v : 0f;

        private static byte ClampToByte(float v)
        {
            if (v <= 0f) return 0;
            if (v >= 255f) return 255;
            return (byte)v;
        }
    }
}

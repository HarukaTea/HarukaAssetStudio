using SkiaSharp;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;

namespace HarukaStudio
{
    public static class SpriteHelper
    {
        public static SKBitmap GetImage(this Sprite m_Sprite)
        {
            if (m_Sprite.m_SpriteAtlas != null && m_Sprite.m_SpriteAtlas.TryGet(out var m_SpriteAtlas))
            {
                if (m_SpriteAtlas.m_RenderDataMap.TryGetValue(m_Sprite.m_RenderDataKey, out var spriteAtlasData) && spriteAtlasData.texture.TryGet(out var m_Texture2D))
                {
                    return CutImage(m_Sprite, m_Texture2D, spriteAtlasData.alphaTexture, spriteAtlasData.textureRect, spriteAtlasData.textureRectOffset, spriteAtlasData.downscaleMultiplier, spriteAtlasData.settingsRaw);
                }
            }
            if (m_Sprite.m_RD.texture.TryGet(out var texture))
            {
                return CutImage(m_Sprite, texture, m_Sprite.m_RD.alphaTexture, m_Sprite.m_RD.textureRect, m_Sprite.m_RD.textureRectOffset, m_Sprite.m_RD.downscaleMultiplier, m_Sprite.m_RD.settingsRaw);
            }
            return null;
        }

        private static SKBitmap CutImage(Sprite m_Sprite, Texture2D m_Texture2D, PPtr<Texture2D> alphaTexture, Rectf textureRect, Vector2 textureRectOffset, float downscaleMultiplier, SpriteSettings settingsRaw)
        {
            var originalImage = m_Texture2D.ConvertToImage(false);
            if (originalImage != null)
            {
                try
                {
                    ApplySplitAlpha(originalImage, alphaTexture);
                    if (downscaleMultiplier > 0f && downscaleMultiplier != 1f)
                    {
                        var width = (int)(m_Texture2D.m_Width / downscaleMultiplier);
                        var height = (int)(m_Texture2D.m_Height / downscaleMultiplier);
                        var resizedImage = originalImage.Resize(width, height);
                        originalImage.Dispose();
                        originalImage = resizedImage;
                    }
                    var rectX = (int)Math.Floor(textureRect.x);
                    var rectY = (int)Math.Floor(textureRect.y);
                    var rectRight = (int)Math.Ceiling(textureRect.x + textureRect.width);
                    var rectBottom = (int)Math.Ceiling(textureRect.y + textureRect.height);
                    rectRight = Math.Min(rectRight, originalImage.Width);
                    rectBottom = Math.Min(rectBottom, originalImage.Height);
                    var rect = new SKRectI(rectX, rectY, rectRight, rectBottom);
                    var spriteImage = originalImage.Crop(rect);
                    if (settingsRaw.packed == 1)
                    {
                        //RotateAndFlip
                        switch (settingsRaw.packingRotation)
                        {
                            case SpritePackingRotation.FlipHorizontal:
                                spriteImage = ReplaceImage(spriteImage, spriteImage.FlipHorizontal());
                                break;
                            case SpritePackingRotation.FlipVertical:
                                spriteImage = ReplaceImage(spriteImage, spriteImage.FlipVertical());
                                break;
                            case SpritePackingRotation.Rotate180:
                                spriteImage = ReplaceImage(spriteImage, spriteImage.Rotate180());
                                break;
                            case SpritePackingRotation.Rotate90:
                                spriteImage = ReplaceImage(spriteImage, spriteImage.Rotate270());
                                break;
                        }
                    }

                    //Tight
                    if (settingsRaw.packingMode == SpritePackingMode.Tight)
                    {
                        try
                        {
                            var triangles = GetTriangles(m_Sprite);
                            if (triangles.Length > 0)
                            {
                                using var path = BuildSpritePath(m_Sprite, textureRectOffset, triangles);
                                ApplyTightMask(spriteImage, path);
                            }
                        }
                        catch (Exception e)
                        {
                            Logger.Warning($"{m_Sprite.m_Name} Unable to render the packed sprite correctly.\n{e}");
                        }
                    }

                    spriteImage = ReplaceImage(spriteImage, spriteImage.FlipVertical());
                    return spriteImage;
                }
                finally
                {
                    originalImage.Dispose();
                }
            }

            return null;
        }

        private static void ApplySplitAlpha(SKBitmap color, PPtr<Texture2D> alphaTexture)
        {
            if (alphaTexture == null || alphaTexture.IsNull || !alphaTexture.TryGet(out var texture))
                return;

            try
            {
                using var mask = texture.ConvertToImage(false);
                if (mask == null) return;
                using var resized = mask.Width == color.Width && mask.Height == color.Height
                    ? null : mask.Resize(color.Width, color.Height);

                // Unity split-alpha textures store opacity in red. Alpha8 decodes directly to A.
                var channel = texture.m_TextureFormat == TextureFormat.Alpha8 ? 3 : 2;
                var alpha = (resized ?? mask).GetPixelSpan();
                var pixels = color.GetPixelSpan();
                for (int i = 0; i < pixels.Length; i += 4)
                    pixels[i + 3] = alpha[i + channel];
                color.NotifyPixelsChanged();
            }
            catch (IOException e)
            {
                Logger.Warning($"Unable to read sprite alpha texture {texture.m_Name}: {e.Message}");
            }
        }

        private static SKBitmap ReplaceImage(SKBitmap oldImage, SKBitmap newImage)
        {
            oldImage.Dispose();
            return newImage;
        }

        private static SKPath BuildSpritePath(Sprite m_Sprite, Vector2 textureRectOffset, Vector2[][] triangles)
        {
            var scale = m_Sprite.m_PixelsToUnits;
            var offsetX = m_Sprite.m_Rect.width * m_Sprite.m_Pivot.X - textureRectOffset.X;
            var offsetY = m_Sprite.m_Rect.height * m_Sprite.m_Pivot.Y - textureRectOffset.Y;
            using var path = new SKPathBuilder
            {
                FillType = SKPathFillType.Winding
            };

            foreach (var triangle in triangles)
            {
                if (triangle.Length == 0)
                {
                    continue;
                }

                path.MoveTo(triangle[0].X * scale + offsetX, triangle[0].Y * scale + offsetY);
                for (int i = 1; i < triangle.Length; i++)
                {
                    path.LineTo(triangle[i].X * scale + offsetX, triangle[i].Y * scale + offsetY);
                }
                path.Close();
            }

            return path.Detach();
        }

        private static void ApplyTightMask(SKBitmap spriteImage, SKPath path)
        {
            using (var mask = new SKBitmap(new SKImageInfo(spriteImage.Width, spriteImage.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul)))
            using (var canvas = new SKCanvas(mask))
            using (var paint = new SKPaint
            {
                Color = SKColors.White,
                IsAntialias = false,
                Style = SKPaintStyle.Fill
            })
            {
                canvas.Clear(SKColors.Transparent);
                canvas.DrawPath(path, paint);

                var spriteBytes = spriteImage.ConvertToBytes();
                var maskBytes = mask.ConvertToBytes();
                var pixelCount = spriteImage.Width * spriteImage.Height;
                for (int i = 0; i < pixelCount; i++)
                {
                    if (maskBytes[(i * 4) + 3] == 0)
                    {
                        var offset = i * 4;
                        spriteBytes[offset] = 0;
                        spriteBytes[offset + 1] = 0;
                        spriteBytes[offset + 2] = 0;
                        spriteBytes[offset + 3] = 0;
                    }
                }

                ImageExtensions.CopyBgraToBitmap(spriteBytes, spriteImage);
            }
        }

        private static Vector2[][] GetTriangles(Sprite sprite)
        {
            var m_RD = sprite.m_RD;
            if (m_RD.vertices != null) //5.6 down
            {
                var vertices = m_RD.vertices.Select(x => (Vector2)x.pos).ToArray();
                var triangleCount = m_RD.indices.Length / 3;
                var triangles = new Vector2[triangleCount][];
                for (int i = 0; i < triangleCount; i++)
                {
                    var first = m_RD.indices[i * 3];
                    var second = m_RD.indices[i * 3 + 1];
                    var third = m_RD.indices[i * 3 + 2];
                    var triangle = new[] { vertices[first], vertices[second], vertices[third] };
                    triangles[i] = triangle;
                }
                return triangles;
            }
            else //5.6 and up
            {
                var data = m_RD.m_VertexData;
                if (m_RD.m_SubMeshes.Count == 0 || data.m_Channels.Count == 0) return [];
                var channel = data.m_Channels[0]; // kShaderChannelVertex
                if (channel.dimension < 2) return [];
                var stream = data.m_Streams[channel.stream];
                var format = MeshHelper.ToVertexFormat(channel.format, sprite.version);
                if (format is not (MeshHelper.VertexFormat.Float or MeshHelper.VertexFormat.Float16))
                    throw new InvalidDataException($"Unsupported sprite position format {format}.");

                var triangles = new List<Vector2[]>();
                using var vertices = new EndianBinaryReader(new MemoryStream(data.m_DataSize), sprite.reader.Endian);
                using var indices = new EndianBinaryReader(new MemoryStream(m_RD.m_IndexBuffer), sprite.reader.Endian);
                float Coordinate() => format == MeshHelper.VertexFormat.Float
                    ? vertices.ReadSingle() : (float)BitConverter.UInt16BitsToHalf(vertices.ReadUInt16());

                foreach (var part in m_RD.m_SubMeshes)
                {
                    if (part.indexCount % 3 != 0 || part.firstByte + (long)part.indexCount * sizeof(ushort) > indices.Length)
                        throw new InvalidDataException("Incomplete sprite triangle indices.");
                    indices.Position = part.firstByte;
                    Vector2 ReadPosition()
                    {
                        long index = (long)part.baseVertex + indices.ReadUInt16();
                        if (index < part.firstVertex || index - part.firstVertex >= part.vertexCount || index >= data.m_VertexCount)
                            throw new InvalidDataException($"Sprite vertex {index} lies outside its submesh.");
                        // Only XY is needed. The stream may contain padding, other channels or a Z component.
                        vertices.Position = checked(stream.offset + index * stream.stride + channel.offset);
                        return new Vector2(Coordinate(), Coordinate());
                    }
                    for (uint i = 0; i < part.indexCount; i += 3)
                        triangles.Add([ReadPosition(), ReadPosition(), ReadPosition()]);
                }
                return triangles.ToArray();
            }
        }
    }
}

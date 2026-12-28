using System.ComponentModel;
using System.IO;
using System.Text;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using SkiaSharp;
using Settings = HarukaStudio.Desktop.Properties.Settings;

namespace HarukaStudio.Desktop;

internal sealed partial class Workspace
{
    private const int McpMaxHexBytes = 16 * 1024;
    private const long McpMaxRawReadBytes = 4L * 1024 * 1024;

    [McpServerTool(Name = "get_asset_detail", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Read full inspector metadata and type-specific summary (texture dimensions/format, audio duration/channels, mesh vertex/triangle counts, GameObject components, etc.) for one asset.")]
    private Task<DesktopAssetDetail> GetAssetDetail(string assetId, CancellationToken token) => OnDesktop(() =>
    {
        int index = ResolveRow(assetId);
        var item = visibleAssets[index];
        var file = item.SourceFile;
        var details = new Dictionary<string, object>();

        switch (item.Asset)
        {
            case Texture2D texture:
                var texSettings = texture.m_TextureSettings;
                details["width"] = texture.m_Width;
                details["height"] = texture.m_Height;
                details["textureFormat"] = texture.m_TextureFormat.ToString();
                details["mipCount"] = texture.m_MipCount;
                details["filterMode"] = texSettings.m_FilterMode switch { 0 => "Point", 1 => "Bilinear", 2 => "Trilinear", _ => texSettings.m_FilterMode.ToString() };
                details["wrapMode"] = texSettings.m_WrapMode switch { 0 => "Repeat", 1 => "Clamp", _ => texSettings.m_WrapMode.ToString() };
                details["aniso"] = texSettings.m_Aniso;
                details["mipBias"] = texSettings.m_MipBias;
                break;
            case Sprite sprite:
                details["rectX"] = sprite.m_Rect.x;
                details["rectY"] = sprite.m_Rect.y;
                details["rectWidth"] = sprite.m_Rect.width;
                details["rectHeight"] = sprite.m_Rect.height;
                if (sprite.m_RD?.texture != null && sprite.m_RD.texture.TryGet(out var spriteTex))
                {
                    details["textureName"] = spriteTex.Name;
                    details["texturePathId"] = spriteTex.m_PathID.ToString();
                }
                break;
            case AudioClip clip:
                details["lengthSeconds"] = clip.m_Length;
                details["frequency"] = clip.m_Frequency;
                details["channels"] = clip.m_Channels;
                details["compressionFormat"] = clip.m_CompressionFormat.ToString();
                details["audioDataSize"] = clip.m_Size;
                break;
            case Mesh mesh:
                details["vertexCount"] = mesh.m_VertexCount;
                details["triangleCount"] = (mesh.m_Indices?.Count ?? 0) / 3;
                details["subMeshCount"] = mesh.m_SubMeshes?.Count ?? 0;
                details["hasNormals"] = mesh.m_Normals is { Length: > 0 };
                details["hasColors"] = mesh.m_Colors is { Length: > 0 };
                details["hasUV0"] = mesh.m_UV0 is { Length: > 0 };
                break;
            case GameObject go:
                details["hasModel"] = go.HasModel();
                details["hasVfx"] = go.HasVfx();
                details["componentCount"] = go.m_Components?.Count ?? 0;
                details["components"] = DescribeComponents(go);
                break;
            case ParticleSystem ps:
                details["duration"] = ps.lengthInSec;
                details["simulationSpeed"] = ps.simulationSpeed;
                details["looping"] = ps.looping;
                details["prewarm"] = ps.prewarm;
                details["maxParticles"] = ps.maxNumParticles;
                details["worldSpace"] = ps.moveWithTransform == 1;
                details["emissionEnabled"] = ps.emissionEnabled;
                details["burstCount"] = ps.bursts?.Count ?? 0;
                details["shapeEnabled"] = ps.shapeEnabled;
                details["shapeType"] = ps.shapeType;
                details["uvEnabled"] = ps.uvEnabled;
                details["noiseEnabled"] = ps.noiseEnabled;
                break;
            case ParticleSystemRenderer psr:
                details["renderMode"] = psr.renderMode;
                details["sortMode"] = psr.sortMode;
                details["renderAlignment"] = psr.renderAlignment;
                details["materialCount"] = psr.m_Materials?.Count ?? 0;
                details["meshCount"] = psr.meshes?.Count(m => m != null && !m.IsNull) ?? 0;
                break;
            case TrailRenderer tr:
                details["time"] = tr.time;
                details["widthMultiplier"] = tr.widthMultiplier;
                details["minVertexDistance"] = tr.minVertexDistance;
                details["autodestruct"] = tr.autodestruct;
                details["useOffset"] = tr.useOffset;
                details["materialCount"] = tr.m_Materials?.Count ?? 0;
                break;
            case LineRenderer lr:
                details["positionCount"] = lr.positions?.Count ?? 0;
                details["widthMultiplier"] = lr.widthMultiplier;
                details["useWorldSpace"] = lr.useWorldSpace;
                details["loop"] = lr.loop;
                details["materialCount"] = lr.m_Materials?.Count ?? 0;
                break;
            case Animator animator:
                if (animator.m_GameObject.TryGet(out var animGo))
                {
                    details["gameObjectName"] = animGo.m_Name;
                    details["gameObjectPathId"] = animGo.m_PathID.ToString();
                    details["hasModel"] = animGo.HasModel();
                }
                break;
            case Material material:
                if (material.m_Shader.TryGet(out var matShader))
                {
                    details["shaderName"] = matShader.m_ParsedForm?.m_Name ?? matShader.Name;
                    details["shaderPathId"] = matShader.m_PathID.ToString();
                }
                break;
            case TextAsset textAsset:
                details["scriptBytes"] = textAsset.m_Script?.Length ?? 0;
                break;
            case Shader shader:
                details["shaderName"] = shader.m_ParsedForm?.m_Name ?? shader.Name;
                details["byteSize"] = shader.byteSize;
                break;
            case Font font:
                details["fontDataBytes"] = font.m_FontData?.Length ?? 0;
                break;
            case VideoClip video:
                details["originalPath"] = video.m_OriginalPath ?? "";
                details["externalSize"] = video.m_ExternalResources?.m_Size ?? 0;
                break;
            case MiHoYoBinData bin:
                details["rawBytes"] = bin.RawData?.Length ?? 0;
                details["encrypted"] = MiHoYoBinData.Encrypted;
                details["configuredXorKey"] = MiHoYoBinData.Encrypted ? MiHoYoBinData.Key : 0;
                break;
        }

        string sceneNodeId = item.TreeNode != null ? FindSceneNodeId(item.TreeNode) : null;
        return new DesktopAssetDetail(
            DescribeRow(index),
            UiText.AssetTypeLabel(item.Type),
            item.Hash ?? "",
            item.RawSourcePath ?? file?.SourcePath ?? "",
            file?.fileName ?? "",
            file?.unityVersion ?? "",
            file?.m_TargetPlatform.ToString() ?? "",
            sceneNodeId,
            details);
    }, token, allowDialog: true);

    [McpServerTool(Name = "read_asset_content", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Read an asset's text, Shader, AnimationClip, MonoBehaviour/Material JSON, serialized dump, or hex preview without exporting to disk. Mode: auto (default), dump, json, raw_hex. Supports paging via offset and maxChars (100-100000).")]
    private Task<DesktopAssetContent> ReadAssetContent(string assetId, CancellationToken token,
        string mode = "auto", int offset = 0, int maxChars = 16000) => OnDesktop(() =>
    {
        if (offset < 0 || maxChars is < 100 or > 100000)
            throw new McpException("Use offset >= 0 and maxChars between 100 and 100000.");

        var normalized = (mode ?? "auto").Trim().ToLowerInvariant();
        if (normalized is not ("auto" or "dump" or "json" or "raw_hex"))
            throw new McpException("Invalid mode. Use: auto, dump, json, raw_hex.");

        int index = ResolveRow(assetId);
        var item = visibleAssets[index];
        string resolvedFormat;
        string note = null;
        string fullText;

        if (normalized == "raw_hex")
        {
            resolvedFormat = "hex";
            byte[] raw = ReadRawBytesForPreview(item, out note);
            fullText = FormatHexDump(raw, McpMaxHexBytes, out bool hexTruncated);
            if (hexTruncated)
                note = string.IsNullOrEmpty(note) ? $"Hex preview capped at first {McpMaxHexBytes:N0} of {raw.Length:N0} bytes." : note;
        }
        else if (normalized == "dump")
        {
            resolvedFormat = "dump";
            fullText = SafeDumpAsset(item, out note);
        }
        else if (normalized == "json")
        {
            resolvedFormat = "json";
            fullText = SafeJsonAsset(item, out note);
        }
        else
        {
            (fullText, resolvedFormat, note) = ReadAutoAssetContent(item);
        }

        fullText ??= "";
        int totalLength = fullText.Length;
        int start = Math.Min(offset, totalLength);
        int length = Math.Min(maxChars, totalLength - start);
        string slice = length > 0 ? fullText.Substring(start, length) : "";
        bool truncated = start + length < totalLength;

        return new DesktopAssetContent(assetId, item.Text, item.TypeString, normalized, resolvedFormat,
            totalLength, start, length, truncated, note, slice);
    }, token, allowDialog: true);

    [McpServerTool(Name = "get_asset_preview_image", ReadOnly = true, OpenWorld = false)]
    [Description("Render a Texture2D or Sprite asset to a PNG image and return it directly as an image content block (with optional RGBA channel filter and maxSize resize 16-4096).")]
    private Task<CallToolResult> GetAssetPreviewImage(string assetId, CancellationToken token,
        string channels = "RGBA", int maxSize = 1024) => OnDesktop(() =>
    {
        if (maxSize is < 16 or > 4096)
            throw new McpException("Use maxSize between 16 and 4096.");

        int mask = ParseChannelMask(channels);
        int index = ResolveRow(assetId);
        var item = visibleAssets[index];
        SKBitmap source = item.Asset switch
        {
            Texture2D tex => tex.ConvertToImage(true),
            Sprite sprite => sprite.GetImage(),
            _ => throw new McpException($"Asset type '{item.TypeString}' is not an image. Only Texture2D and Sprite are supported.")
        };
        if (source == null)
            throw new McpException("Failed to decode image pixels for this asset.");

        using (source)
        {
            int origW = source.Width, origH = source.Height;
            SKBitmap masked = source;
            bool disposeMasked = false;
            try
            {
                if (mask != 15)
                {
                    var bgra = source.ConvertToBytes();
                    for (int i = 0; i < bgra.Length; i += 4)
                    {
                        byte hidden = mask == 8 ? byte.MaxValue : byte.MinValue;
                        if ((mask & 4) == 0) bgra[i] = hidden;
                        if ((mask & 2) == 0) bgra[i + 1] = hidden;
                        if ((mask & 1) == 0) bgra[i + 2] = hidden;
                        if ((mask & 8) == 0) bgra[i + 3] = 255;
                    }
                    masked = ImageExtensions.CreateBitmapFromBgra(bgra, origW, origH);
                    disposeMasked = true;
                }

                SKBitmap output = masked;
                bool disposeOutput = false;
                try
                {
                    if (origW > maxSize || origH > maxSize)
                    {
                        double scale = (double)maxSize / Math.Max(origW, origH);
                        int w = Math.Max(1, (int)Math.Round(origW * scale));
                        int h = Math.Max(1, (int)Math.Round(origH * scale));
                        output = masked.Resize(new SKImageInfo(w, h, masked.ColorType, masked.AlphaType),
                            new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear))
                            ?? throw new McpException("Failed to resize preview image.");
                        disposeOutput = true;
                    }

                    using var png = output.ConvertToStream(ImageFormat.Png);
                    var bytes = png.ToArray();
                    string extra = item.Asset is Texture2D t ? $", format={t.m_TextureFormat}" : "";
                    string summary = $"{item.Text} ({item.TypeString}): original={origW}x{origH}, returned={output.Width}x{output.Height}, channels={FormatChannelMask(mask)}{extra}, bytes={bytes.Length}";
                    return new CallToolResult
                    {
                        Content =
                        [
                            new TextContentBlock { Text = summary },
                            ImageContentBlock.FromBytes(bytes, "image/png")
                        ]
                    };
                }
                finally
                {
                    if (disposeOutput) output.Dispose();
                }
            }
            finally
            {
                if (disposeMasked) masked.Dispose();
            }
        }
    }, token, allowDialog: true);

    [McpServerTool(Name = "export_asset", Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Export a loaded asset by assetId into a new subdirectory under the MCP export folder (defaults to <app>/MCPExport). Does not change selection.")]
    private Task<DesktopExport> ExportDesktopAsset(string assetId, CancellationToken token, ExportType format = ExportType.Convert)
        => OnDesktop(async () =>
    {
        var item = visibleAssets[ResolveRow(assetId)];
        if (item.Text.TrimEnd(' ', '.').Length == 0) throw new McpException("Invalid export name.");
        var folder = CreateMcpExportBatchDirectory("haruka");
        int count = 0;
        await RunOperation(async () =>
        {
            // Never derive directories from container paths supplied by an asset.
            count = await Studio.ExportAssets(folder, [item], format, false, AssetGroupOption.None);
        });
        if (count == 0)
        {
            TryDeleteEmptyDirectory(folder);
            throw new McpException("Export cancelled or failed. Check the desktop status and export format.");
        }
        var files = CollectExportedFiles(folder, 500, out _);
        return new DesktopExport(folder, files);
    }, token).Unwrap();

    [McpServerTool(Name = "export_assets", Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Batch export assets into a new subdirectory under the MCP export folder (defaults to <app>/MCPExport). Scope: ids (with assetIds), selected, or filtered. Format: Convert, Raw, Dump, JSON, or XML (asset list XML). MaxItems 1-1000.")]
    private Task<DesktopBatchExport> ExportDesktopAssets(CancellationToken token, string[] assetIds = null,
        string scope = "ids", string format = "Convert", int maxItems = 200) => OnDesktop(async () =>
    {
        if (maxItems is < 1 or > 1000)
            throw new McpException("Use maxItems between 1 and 1000.");

        var normalizedScope = (scope ?? "ids").Trim().ToLowerInvariant();
        if (normalizedScope is not ("ids" or "selected" or "filtered"))
            throw new McpException("Invalid scope. Use: ids, selected, filtered.");

        var normalizedFormat = (format ?? "Convert").Trim();
        bool exportXml = normalizedFormat.Equals("XML", StringComparison.OrdinalIgnoreCase);
        ExportType exportType = ExportType.Convert;
        if (!exportXml && !Enum.TryParse(normalizedFormat, true, out exportType))
            throw new McpException("Invalid format. Use: Convert, Raw, Dump, JSON, XML.");

        List<AssetItem> targets;
        if (normalizedScope == "ids")
        {
            if (assetIds == null || assetIds.Length == 0)
                throw new McpException("Provide at least one assetId when scope='ids'.");
            if (assetIds.Length > maxItems)
                throw new McpException($"Too many assetIds ({assetIds.Length}); increase maxItems up to 1000 or split into batches.");
            var unique = new HashSet<int>();
            targets = [];
            foreach (var id in assetIds)
            {
                int idx = ResolveRow(id);
                if (unique.Add(idx)) targets.Add(visibleAssets[idx]);
            }
        }
        else if (normalizedScope == "selected")
        {
            targets = Selection();
            if (targets.Count == 0) throw new McpException("No assets are currently selected.");
            if (targets.Count > maxItems)
                throw new McpException($"Selected asset count ({targets.Count}) exceeds maxItems ({maxItems}).");
        }
        else
        {
            if (visibleAssets.Count == 0) throw new McpException("Current filtered asset list is empty.");
            if (visibleAssets.Count > maxItems)
                throw new McpException($"Filtered asset count ({visibleAssets.Count}) exceeds maxItems ({maxItems}). Narrow the filter or raise maxItems up to 1000.");
            targets = [.. visibleAssets];
        }

        if (!exportXml && targets.Any(item => item.Text.TrimEnd(' ', '.').Length == 0))
            throw new McpException("One or more assets have an invalid empty export name.");

        var folder = CreateMcpExportBatchDirectory("haruka-batch");
        int exported = 0;
        await RunOperation(async () =>
        {
            if (exportXml)
            {
                await Studio.ExportAssetsList(folder, targets, ExportListType.XML);
                exported = targets.Count;
            }
            else
            {
                exported = await Studio.ExportAssets(folder, targets, exportType, false, AssetGroupOption.None);
            }
        });

        var files = CollectExportedFiles(folder, 500, out int totalFiles);
        if (totalFiles == 0)
        {
            TryDeleteEmptyDirectory(folder);
            throw new McpException("Batch export cancelled or produced no files.");
        }
        return new DesktopBatchExport(folder, targets.Count, exported, totalFiles, files);
    }, token).Unwrap();

    private static (string Content, string Format, string Note) ReadAutoAssetContent(AssetItem item)
    {
        switch (item.Asset)
        {
            case TextAsset textAsset:
                return (Encoding.UTF8.GetString(textAsset.m_Script ?? []).Replace("\0", ""), "text", null);
            case Shader shader:
                if (shader.byteSize > 0xFFFFFFF)
                    return ("", "shader", "Shader is too large to decompile for preview.");
                return (shader.ConvertForPreview() ?? shader.Dump() ?? "", "shader", null);
            case AnimationClip clip:
                var anim = clip.Convert();
                if (!string.IsNullOrEmpty(anim)) return (anim, "animation", null);
                return (SafeDumpAsset(item, out var animNote), "dump", animNote ?? "Legacy AnimationClip format could not be converted; returned serialized dump.");
            case MonoBehaviour behavior:
                return (SafeMonoBehaviourJson(behavior, out var mbNote), "json", mbNote);
            case MiHoYoBinData bin:
                if (bin.Dump() is string binJson) return (binJson, "json", null);
                return (Exporter.DumpBinData(bin), "bindata_json", null);
            case Material:
                return (SerializeAssetJson(item.Asset), "json", null);
            default:
                return (SafeDumpAsset(item, out var dumpNote), "dump", dumpNote);
        }
    }

    private static string SafeMonoBehaviourJson(MonoBehaviour behavior, out string note)
    {
        note = null;
        var data = behavior.ToType();
        if (data == null && Studio.assemblyLoader.Loaded)
        {
            var typeTree = behavior.ConvertToTypeTree(Studio.assemblyLoader);
            if (typeTree != null) data = behavior.ToType(typeTree);
        }
        if (data != null)
            return JsonConvert.SerializeObject(data, Formatting.Indented);
        note = "MonoBehaviour TypeTree is unavailable (no assembly folder loaded); returned raw object JSON.";
        return SerializeAssetJson(behavior);
    }

    private static string SafeDumpAsset(AssetItem item, out string note)
    {
        note = null;
        if (item.RawSourcePath != null && item.Asset is MiHoYoBinData rawBin)
            return Exporter.DumpBinData(rawBin);
        var text = item.Asset.Dump();
        if (text == null && item.Asset is MonoBehaviour behavior)
        {
            if (Studio.assemblyLoader.Loaded)
            {
                var typeTree = behavior.ConvertToTypeTree(Studio.assemblyLoader);
                if (typeTree != null) text = behavior.Dump(typeTree);
            }
            if (text == null)
                note = "MonoBehaviour TypeTree is unavailable (no assembly folder loaded); returned JSON fallback.";
        }
        if (!string.IsNullOrEmpty(text)) return text;
        return SerializeAssetJson(item.Asset);
    }

    private static string SafeJsonAsset(AssetItem item, out string note)
    {
        note = null;
        if (item.Asset is MonoBehaviour behavior)
            return SafeMonoBehaviourJson(behavior, out note);
        if (item.Asset is MiHoYoBinData bin)
            return bin.Dump() is string json ? json : Exporter.DumpBinData(bin);
        return SerializeAssetJson(item.Asset);
    }

    private static string SerializeAssetJson(Object asset)
    {
        var settings = new JsonSerializerSettings();
        settings.Converters.Add(new StringEnumConverter());
        return JsonConvert.SerializeObject(asset, Formatting.Indented, settings);
    }

    private static byte[] ReadRawBytesForPreview(AssetItem item, out string note)
    {
        note = null;
        if (item.Asset is MiHoYoBinData bin)
            return bin.RawData ?? [];
        if (item.Asset is TextAsset textAsset)
            return textAsset.m_Script ?? [];
        if (item.FullSize > McpMaxRawReadBytes)
            throw new McpException($"Asset raw payload ({item.FullSize:N0} bytes) exceeds the {McpMaxRawReadBytes:N0}-byte inline hex preview limit. Use export_asset(format='Raw') instead.");
        return item.Asset.GetRawData() ?? [];
    }

    private static string FormatHexDump(byte[] data, int maxBytes, out bool truncated)
    {
        int length = Math.Min(data.Length, maxBytes);
        truncated = data.Length > maxBytes;
        var sb = new StringBuilder(length * 4);
        for (int offset = 0; offset < length; offset += 16)
        {
            sb.Append($"{offset:X8}  ");
            int lineLen = Math.Min(16, length - offset);
            for (int i = 0; i < 16; i++)
            {
                if (i < lineLen) sb.Append($"{data[offset + i]:X2} ");
                else sb.Append("   ");
                if (i == 7) sb.Append(' ');
            }
            sb.Append(" |");
            for (int i = 0; i < lineLen; i++)
            {
                byte b = data[offset + i];
                sb.Append(b is >= 32 and <= 126 ? (char)b : '.');
            }
            sb.AppendLine("|");
        }
        return sb.ToString();
    }

    private static int ParseChannelMask(string channels)
    {
        if (string.IsNullOrWhiteSpace(channels)) return 15;
        int mask = 0;
        foreach (char ch in channels.Trim().ToUpperInvariant())
        {
            mask |= ch switch
            {
                'R' => 1,
                'G' => 2,
                'B' => 4,
                'A' => 8,
                _ => throw new McpException("Invalid channels. Use any non-empty combination of R, G, B, A (e.g. RGBA, RGB, A).")
            };
        }
        return mask == 0 ? 15 : mask;
    }

    private static string FormatChannelMask(int mask)
    {
        var sb = new StringBuilder(4);
        if ((mask & 1) != 0) sb.Append('R');
        if ((mask & 2) != 0) sb.Append('G');
        if ((mask & 4) != 0) sb.Append('B');
        if ((mask & 8) != 0) sb.Append('A');
        return sb.ToString();
    }

    private static void TryDeleteEmptyDirectory(string folder)
    {
        try
        {
            if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
                Directory.Delete(folder);
        }
        catch { }
    }

    private record DesktopAssetDetail(DesktopAsset Asset, string TypeLabel, string Hash, string SourcePath,
        string SerializedFile, string UnityVersion, string TargetPlatform, string SceneNodeId,
        Dictionary<string, object> Details);
    private record DesktopAssetContent(string AssetId, string Name, string Type, string Mode, string Format,
        int TotalLength, int Offset, int ReturnedLength, bool Truncated, string Note, string Content);
    private record DesktopBatchExport(string Directory, int Requested, int Exported, int TotalFiles, string[] Files);
}

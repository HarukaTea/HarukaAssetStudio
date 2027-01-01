using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using K4os.Hash.xxHash;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SkiaSharp;

namespace HarukaStudio
{
    public sealed class VfxExportMetadata
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public float Duration { get; set; } = -1f;
        public bool IsLoop { get; set; }
    }

    public sealed record VfxExportResult(
        string EffectName,
        string VfxJsonPath,
        int ParticleSystems,
        int MeshRenderers,
        int TrailRenderers,
        int LineRenderers,
        int Materials);

    /// <summary>
    /// Exports Unity VFX GameObject prefabs (ParticleSystem, ParticleSystemRenderer, TrailRenderer,
    /// LineRenderer, MeshRenderer, Materials, Textures, Meshes) into self-contained genshin-vfx/1 packages.
    /// </summary>
    public sealed class VfxPackageExporter
    {
        private readonly string _outDir;
        private readonly string _effectsDir;
        private readonly string _texturesDir;
        private readonly string _meshesDir;
        private readonly string _thumbsDir;
        private readonly int _maxTextureDim;
        private readonly HashSet<string> _writtenTextures = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _writtenMeshes = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _writtenEffects = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _writtenThumbs = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<(SerializedFile File, long PathID), string> _shaderNames = new();

        public int ExportedEffects { get; private set; }
        public int ExportedTextures { get; private set; }
        public int ExportedMeshes { get; private set; }
        public int ExportedThumbs { get; private set; }
        public int MissingTextures { get; private set; }
        public int MissingMeshes { get; private set; }

        public VfxPackageExporter(string outDir, int maxTextureDim = 512, bool createThumbsDir = false)
        {
            _outDir = Path.GetFullPath(outDir);
            _maxTextureDim = maxTextureDim;
            _effectsDir = Path.Combine(_outDir, "effects");
            _texturesDir = Path.Combine(_outDir, "textures");
            _meshesDir = Path.Combine(_outDir, "meshes");
            _thumbsDir = Path.Combine(_outDir, "thumbs");

            Directory.CreateDirectory(_effectsDir);
            Directory.CreateDirectory(_texturesDir);
            Directory.CreateDirectory(_meshesDir);
            if (createThumbsDir)
                Directory.CreateDirectory(_thumbsDir);

            foreach (var f in Directory.GetFiles(_texturesDir, "*.webp"))
                _writtenTextures.Add(Path.GetFileNameWithoutExtension(f));
            foreach (var f in Directory.GetFiles(_meshesDir, "*.json"))
                _writtenMeshes.Add(Path.GetFileNameWithoutExtension(f));
            foreach (var f in Directory.GetFiles(_effectsDir, "*.vfx.json"))
                _writtenEffects.Add(Path.GetFileName(f)[..^".vfx.json".Length]);
            if (Directory.Exists(_thumbsDir))
            {
                foreach (var f in Directory.GetFiles(_thumbsDir, "*.webp"))
                    _writtenThumbs.Add(Path.GetFileNameWithoutExtension(f));
            }
        }

        public bool HasEffect(string effectName) => !string.IsNullOrWhiteSpace(effectName) && _writtenEffects.Contains(SafeEffectFileName(effectName));
        public bool HasThumb(string iconName) => !string.IsNullOrWhiteSpace(iconName) && _writtenThumbs.Contains(SafePath.SanitizeFileName(iconName, "thumb"));

        private static string SafeEffectFileName(string name) => SafePath.SanitizeFileName(name, "vfx");

        private static string SafeId(NamedObject asset)
        {
            var name = asset.m_Name;
            var clean = Regex.Replace(string.IsNullOrWhiteSpace(name) ? "asset" : name, @"[^a-zA-Z0-9_\-]", "_");
            if (clean.Length > 48) clean = clean[..48];
            // PathIDs are local to a serialized file. Include the source even on first use
            // so dependency filenames stay independent of export order and process lifetime.
            var file = asset.assetsFile;
            var source = $"{file.SourcePath}\0{file.ArchiveEntry}\0{file.fileName}\0{file.offset:x}"
                .Replace('\\', '/').ToUpperInvariant();
            var sourceId = XXH64.DigestOf(Encoding.UTF8.GetBytes(source));
            return SafePath.SanitizeFileName($"{clean}_{unchecked((ulong)asset.m_PathID):x8}_{sourceId:x16}");
        }

        private static float R(float v) => float.IsFinite(v) ? MathF.Round(v, 5) : 0f;
        private static float[] R3(float[] v) => v == null || v.Length < 3 ? new[] { 0f, 0f, 0f } : new[] { R(v[0]), R(v[1]), R(v[2]) };
        private static float[] R4(float[] v) => v == null || v.Length < 4 ? new[] { 1f, 1f, 1f, 1f } : new[] { R(v[0]), R(v[1]), R(v[2]), R(v[3]) };

        private static object SerializeCurve(VfxAnimCurve c)
        {
            if (c == null || c.keys.Count == 0) return null;
            return c.keys.Select(k => new[] { R(k.time), R(k.value), R(k.inSlope), R(k.outSlope) }).ToArray();
        }

        private static object SerializeMinMaxCurve(VfxMinMaxCurve c)
        {
            if (c == null) return null;
            var d = new Dictionary<string, object>
            {
                ["state"] = c.state,
                ["scalar"] = R(c.scalar),
            };
            if (c.state is 2 or 3) d["minScalar"] = R(c.minScalar);
            if (c.state is 1 or 2)
            {
                var maxK = SerializeCurve(c.maxCurve);
                if (maxK != null) d["maxCurve"] = maxK;
            }
            if (c.state == 2)
            {
                var minK = SerializeCurve(c.minCurve);
                if (minK != null) d["minCurve"] = minK;
            }
            return d;
        }

        private static object SerializeGradient(VfxGradient g)
        {
            if (g == null) return null;
            int ck = Math.Clamp(g.numColorKeys, 0, 8);
            int ak = Math.Clamp(g.numAlphaKeys, 0, 8);
            var colorKeys = new List<float[]>(ck);
            for (int i = 0; i < ck; i++)
                colorKeys.Add(new[] { R(g.colorTimes[i] / 65535f), R(g.colors[i][0]), R(g.colors[i][1]), R(g.colors[i][2]) });
            var alphaKeys = new List<float[]>(ak);
            for (int i = 0; i < ak; i++)
                alphaKeys.Add(new[] { R(g.alphaTimes[i] / 65535f), R(g.colors[i][3]) });
            return new { mode = g.mode, colorKeys, alphaKeys };
        }

        private static object SerializeMinMaxGradient(VfxMinMaxGradient g)
        {
            if (g == null) return null;
            var d = new Dictionary<string, object> { ["state"] = g.state };
            if (g.state == 0)
            {
                d["maxColor"] = R4(g.maxColor);
            }
            else if (g.state == 2)
            {
                d["minColor"] = R4(g.minColor);
                d["maxColor"] = R4(g.maxColor);
            }
            else if (g.state is 1 or 4)
            {
                d["maxGradient"] = SerializeGradient(g.maxGradient);
            }
            else if (g.state == 3)
            {
                d["minGradient"] = SerializeGradient(g.minGradient);
                d["maxGradient"] = SerializeGradient(g.maxGradient);
            }
            return d;
        }

        private string ExportTexture(PPtr<Texture> pptr)
        {
            if (pptr == null || pptr.IsNull) return null;
            if (!pptr.TryGet(out var texObj) || texObj is not Texture2D tex)
            {
                MissingTextures++;
                return null;
            }
            var id = SafeId(tex);
            if (_writtenTextures.Contains(id)) return id;

            try
            {
                using var bmp = tex.ConvertToImage(true);
                if (bmp == null) return null;
                SKBitmap finalBmp = bmp;
                bool resized = false;
                if (_maxTextureDim > 0 && (bmp.Width > _maxTextureDim || bmp.Height > _maxTextureDim))
                {
                    float scale = Math.Min((float)_maxTextureDim / bmp.Width, (float)_maxTextureDim / bmp.Height);
                    int nw = Math.Max(1, (int)Math.Round(bmp.Width * scale));
                    int nh = Math.Max(1, (int)Math.Round(bmp.Height * scale));
                    finalBmp = bmp.Resize(new SKImageInfo(nw, nh, bmp.ColorType, bmp.AlphaType), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
                    resized = true;
                }
                try
                {
                    using var img = SKImage.FromBitmap(finalBmp);
                    using var data = img.Encode(SKEncodedImageFormat.Webp, 90);
                    if (data != null)
                    {
                        var outPath = Path.Combine(_texturesDir, id + ".webp");
                        SafePath.EnsureUnderRoot(_texturesDir, outPath);
                        File.WriteAllBytes(outPath, data.ToArray());
                        _writtenTextures.Add(id);
                        ExportedTextures++;
                        return id;
                    }
                }
                finally
                {
                    if (resized && finalBmp != null) finalBmp.Dispose();
                }
            }
            catch (Exception ex)
            {
                Logger.Verbose($"VFX texture export failed for {tex.m_Name}: {ex.Message}");
            }
            return null;
        }

        public bool ExportThumbTexture(Texture2D tex, string iconName)
        {
            if (tex == null || string.IsNullOrWhiteSpace(iconName)) return false;
            var safeName = SafePath.SanitizeFileName(iconName, "thumb");
            if (_writtenThumbs.Contains(safeName)) return true;
            try
            {
                Directory.CreateDirectory(_thumbsDir);
                using var bmp = tex.ConvertToImage(true);
                if (bmp == null) return false;
                using var img = SKImage.FromBitmap(bmp);
                using var data = img.Encode(SKEncodedImageFormat.Webp, 88);
                if (data == null) return false;
                var outPath = Path.Combine(_thumbsDir, safeName + ".webp");
                SafePath.EnsureUnderRoot(_thumbsDir, outPath);
                File.WriteAllBytes(outPath, data.ToArray());
                _writtenThumbs.Add(safeName);
                ExportedThumbs++;
                return true;
            }
            catch { return false; }
        }

        private string ExportMesh(PPtr<Mesh> pptr)
        {
            if (pptr == null || pptr.IsNull) return null;
            if (!pptr.TryGet(out var mesh) || mesh == null || mesh.m_Vertices == null || mesh.m_VertexCount == 0)
            {
                MissingMeshes++;
                return null;
            }
            var id = SafeId(mesh);
            if (_writtenMeshes.Contains(id)) return id;

            try
            {
                int vc = (int)mesh.m_VertexCount;
                int vStride = mesh.m_Vertices.Length / Math.Max(1, vc);
                if (vStride < 3) return null;

                var pos = new float[vc * 3];
                for (int i = 0; i < vc; i++)
                {
                    pos[i * 3] = R(mesh.m_Vertices[i * vStride]);
                    pos[i * 3 + 1] = R(mesh.m_Vertices[i * vStride + 1]);
                    pos[i * 3 + 2] = R(mesh.m_Vertices[i * vStride + 2]);
                }

                float[] norm = null;
                if (mesh.m_Normals != null && mesh.m_Normals.Length >= vc * 3)
                {
                    int nStride = mesh.m_Normals.Length / vc;
                    norm = new float[vc * 3];
                    for (int i = 0; i < vc; i++)
                    {
                        norm[i * 3] = R(mesh.m_Normals[i * nStride]);
                        norm[i * 3 + 1] = R(mesh.m_Normals[i * nStride + 1]);
                        norm[i * 3 + 2] = R(mesh.m_Normals[i * nStride + 2]);
                    }
                }

                float[] uv0 = null;
                if (mesh.m_UV0?.Length > 0)
                {
                    uv0 = new float[vc * 2];
                    for (int i = 0; i < vc; i++)
                    {
                        var coordinates = mesh.GetUV(0, i);
                        uv0[i * 2] = R(coordinates.X);
                        uv0[i * 2 + 1] = R(coordinates.Y);
                    }
                }

                float[] colors = null;
                if (mesh.m_Colors is { } sourceColors && (sourceColors.Length == vc * 3 || sourceColors.Length == vc * 4))
                {
                    // The VFX package stores RGBA even when the Unity vertex channel only contains RGB.
                    int stride = sourceColors.Length / vc;
                    colors = new float[vc * 4];
                    for (int i = 0; i < vc; i++)
                    {
                        colors[i * 4] = R(sourceColors[i * stride]);
                        colors[i * 4 + 1] = R(sourceColors[i * stride + 1]);
                        colors[i * 4 + 2] = R(sourceColors[i * stride + 2]);
                        colors[i * 4 + 3] = stride == 4 ? R(sourceColors[i * stride + 3]) : 1f;
                    }
                }

                var indices = mesh.m_Indices?.Select(x => (int)x).ToArray() ?? Array.Empty<int>();
                var payload = new Dictionary<string, object>
                {
                    ["name"] = mesh.m_Name ?? id,
                    ["vc"] = vc,
                    ["p"] = pos,
                    ["i"] = indices,
                };
                if (norm != null) payload["n"] = norm;
                if (uv0 != null) payload["uv"] = uv0;
                if (colors != null) payload["c"] = colors;

                var outPath = Path.Combine(_meshesDir, id + ".json");
                SafePath.EnsureUnderRoot(_meshesDir, outPath);
                File.WriteAllText(outPath, JsonConvert.SerializeObject(payload, Formatting.None));
                _writtenMeshes.Add(id);
                ExportedMeshes++;
                return id;
            }
            catch (Exception ex)
            {
                Logger.Verbose($"VFX mesh export failed for {mesh.m_Name}: {ex.Message}");
                return null;
            }
        }

        private string RegisterMaterial(PPtr<Material> pptr, Dictionary<string, object> materialsOut)
        {
            if (pptr == null || pptr.IsNull) return null;
            if (!pptr.TryGet(out var mat) || mat == null) return null;
            var id = SafeId(mat);
            if (materialsOut.ContainsKey(id)) return id;

            var texs = new Dictionary<string, object>();
            if (mat.m_SavedProperties?.m_TexEnvs != null)
            {
                foreach (var kv in mat.m_SavedProperties.m_TexEnvs)
                {
                    var te = kv.Value;
                    if (te?.m_Texture == null || te.m_Texture.IsNull) continue;
                    var texId = ExportTexture(te.m_Texture);
                    if (texId == null) continue;
                    texs[kv.Key] = new
                    {
                        texId,
                        scale = new[] { R(te.m_Scale.X), R(te.m_Scale.Y) },
                        offset = new[] { R(te.m_Offset.X), R(te.m_Offset.Y) },
                    };
                }
            }

            var floats = new Dictionary<string, float>();
            if (mat.m_SavedProperties?.m_Floats != null)
            {
                foreach (var kv in mat.m_SavedProperties.m_Floats)
                    if (float.IsFinite(kv.Value)) floats[kv.Key] = R(kv.Value);
            }

            var colors = new Dictionary<string, float[]>();
            if (mat.m_SavedProperties?.m_Colors != null)
            {
                foreach (var kv in mat.m_SavedProperties.m_Colors)
                    colors[kv.Key] = new[] { R(kv.Value.R), R(kv.Value.G), R(kv.Value.B), R(kv.Value.A) };
            }

            string shaderName = ResolveShaderName(mat.m_Shader);

            materialsOut[id] = new
            {
                name = mat.m_Name ?? id,
                shader = shaderName,
                textures = texs,
                floats,
                colors,
            };
            return id;
        }

        private string ResolveShaderName(PPtr<Shader> pptr)
        {
            if (pptr == null || pptr.IsNull) return "";
            if (!pptr.TryResolveTarget(out var targetFile, out var targetPathID)) return "";
            var key = (targetFile, targetPathID);
            if (_shaderNames.TryGetValue(key, out var cached)) return cached;

            string name = "";
            try
            {
                if (pptr.TryGet(out var sh) && sh != null)
                    name = sh.m_ParsedForm?.m_Name ?? sh.m_Name ?? "";
            }
            catch
            {
                name = "";
            }
            _shaderNames[key] = name;
            return name;
        }

        private Dictionary<string, object> BuildNode(
            GameObject go,
            Dictionary<string, object> materialsOut,
            HashSet<GameObject> visited,
            ref int psCount,
            ref int meshCount,
            ref int trailCount,
            ref int lineCount)
        {
            Transform tr = go.m_Transform;
            MeshFilter mf = go.m_MeshFilter;
            MeshRenderer mr = go.m_MeshRenderer;
            ParticleSystem ps = null;
            ParticleSystemRenderer psr = null;
            TrailRenderer trailR = null;
            LineRenderer lineR = null;

            if (go.m_Components != null)
            {
                foreach (var compPtr in go.m_Components)
                {
                    if (compPtr == null || compPtr.IsNull) continue;
                    // Resolve across CAB boundaries via SerializedFile on-demand reader.
                    if (!compPtr.TryResolveTarget(out var targetFile, out var targetPathID) ||
                        !targetFile.TryGetObjectInfo(targetPathID, out var oi))
                    {
                        continue;
                    }

                    var cid = SerializedFile.ResolveClassID(oi.classID);
                    switch (cid)
                    {
                        case ClassIDType.Transform:
                        case ClassIDType.RectTransform:
                            if (tr == null && compPtr.TryGet(out var tObj) && tObj is Transform t) tr = t;
                            break;
                        case ClassIDType.MeshFilter:
                            if (mf == null && compPtr.TryGet(out var fObj) && fObj is MeshFilter f) mf = f;
                            break;
                        case ClassIDType.MeshRenderer:
                            if (mr == null && compPtr.TryGet(out var mObj) && mObj is MeshRenderer m) mr = m;
                            break;
                        case ClassIDType.ParticleSystem:
                            if (compPtr.TryGet(out var psObj) && psObj is ParticleSystem p) ps = p;
                            break;
                        case ClassIDType.ParticleSystemRenderer:
                            if (compPtr.TryGet(out var psrObj) && psrObj is ParticleSystemRenderer pr) psr = pr;
                            break;
                        case ClassIDType.TrailRenderer:
                            if (compPtr.TryGet(out var trObj) && trObj is TrailRenderer trd) trailR = trd;
                            break;
                        case ClassIDType.LineRenderer:
                            if (compPtr.TryGet(out var lrObj) && lrObj is LineRenderer lrd) lineR = lrd;
                            break;
                    }
                }
            }

            var node = new Dictionary<string, object>
            {
                ["name"] = go.m_Name ?? "Node",
                ["active"] = true,
                ["pos"] = tr != null ? new[] { R(tr.m_LocalPosition.X), R(tr.m_LocalPosition.Y), R(tr.m_LocalPosition.Z) } : new[] { 0f, 0f, 0f },
                ["rot"] = tr != null ? new[] { R(tr.m_LocalRotation.X), R(tr.m_LocalRotation.Y), R(tr.m_LocalRotation.Z), R(tr.m_LocalRotation.W) } : new[] { 0f, 0f, 0f, 1f },
                ["scale"] = tr != null ? new[] { R(tr.m_LocalScale.X), R(tr.m_LocalScale.Y), R(tr.m_LocalScale.Z) } : new[] { 1f, 1f, 1f },
            };

            if (ps != null)
            {
                psCount++;
                var shapeMeshId = ps.shapeEnabled ? ExportMesh(ps.shapeMesh) : null;
                node["particleSystem"] = new
                {
                    duration = R(ps.lengthInSec),
                    simSpeed = R(ps.simulationSpeed),
                    looping = ps.looping,
                    prewarm = ps.prewarm,
                    playOnAwake = ps.playOnAwake,
                    startDelay = SerializeMinMaxCurve(ps.startDelay),
                    worldSpace = ps.moveWithTransform == 1,
                    scalingMode = ps.scalingMode,
                    maxParticles = ps.maxNumParticles,
                    startLifetime = SerializeMinMaxCurve(ps.startLifetime),
                    startSpeed = SerializeMinMaxCurve(ps.startSpeed),
                    startColor = SerializeMinMaxGradient(ps.startColor),
                    size3D = ps.size3D,
                    startSize = SerializeMinMaxCurve(ps.startSize),
                    startSizeY = ps.size3D ? SerializeMinMaxCurve(ps.startSizeY) : null,
                    startSizeZ = ps.size3D ? SerializeMinMaxCurve(ps.startSizeZ) : null,
                    rotation3D = ps.rotation3D,
                    startRotation = SerializeMinMaxCurve(ps.startRotation),
                    startRotationX = ps.rotation3D ? SerializeMinMaxCurve(ps.startRotationX) : null,
                    startRotationY = ps.rotation3D ? SerializeMinMaxCurve(ps.startRotationY) : null,
                    randomizeRotDir = R(ps.randomizeRotationDirection),
                    gravityModifier = SerializeMinMaxCurve(ps.gravityModifier),
                    shape = ps.shapeEnabled ? new
                    {
                        type = ps.shapeType,
                        angle = R(ps.shapeAngle),
                        length = R(ps.shapeLength),
                        radius = R(ps.shapeRadius),
                        radiusThickness = R(ps.shapeRadiusThickness),
                        donutRadius = R(ps.shapeDonutRadius),
                        arc = R(ps.shapeArc),
                        box = new[] { R(ps.shapeBoxX), R(ps.shapeBoxY), R(ps.shapeBoxZ) },
                        pos = R3(ps.shapePos),
                        rot = R3(ps.shapeRot),
                        scale = R3(ps.shapeScale),
                        alignToDirection = ps.alignToDirection,
                        randomDir = R(ps.randomDirectionAmount),
                        sphericalDir = R(ps.sphericalDirectionAmount),
                        randomPos = R(ps.randomPositionAmount),
                        meshId = shapeMeshId,
                    } : null,
                    emission = ps.emissionEnabled ? new
                    {
                        rateOverTime = SerializeMinMaxCurve(ps.rateOverTime),
                        rateOverDistance = SerializeMinMaxCurve(ps.rateOverDistance),
                        bursts = ps.bursts.Select(b => new
                        {
                            time = R(b.time),
                            count = SerializeMinMaxCurve(b.countCurve),
                            cycles = b.cycleCount,
                            interval = R(b.repeatInterval),
                        }).ToArray(),
                    } : null,
                    sizeOverLifetime = ps.sizeEnabled ? new
                    {
                        separateAxes = ps.sizeSeparateAxes,
                        x = SerializeMinMaxCurve(ps.sizeCurve),
                        y = ps.sizeSeparateAxes ? SerializeMinMaxCurve(ps.sizeY) : null,
                        z = ps.sizeSeparateAxes ? SerializeMinMaxCurve(ps.sizeZ) : null,
                    } : null,
                    rotationOverLifetime = ps.rotEnabled ? new
                    {
                        separateAxes = ps.rotSeparateAxes,
                        x = ps.rotSeparateAxes ? SerializeMinMaxCurve(ps.rotX) : null,
                        y = ps.rotSeparateAxes ? SerializeMinMaxCurve(ps.rotY) : null,
                        z = SerializeMinMaxCurve(ps.rotZ),
                    } : null,
                    colorOverLifetime = ps.colorEnabled ? SerializeMinMaxGradient(ps.colorGradient) : null,
                    uv = ps.uvEnabled ? new
                    {
                        mode = ps.uvMode,
                        tilesX = ps.uvTilesX,
                        tilesY = ps.uvTilesY,
                        animType = ps.uvAnimationType,
                        rowIndex = ps.uvRowIndex,
                        cycles = R(ps.uvCycles),
                        flipU = R(ps.uvFlipU),
                        flipV = R(ps.uvFlipV),
                        frameOverTime = SerializeMinMaxCurve(ps.uvFrameOverTime),
                        startFrame = SerializeMinMaxCurve(ps.uvStartFrame),
                    } : null,
                    velocityOverLifetime = ps.velEnabled ? new
                    {
                        worldSpace = ps.velInWorldSpace,
                        x = SerializeMinMaxCurve(ps.velX),
                        y = SerializeMinMaxCurve(ps.velY),
                        z = SerializeMinMaxCurve(ps.velZ),
                        orbitalX = SerializeMinMaxCurve(ps.orbitalX),
                        orbitalY = SerializeMinMaxCurve(ps.orbitalY),
                        orbitalZ = SerializeMinMaxCurve(ps.orbitalZ),
                        radial = SerializeMinMaxCurve(ps.radial),
                        speedModifier = SerializeMinMaxCurve(ps.speedModifier),
                    } : null,
                    forceOverLifetime = ps.forceEnabled ? new
                    {
                        worldSpace = ps.forceInWorldSpace,
                        x = SerializeMinMaxCurve(ps.forceX),
                        y = SerializeMinMaxCurve(ps.forceY),
                        z = SerializeMinMaxCurve(ps.forceZ),
                    } : null,
                    limitVelocity = ps.clampVelEnabled ? new
                    {
                        dampen = R(ps.clampVelDampen),
                        mag = SerializeMinMaxCurve(ps.clampVelMag),
                    } : null,
                    noise = ps.noiseEnabled ? new
                    {
                        strength = SerializeMinMaxCurve(ps.noiseStrength),
                        frequency = R(ps.noiseFrequency),
                        scrollSpeed = SerializeMinMaxCurve(ps.noiseScrollSpeed),
                    } : null,
                };
            }

            if (psr != null)
            {
                var matIds = new List<string>();
                if (psr.m_Materials != null)
                    foreach (var mp in psr.m_Materials)
                        matIds.Add(RegisterMaterial(mp, materialsOut));
                var meshIds = new List<string>();
                foreach (var mp in psr.meshes)
                {
                    var mid = ExportMesh(mp);
                    if (mid != null) meshIds.Add(mid);
                }
                node["particleRenderer"] = new
                {
                    renderMode = psr.renderMode,
                    sortMode = psr.sortMode,
                    alignment = psr.renderAlignment,
                    lengthScale = R(psr.lengthScale),
                    velocityScale = R(psr.velocityScale),
                    cameraVelocityScale = R(psr.cameraVelocityScale),
                    minSize = R(psr.minParticleSize),
                    maxSize = R(psr.maxParticleSize),
                    normalDirection = R(psr.normalDirection),
                    pivot = R3(psr.pivot),
                    materialId = matIds.Count > 0 ? matIds[0] : null,
                    trailMaterialId = matIds.Count > 1 ? matIds[1] : null,
                    meshIds,
                };
            }

            if (mf != null && mr != null)
            {
                var mid = ExportMesh(mf.m_Mesh);
                var matIds = new List<string>();
                if (mr.m_Materials != null)
                    foreach (var mp in mr.m_Materials)
                    {
                        var id = RegisterMaterial(mp, materialsOut);
                        if (id != null) matIds.Add(id);
                    }
                if (mid != null)
                {
                    meshCount++;
                    node["meshRenderer"] = new { meshId = mid, materialIds = matIds };
                }
            }

            if (trailR != null)
            {
                trailCount++;
                var matId = trailR.m_Materials?.Count > 0 ? RegisterMaterial(trailR.m_Materials[0], materialsOut) : null;
                node["trailRenderer"] = new
                {
                    time = R(trailR.time),
                    widthMultiplier = R(trailR.widthMultiplier),
                    widthCurve = SerializeCurve(trailR.widthCurve),
                    colorGradient = SerializeGradient(trailR.colorGradient),
                    minVertexDistance = R(trailR.minVertexDistance),
                    autodestruct = trailR.autodestruct,
                    emitting = trailR.emitting,
                    alignment = trailR.alignment,
                    textureMode = trailR.textureMode,
                    useOffset = trailR.useOffset ? (bool?)true : null,
                    planeNormal = trailR.planeNormal != null ? R3(trailR.planeNormal) : null,
                    offsetWidth = trailR.useOffset ? (float?)R(trailR.offsetWidth) : null,
                    materialId = matId,
                };
            }

            if (lineR != null)
            {
                lineCount++;
                var matId = lineR.m_Materials?.Count > 0 ? RegisterMaterial(lineR.m_Materials[0], materialsOut) : null;
                node["lineRenderer"] = new
                {
                    positions = lineR.positions.Select(R3).ToArray(),
                    widthMultiplier = R(lineR.widthMultiplier),
                    widthCurve = SerializeCurve(lineR.widthCurve),
                    colorGradient = SerializeGradient(lineR.colorGradient),
                    worldSpace = lineR.useWorldSpace,
                    loop = lineR.loop,
                    alignment = lineR.alignment,
                    textureMode = lineR.textureMode,
                    materialId = matId,
                };
            }

            var children = new List<object>();
            if (tr?.m_Children != null)
            {
                foreach (var childPtr in tr.m_Children)
                {
                    if (childPtr != null && childPtr.TryGet(out var childTr) && childTr.m_GameObject.TryGet(out var childGo) && visited.Add(childGo))
                    {
                        children.Add(BuildNode(childGo, materialsOut, visited, ref psCount, ref meshCount, ref trailCount, ref lineCount));
                    }
                }
            }
            if (children.Count > 0) node["children"] = children;
            return node;
        }

        public bool ExportEffectPrefab(GameObject rootGo, JObject meta = null, bool allowOverwrite = false)
        {
            var typedMeta = meta == null ? null : new VfxExportMetadata
            {
                Id = meta["id"]?.Value<int>() ?? 0,
                Name = meta["name"]?.Value<string>(),
                Duration = meta["duration"]?.Value<float>() ?? -1f,
                IsLoop = meta["isLoop"]?.Value<bool>() ?? false,
            };
            return ExportEffectPrefab(rootGo, typedMeta, allowOverwrite) != null;
        }

        public VfxExportResult ExportEffectPrefab(GameObject rootGo, VfxExportMetadata meta, bool allowOverwrite = false)
        {
            if (rootGo == null) return null;
            var effectName = string.IsNullOrWhiteSpace(rootGo.m_Name) ? $"Vfx_{rootGo.m_PathID}" : rootGo.m_Name;
            var safeFileName = SafeEffectFileName(effectName);
            if (!allowOverwrite && _writtenEffects.Contains(safeFileName))
                return null;

            var materials = new Dictionary<string, object>();
            var visited = new HashSet<GameObject> { rootGo };
            int psCount = 0, meshCount = 0, trailCount = 0, lineCount = 0;
            var rootNode = BuildNode(rootGo, materials, visited, ref psCount, ref meshCount, ref trailCount, ref lineCount);

            var pkg = new Dictionary<string, object>
            {
                ["schema"] = "genshin-vfx/1",
                ["effectName"] = effectName,
                ["id"] = meta?.Id ?? 0,
                ["name"] = string.IsNullOrWhiteSpace(meta?.Name) ? effectName : meta.Name,
                ["duration"] = meta?.Duration ?? -1f,
                ["isLoop"] = meta?.IsLoop ?? false,
                ["stats"] = new
                {
                    particleSystems = psCount,
                    meshRenderers = meshCount,
                    trailRenderers = trailCount,
                    lineRenderers = lineCount,
                    materials = materials.Count,
                },
                ["materials"] = materials,
                ["root"] = rootNode,
            };

            var outPath = Path.Combine(_effectsDir, safeFileName + ".vfx.json");
            SafePath.EnsureUnderRoot(_effectsDir, outPath);
            File.WriteAllText(outPath, JsonConvert.SerializeObject(pkg, new JsonSerializerSettings
            {
                Formatting = Formatting.None,
                NullValueHandling = NullValueHandling.Ignore,
            }));
            _writtenEffects.Add(safeFileName);
            ExportedEffects++;
            return new VfxExportResult(effectName, outPath, psCount, meshCount, trailCount, lineCount, materials.Count);
        }
    }
}

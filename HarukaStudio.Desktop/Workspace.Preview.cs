using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Newtonsoft.Json;
using SkiaSharp;
using Settings = HarukaStudio.Desktop.Properties.Settings;

namespace HarukaStudio.Desktop;

internal sealed partial class Workspace
{
    private const string ResourceRoot = "https://preview.haruka.example/";
    private const string TextMime = "text/plain; charset=utf-8";
    private static readonly PreviewContent EmptyPreview = new("background", null, "");
    private sealed record PreviewContent(string Mode, byte[] Bytes, string Mime, string Info = "", int Width = 0);
    private PreviewContent preview = EmptyPreview, dump = new("dump", [], TextMime);
    private int previewRevision, dumpRevision;
    private bool dumpPrepared;
    private int textureMask = 15;
    private SKBitmap previewImage;
    private bool previewReady, dumpReady, loopAudio;
    private FMOD.System fmod;
    private FMOD.Sound audioFile, playableSound;
    private FMOD.Channel channel;
    private DispatcherTimer audioTimer;
    private uint audioLength, audioPosition;
    private int audioVolume = 80;
    private float audioFrequency;
    private string audioStatus = "Stopped";

    private async Task HandlePreview(string view, string type, JsonElement message)
    {
        switch (type)
        {
            case "previewReady":
                if (view == "dump") { dumpReady = true; if (previewTab == 1) RefreshDump(); }
                else { previewReady = true; SendPreview(); }
                return;
            case "previewShown": return;
        }
        if (view != "preview" || message.Int("revision") != previewRevision) return;
        if (type == "previewNativeAvatarText" && preview.Mode == "bindata")
        {
            await SendNativeAvatarText();
            return;
        }
        if (busy) return;
        switch (type)
        {
            case "previewInspect":
                SelectTab("preview", 1);
                break;
            case "previewOpenFiles":
                await Load(PickFiles());
                break;
            case "previewImportTextMap" when preview.Mode == "bindata":
                await ImportTextMap();
                break;
            case "previewAvatarSkills" when preview.Mode == "bindata":
                await SendAvatarSkills(message);
                break;
            case "previewPromotions" when preview.Mode == "bindata":
                await SendPromotions(message);
                break;
            case "previewChannel":
                HandlePreviewKey(message.Int("key"));
                break;
            case "previewImageMenu" when preview.Mode == "image":
                ShowContext(message, Action("copyImage", "复制图像"));
                break;
            case "audioCommand" when preview.Mode == "audio":
                AudioCommand(message.Text("action"), message.Int("value"));
                break;
        }
    }

    private void ReleasePreviewImage()
    {
        previewImage?.Dispose();
        previewImage = null;
    }

    private void ResetPreview()
    {
        ReleasePreviewImage();
        StopAudio();
        skillFile = null;
        skillCatalog = null;
        skillRawFolder = null;
        promotionFile = null;
        promotionRawFolder = null;
        promotionCatalog = null;
        previewBinData = null;
        localTextFile = null;
        localSkillText = null;
        previewAvatars = null;
        previewDepots = null;
        preview = EmptyPreview;
        dump = new("dump", [], TextMime);
        dumpPrepared = true;
        previewRevision++;
        dumpRevision++;
        SendPreview();
        SendDump();
    }

    private void RefreshPreview(string classText = null)
    {
        ReleasePreviewImage();
        var asset = currentAsset;
        previewBinData = null;
        previewAvatars = null;
        StopAudio();
        previewDepots = null;
        try
        {
            preview = classText != null ? TextPreview(classText, "class") :
                asset == null || !Settings.Default.enablePreview ? EmptyPreview :
                asset.Asset is AudioClip audio ? OpenAudio(audio) : MakePreview(asset.Asset, textureMask);
        }
        catch (Exception ex)
        {
            ReleasePreviewImage();
            StopAudio();
            Logger.Warning("Could not preview the selected asset: " + ex.Message);
            preview = EmptyPreview;
        }
        dumpPrepared = asset == null;
        dump = TextPreview(classText ?? "", "dump");
        previewRevision++;
        dumpRevision++;
        SendPreview();
        if (previewTab == 1) RefreshDump();
    }

    private void RefreshDump()
    {
        if (!dumpPrepared && currentAsset != null)
        {
            try { dump = TextPreview(currentAsset.RawSourcePath != null && currentAsset.Asset is MiHoYoBinData bin
                ? Exporter.DumpBinData(bin) : Studio.DumpAsset(currentAsset.Asset), "dump"); }
            catch (Exception ex) { dump = TextPreview("无法读取资源数据。" + ex.Message, "dump"); }
            dumpPrepared = true;
        }
        SendDump();
    }

    private static PreviewContent TextPreview(string text, string mode = "text") =>
        new(mode, Encoding.UTF8.GetBytes(text ?? ""), TextMime);

    private PreviewContent MakePreview(Object asset, int mask)
    {
        switch (asset)
        {
            case Texture2D texture:
                {
                    var image = previewImage ??= texture.ConvertToImage(true);
                    if (image == null) return EmptyPreview;
                    var settings = texture.m_TextureSettings;
                    string filter = settings.m_FilterMode switch { 0 => "点采样", 1 => "双线性", 2 => "三线性", _ => "" };
                    string wrap = settings.m_WrapMode switch { 0 => "重复", 1 => "钳制", _ => "" };
                    string channels = string.Concat("RGBA".Where((_, index) => (mask & (1 << index)) != 0));
                    return EncodeImage(image, mask, $"宽度：{image.Width}\n高度：{image.Height}\n格式：{texture.m_TextureFormat}\n" +
                        $"滤波模式：{filter}\n各向异性级别：{settings.m_Aniso}\nMipmap 偏移：{settings.m_MipBias}\n" +
                        $"环绕模式：{wrap}\n通道：{(channels.Length == 0 ? "无" : channels)}");
                }
            case Sprite sprite:
                {
                    var image = previewImage ??= sprite.GetImage();
                    return image == null ? EmptyPreview : EncodeImage(image, mask, $"宽度：{image.Width}\n高度：{image.Height}");
                }
            case Font { m_FontData.Length: > 0 } font:
                return new("font", font.m_FontData, "application/octet-stream");
            case TextAsset textAsset:
                return TextPreview(Encoding.UTF8.GetString(textAsset.m_Script).Replace("\0", ""));
            case Shader shader:
                return TextPreview(shader.byteSize > 0xFFFFFFF ? "着色器过大，无法解析。" :
                    shader.ConvertForPreview() ?? "无法读取序列化的着色器。");
            case MonoBehaviour behavior:
                return TextPreview(JsonConvert.SerializeObject(behavior.ToType() ??
                    behavior.ToType(Studio.MonoBehaviourToTypeTree(behavior)), Formatting.Indented));
            case AnimationClip clip:
                var converted = clip.Convert();
                return TextPreview(string.IsNullOrEmpty(converted) ? "此旧版动画格式不受支持。" : converted);
            case MiHoYoBinData bin:
                return BinDataPreview(bin);
            case Mesh mesh:
                return ModelPreview.Encode(mesh);
            case GameObject gameObject when Settings.Default.enableModelPreview:
                return ModelPreview.Encode(new ModelConverter(gameObject, ModelOptions(), []));
            case Animator animator when Settings.Default.enableModelPreview:
                return ModelPreview.Encode(new ModelConverter(animator, ModelOptions(), []));
            case VideoClip or MovieTexture:
                return EmptyPreview;
            default:
                var text = asset.Dump();
                return text == null ? EmptyPreview : TextPreview(text);
        }
    }

    private static ModelConverter.Options ModelOptions() => new()
    {
        imageFormat = Settings.Default.convertType, game = Studio.Game, collectAnimations = Settings.Default.collectAnimations,
        exportMaterials = false, materials = [],
        uvs = JsonConvert.DeserializeObject<Dictionary<string, (bool, int)>>(Settings.Default.uvs),
        texs = JsonConvert.DeserializeObject<Dictionary<string, int>>(Settings.Default.texs)
    };

    private static PreviewContent EncodeImage(SKBitmap bitmap, int mask, string info)
    {
        if (mask == 15)
        {
            using var original = bitmap.ConvertToStream(ImageFormat.Png);
            return new("image", original.ToArray(), "image/png", info, bitmap.Width);
        }
        var bgra = bitmap.ConvertToBytes();
        for (int i = 0; i < bgra.Length; i += 4)
        {
            var hidden = mask == 8 ? byte.MaxValue : byte.MinValue;
            if ((mask & 4) == 0) bgra[i] = hidden;
            if ((mask & 2) == 0) bgra[i + 1] = hidden;
            if ((mask & 1) == 0) bgra[i + 2] = hidden;
            if ((mask & 8) == 0) bgra[i + 3] = 255;
        }
        using var filtered = ImageExtensions.CreateBitmapFromBgra(bgra, bitmap.Width, bitmap.Height);
        return EncodeImage(filtered, 15, info);
    }

    private void SendPreview()
    {
        if (previewReady) Send(new
        {
            type = "preview", mode = preview.Mode, revision = previewRevision, url = ResourceRoot + "preview/" + previewRevision,
            label = currentAsset?.Text ?? "", info = Settings.Default.displayInfo ? preview.Info : "",
            sample = "The quick brown fox jumps over the lazy dog.\n\nABCDEFGHIJKLMNOPQRSTUVWXYZ\n\nabcdefghijklmnopqrstuvwxyz\n\n0123456789",
            width = preview.Width, audio = preview.Mode == "audio" ? ReadAudio() : null
        }, "preview");
    }

    private void SendDump()
    {
        if (dumpReady) Send(new
        {
            type = "preview", mode = "dump", revision = dumpRevision, url = ResourceRoot + "dump/" + dumpRevision,
            label = currentAsset?.Text ?? "", info = "", sample = "", width = 0, audio = (object)null
        }, "dump");
    }

    private void ServePreview(object sender, CoreWebView2WebResourceRequestedEventArgs args)
    {
        var uri = args.Request.Uri;
        var resource = uri == ResourceRoot + "preview/" + previewRevision ? preview :
            uri == ResourceRoot + "dump/" + dumpRevision ? dump : null;
        args.Response = resource?.Bytes == null
            ? core.Environment.CreateWebResourceResponse(null, 404, "Not Found", "")
            : core.Environment.CreateWebResourceResponse(new MemoryStream(resource.Bytes, false), 200, "OK",
                $"Content-Type: {resource.Mime}\r\nCache-Control: no-store\r\nAccess-Control-Allow-Origin: {page.GetLeftPart(UriPartial.Authority)}");
    }

    private void HandlePreviewKey(int key)
    {
        if (key is 78 or 83 or 87 && preview.Mode == "model")
        {
            Send(new { type = "modelKey", key }, "preview");
            return;
        }
        int flag = key switch { 82 => 1, 71 => 2, 66 => 4, 65 => 8, _ => 0 };
        if (flag == 0 || preview.Mode != "image" || currentAsset == null) return;
        try
        {
            int mask = textureMask ^ flag;
            preview = MakePreview(currentAsset.Asset, mask);
            textureMask = mask;
            previewRevision++;
            SendPreview();
        }
        catch (Exception ex) { Logger.Warning(ex.Message); }
    }

    private void CopyPreviewImage()
    {
        if (preview.Mode != "image") return;
        using var image = new MemoryStream(preview.Bytes, false);
        Clipboard.SetImage(BitmapFrame.Create(image, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad));
    }

    private PreviewContent OpenAudio(AudioClip clip)
    {
        var bytes = clip.m_AudioData.GetData();
        if (bytes is not { Length: > 0 }) return EmptyPreview;
        if (fmod == null)
        {
            AudioResult(FMOD.Factory.System_Create(out fmod));
            AudioResult(fmod.init(2, FMOD.INITFLAGS.NORMAL, IntPtr.Zero));
        }
        var parameters = new FMOD.CREATESOUNDEXINFO { cbsize = Marshal.SizeOf<FMOD.CREATESOUNDEXINFO>(), length = (uint)bytes.Length };
        AudioResult(fmod.createSound(bytes, FMOD.MODE.OPENMEMORY | AudioLoopMode(), ref parameters, out audioFile));
        playableSound = audioFile;
        if (audioFile.getNumSubSounds(out int count) == FMOD.RESULT.OK && count > 0 &&
            audioFile.getSubSound(0, out var child) == FMOD.RESULT.OK)
            playableSound = child;
        AudioResult(playableSound.getLength(out audioLength, FMOD.TIMEUNIT.MS));
        AudioResult(fmod.playSound(playableSound, null, true, out channel));
        channel.getFrequency(out audioFrequency);
        channel.setVolume(audioVolume / 100f);
        audioStatus = "Stopped";
        audioTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Background,
            (_, _) => UpdateAudio(), window.Dispatcher);
        audioTimer.Start();
        return new("audio", null, "", $"时长：{AudioTime(audioLength)}\n频率：{audioFrequency} Hz");
    }

    private FMOD.MODE AudioLoopMode() => loopAudio ? FMOD.MODE.LOOP_NORMAL : FMOD.MODE.LOOP_OFF;

    private static void AudioResult(FMOD.RESULT result)
    {
        if (result != FMOD.RESULT.OK) throw new InvalidOperationException("FMOD: " + result);
    }

    private static string AudioTime(uint milliseconds) => $"{milliseconds / 60000}:{milliseconds / 1000 % 60:00}.{milliseconds / 10 % 100:00}";

    private object ReadAudio() => new
    {
        status = audioStatus switch { "Playing" => "播放中", "Paused" => "已暂停", _ => "已停止" }, time = AudioTime(audioPosition) + " / " + AudioTime(audioLength),
        frequency = audioFrequency + " Hz", position = audioPosition, positionMax = Math.Max(1, audioLength),
        durationMs = audioLength, volume = audioVolume, volumeMax = 100, loop = loopAudio,
        pauseLabel = audioStatus == "Paused" ? "继续播放" : "暂停",
        attribution = "音频引擎由 Firelight Technologies 的 FMOD 提供。"
    };

    private void AudioCommand(string action, int value)
    {
        if (playableSound == null) return;
        switch (action)
        {
            case "play":
                channel?.stop();
                AudioResult(fmod.playSound(playableSound, null, true, out channel));
                channel.setMode(AudioLoopMode());
                channel.setVolume(audioVolume / 100f);
                if (audioPosition > 0 && audioPosition < audioLength) channel.setPosition(audioPosition, FMOD.TIMEUNIT.MS);
                AudioResult(channel.setPaused(false));
                audioStatus = "Playing";
                break;
            case "pause" when audioStatus is "Playing" or "Paused":
                bool pause = audioStatus == "Playing";
                AudioResult(channel.setPaused(pause));
                audioStatus = pause ? "Paused" : "Playing";
                break;
            case "stop":
                channel?.stop();
                channel = null;
                audioStatus = "Stopped";
                audioPosition = 0;
                break;
            case "loop":
                loopAudio = !loopAudio;
                playableSound.setMode(AudioLoopMode());
                channel?.setMode(AudioLoopMode());
                break;
            case "volume" when value is >= 0 and <= 100:
                audioVolume = value;
                channel?.setVolume(audioVolume / 100f);
                break;
            case "seek" when value >= 0 && (uint)value <= audioLength:
                audioPosition = (uint)value;
                channel?.setPosition(audioPosition, FMOD.TIMEUNIT.MS);
                break;
        }
        UpdateAudio();
    }

    private void UpdateAudio()
    {
        if (preview.Mode != "audio" || disposed) return;
        fmod?.update();
        if (audioStatus == "Playing")
        {
            if (channel?.isPlaying(out bool playing) == FMOD.RESULT.OK && playing &&
                channel.getPosition(out var position, FMOD.TIMEUNIT.MS) == FMOD.RESULT.OK)
                audioPosition = position;
            else { audioStatus = "Stopped"; audioPosition = 0; }
        }
        Send(new { type = "audioState", revision = previewRevision, audio = ReadAudio() }, "preview");
    }

    private void StopAudio()
    {
        audioTimer?.Stop();
        channel?.stop();
        channel = null;
        audioFile?.release();
        audioFile = playableSound = null;
        audioPosition = audioLength = 0;
    }

    private void DisposeAudio()
    {
        StopAudio();
        fmod?.release();
        fmod = null;
    }

    private static class ModelPreview
    {
        public static PreviewContent Encode(Mesh mesh)
        {
            if (mesh.m_VertexCount <= 0 || mesh.m_Vertices == null || mesh.m_Indices.Count < 3) return EmptyPreview;
            int stride = mesh.m_Vertices.Length / mesh.m_VertexCount;
            if (stride is not (3 or 4)) return EmptyPreview;
            int normalStride = (mesh.m_Normals?.Length ?? 0) / mesh.m_VertexCount;
            int colorStride = (mesh.m_Colors?.Length ?? 0) / mesh.m_VertexCount;
            return Write(mesh.m_VertexCount, MemoryMarshal.Cast<uint, int>(CollectionsMarshal.AsSpan(mesh.m_Indices)),
                index => Triple(mesh.m_Vertices, index * stride),
                normalStride is 3 or 4 ? index => Triple(mesh.m_Normals, index * normalStride) : null,
                colorStride is 3 or 4 ? index => Triple(mesh.m_Colors, index * colorStride) : null);
        }

        public static PreviewContent Encode(ModelConverter model)
        {
            var vertices = model.MeshList.SelectMany(mesh => mesh.VertexList).ToArray();
            int offset = 0;
            var indices = new List<int>();
            foreach (var mesh in model.MeshList)
            {
                foreach (var submesh in mesh.SubmeshList)
                    foreach (var face in submesh.FaceList)
                        foreach (int index in face.VertexIndices) indices.Add(offset + submesh.BaseVertex + index);
                offset += mesh.VertexList.Count;
            }
            return Write(vertices.Length, CollectionsMarshal.AsSpan(indices), i => (vertices[i].Vertex.X, vertices[i].Vertex.Y, vertices[i].Vertex.Z),
                i => (vertices[i].Normal.X, vertices[i].Normal.Y, vertices[i].Normal.Z),
                i => (vertices[i].Color.R, vertices[i].Color.G, vertices[i].Color.B));
        }

        private static (float, float, float) Triple(float[] input, int offset) => (input[offset], input[offset + 1], input[offset + 2]);

        private static PreviewContent Write(int count, ReadOnlySpan<int> source, Func<int, (float, float, float)> vertices,
            Func<int, (float, float, float)> normals, Func<int, (float, float, float)> colors)
        {
            bool ValidFace(int a, int b, int c) => (uint)a < (uint)count && (uint)b < (uint)count && (uint)c < (uint)count;
            int indexCount = 0;
            for (int i = 0; i <= source.Length - 3; i += 3)
                if (ValidFace(source[i], source[i + 1], source[i + 2])) indexCount += 3;
            if (indexCount == 0) return EmptyPreview;

            int attributes = 1 + (normals == null ? 0 : 1) + (colors == null ? 0 : 1);
            var bytes = GC.AllocateUninitializedArray<byte>(checked(16 + count * 3 * sizeof(float) * attributes + indexCount * sizeof(int)));
            using var stream = new MemoryStream(bytes);
            using var writer = new BinaryWriter(stream);
            writer.Write(count);
            writer.Write(indexCount);
            writer.Write(normals == null ? 0 : 1);
            writer.Write(colors == null ? 0 : 1);
            WriteArray(vertices);
            if (normals != null) WriteArray(normals);
            if (colors != null) WriteArray(colors);
            for (int i = 0; i <= source.Length - 3; i += 3)
            {
                int a = source[i], b = source[i + 1], c = source[i + 2];
                if (!ValidFace(a, b, c)) continue;
                writer.Write(a);
                writer.Write(b);
                writer.Write(c);
            }
            return new("model", bytes, "application/octet-stream",
                $"顶点：{count:N0}\n三角面：{indexCount / 3:N0}");

            void WriteArray(Func<int, (float, float, float)> read)
            {
                for (int i = 0; i < count; i++)
                {
                    var (x, y, z) = read(i);
                    writer.Write(x);
                    writer.Write(y);
                    writer.Write(z);
                }
            }
        }
    }
}

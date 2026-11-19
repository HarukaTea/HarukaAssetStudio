using System.Buffers;
using System.Buffers.Binary;
using System.CommandLine;
using System.CommandLine.Parsing;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using HarukaStudio;
using MessagePack;
using SkiaSharp;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var scratch = Path.Combine(Path.GetTempPath(), "HarukaStudio-GI-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            if (args is [var verificationMode, var block, var referenceDirectory] &&
                verificationMode is "--verify-skill-chain" or "--verify-beta-skill-chain")
            {
                SkillChainVerification.Run(block, referenceDirectory, verificationMode == "--verify-beta-skill-chain");
                return 0;
            }
            if (args is ["--verify-promotions", var promotionBlock, var promotionReference])
            {
                SkillChainVerification.RunPromotions(promotionBlock, promotionReference);
                return 0;
            }
            if (args.Length != 0)
            {
                Console.Error.WriteLine("Usage: HarukaStudio.SmokeTests [--verify-skill-chain|--verify-beta-skill-chain|--verify-promotions <25539185.blk> <JSON directory>]");
                return 2;
            }
            CheckFormatsAndMaps(scratch);
            CheckSettings();
            CheckCommandLine(scratch);
            CheckDesktopWorkspace();
            CheckBinData(scratch);
            CheckNativeLibraries();
            CheckImageExport();
            Console.WriteLine("PASS: Genshin formats, legacy maps, settings, CLI, Web desktop bindings, UnityFS, BLB3 detection, native loaders and cropped PNG export.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
        finally
        {
            ResourceMap.Clear();
            // Only this invocation's generated fixtures live in this directory.
            Directory.Delete(scratch, recursive: true);
        }
    }

    private static void CheckImageExport()
    {
        using var source = ImageExtensions.CreateBitmapFromBgra(
            [0, 0, 0, 255, 0, 0, 255, 255, 0, 0, 0, 255, 255, 0, 0, 255], 2, 2);
        using var crop = source.Crop(new SKRectI(1, 0, 2, 2));
        using var flipped = crop.FlipVertical();
        using var png = flipped.ConvertToStream(HarukaStudio.ImageFormat.Png);
        png.Position = 0;
        using var decoded = SKBitmap.Decode(png);
        Assert(decoded is { Width: 1, Height: 2 } && decoded.GetPixel(0, 0) == SKColors.Blue &&
            decoded.GetPixel(0, 1) == SKColors.Red, "PNG export changed the cropped pixels or orientation.");
    }

    private static void CheckBinData(string scratch)
    {
        const uint kaeya = 4119662698;
        byte[] json = """{"id":10000015,"nameTextMapHash":4119662698}"""u8.ToArray();
        var path = Path.Combine(scratch, "TextMapCHS.json");
        File.WriteAllText(path, """{"4119662698":"凯亚"}""");
        var index = BinDataTextMap.Load(path, "CHS");
        var raw = BinDataInspector.Inspect(json, 0x93, index);
        var encoded = BinDataInspector.Inspect(json.Select(b => (byte)(b ^ 0x93)).ToArray(), 0x93, index);
        Assert(raw.IsJson && raw.XorKey == 0 && encoded.IsJson && encoded.XorKey == 0x93 &&
            BinDataTextMap.ReadHashFields(raw.Json).Single().Hash == kaeya &&
            index.TryGet("zh-CN", kaeya, out var text) && text == "凯亚",
            "BinData must choose the validated payload and resolve its named hash.");
        Assert(!BinDataInspector.Inspect("Eff_Kaeya_IceShield_Impact_Breath"u8, 0x93).Recognized,
            "An isolated effect name must not identify a binary record.");
        Assert(BinDataInspector.Inspect([0x01, 0x7F, 0x82, 0xC9, 0xFE], 0x93) is { Recognized: false, XorKey: 0 },
            "Unknown data without field evidence must fall back to its original bytes.");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void CheckFormatsAndMaps(string scratch)
    {
        Assert(GameManager.GetGameNames().SequenceEqual(new[] { "GI" }), "Only Genshin Live should be registered.");
        var payload = Encoding.UTF8.GetBytes("Genshin UnityFS extraction fixture");
        var bundle = CreateBundle(payload);
        const int liveId = 2;
        var game = GameManager.GetGame(liveId);
        Assert(game.Name == "GI" && (int)game.Type == liveId, "Legacy game IDs must remain stable.");
        Assert(GameManager.GetGameIndex(game) == liveId, "GUI setting index must remain stable.");

        // Construct the on-disk representation independently of AssetMap serialization.
        var bytes = new ArrayBufferWriter<byte>();
        var writer = new MessagePackWriter(bytes);
        writer.WriteArrayHeader(2);
        writer.Write(liveId);
        writer.WriteArrayHeader(0);
        writer.Flush();
        var mapPath = Path.Combine(scratch, "legacy.map");
        File.WriteAllBytes(mapPath, bytes.WrittenSpan.ToArray());
        Assert(ResourceMap.FromFile(mapPath) == 1 && (int)ResourceMap.GetGameType() == liveId, "Legacy MessagePack map failed.");

        var jsonPath = Path.Combine(scratch, "legacy.json");
        const string liveJson = """{"GameType":2,"AssetEntries":[{"Name":"原神","PathID":42}]}""";
        File.WriteAllText(jsonPath, liveJson);
        Assert(ResourceMap.FromFile(jsonPath) == 1 && (int)ResourceMap.GetGameType() == liveId, "Legacy JSON map failed.");
        Assert(ResourceMap.GetEntries().Single() is { Name: "原神", PathID: 42 }, "JSON entry data was lost.");

        using var reader = new FileReader(Path.Combine(scratch, "fixture.bundle"), new MemoryStream(bundle));
        Assert(reader.FileType == FileType.BundleFile, "UnityFS was not recognized.");
        var parsed = new BundleFile(reader, game);
        Assert(parsed.fileList.Count == 1 && parsed.fileList[0].fileName == "CAB-fixture", "UnityFS directory parsing changed.");
        using var data = new MemoryStream();
        using (parsed.fileList[0].stream) parsed.fileList[0].stream.CopyTo(data);
        Assert(data.ToArray().SequenceEqual(payload), "UnityFS payload extraction changed.");

        var truncatedBlb3 = new byte[32];
        "Blb\x03"u8.CopyTo(truncatedBlb3);
        BinaryPrimitives.WriteUInt32LittleEndian(truncatedBlb3.AsSpan(4), 56);
        using var blb3Reader = new FileReader(Path.Combine(scratch, "truncated.blk"), new MemoryStream(truncatedBlb3));
        Assert(blb3Reader.FileType == FileType.Blb3File, "BLB3 was not recognized.");
        try
        {
            _ = new Blb3File(blb3Reader);
            throw new InvalidOperationException("Truncated BLB3 metadata was accepted.");
        }
        catch (InvalidDataException)
        {
        }

        var rejectedPath = Path.Combine(scratch, "unsupported.json");
        var activeEntries = ResourceMap.GetEntries();
        var output = Console.Out;
        try
        {
            Console.SetOut(TextWriter.Null);
            foreach (var id in new[] {0, 1, 3, 4, 5, 6, 7, 8, 11, 13, 999})
            {
                Assert(GameManager.GetGame((GameType)id) == null, "Removed game was registered.");
                File.WriteAllText(rejectedPath, "{\"GameType\":" + id + ",\"AssetEntries\":[]}");
                Assert(ResourceMap.FromFile(rejectedPath) == -1, "Unsupported map was accepted.");
            }
            File.WriteAllText(rejectedPath, liveJson + "{}");
            Assert(ResourceMap.FromFile(rejectedPath) == -1, "Trailing JSON content was accepted.");
            Assert(ReferenceEquals(ResourceMap.GetEntries(), activeEntries), "Rejected map replaced the active entries.");
        }
        finally
        {
            Console.SetOut(output);
        }
    }

    private static void CheckSettings()
    {
        var oldSettings = "{\"Texture2D\":{\"Item1\":true,\"Item2\":false},\"NapAssetBundleIndexAsset\":{\"Item1\":true,\"Item2\":true}}";
        var parsed = TypeFlags.ParseTypes(oldSettings);
        Assert(parsed.Count == 1 && parsed[ClassIDType.Texture2D] == (true, false), "Supported preferences were lost during migration.");
        var settings = typeof(HarukaStudio.Desktop.AssetItem).Assembly.GetType("HarukaStudio.Desktop.Properties.Settings", throwOnError: true);
        var defaultValue = settings.GetProperty("selectedGame").GetCustomAttribute<System.Configuration.DefaultSettingValueAttribute>();
        Assert(defaultValue?.Value == "2", "New GUI settings must default to Genshin Live.");
    }

    private static void CheckCommandLine(string scratch)
    {
        var command = HarukaStudio.CLI.CommandLine.RegisterOptions();
        var gameOption = command.Options.OfType<Option<string>>().Single(x => x.Name.TrimStart('-') == "game");
        var input = Path.Combine(scratch, "input.bundle");
        File.WriteAllBytes(input, [0]);
        var output = Path.Combine(scratch, "export");
        var result = CommandLineParser.Parse(command, [input, output], new ParserConfiguration());
        Assert(result.Errors.Count == 0 && result.GetValue(gameOption) == "GI", "CLI default must be Genshin Live.");
        foreach (var game in GameManager.GetGameNames())
        {
            var accepted = CommandLineParser.Parse(command, [input, output, "--game", game], new ParserConfiguration());
            Assert(accepted.Errors.Count == 0, "Retained CLI format rejected: " + game);
        }
        foreach (var game in new[] { "GI_Pack", "GI_CB1", "GI_CB2", "GI_CB3", "GI_CB3Pre", "Normal", "UnityCN", "BH3", "SR", "ZZZ", "AFKJourney" })
        {
            var rejected = CommandLineParser.Parse(command, [input, output, "--game", game], new ParserConfiguration());
            Assert(rejected.Errors.Count > 0, "Removed CLI game accepted: " + game);
        }
    }

    private static void CheckDesktopWorkspace()
    {
        var assembly = typeof(HarukaStudio.Desktop.AssetItem).Assembly;
        Assert(assembly.GetReferencedAssemblies().All(x => x.Name != "System.Windows.Forms" &&
            x.Name != "Microsoft.Web.WebView2.WinForms"), "Desktop workspace still depends on WinForms.");
        Assert(File.Exists(Path.Combine(AppContext.BaseDirectory, "web", "index.html")),
            "The offline WebView frontend was not copied to the desktop output.");

        var workspace = assembly.GetType("HarukaStudio.Desktop.Workspace", throwOnError: true);
        const BindingFlags privateStatic = BindingFlags.Static | BindingFlags.NonPublic;
        var imageChoices = (Dictionary<string, HarukaStudio.ImageFormat>)workspace.GetField("ImageChoices", privateStatic).GetValue(null);
        Assert(imageChoices["topng"] == HarukaStudio.ImageFormat.Png, "Saved PNG export format changed.");
        var mapColumns = ((string Name, int Width)[])workspace.GetField("MapColumns", privateStatic).GetValue(null);
        Assert(mapColumns[0].Name == "名称" && mapColumns[4].Name == "类型", "Asset map column labels are not localized.");

        var versionType = assembly.GetType("HarukaStudio.Desktop.AssetIndexVersionItem", throwOnError: true);
        var cached = Activator.CreateInstance(versionType, "6.2", true);
        Assert(cached.ToString() == "6.2（已缓存）" && (string)versionType.GetProperty("Version").GetValue(cached) == "6.2",
            "Cached version labels must not alter download version identifiers.");
    }

    private static void CheckNativeLibraries()
    {
        foreach (var name in new[] { "SR", "ZZZ", "ZZZV2" })
            Assert(!File.Exists(Path.Combine(AppContext.BaseDirectory, "HarukaStudio.ACL." + name + ".dll")), "Removed DLL was packaged: " + name);
        RuntimeHelpers.RunClassConstructor(typeof(ACLLibs.ACL).TypeHandle);
        RuntimeHelpers.RunClassConstructor(typeof(ACLLibs.DBACL).TypeHandle);
    }

    private static byte[] CreateBundle(byte[] payload)
    {
        using var info = new MemoryStream();
        info.Write(new byte[16]); // Uncompressed data hash.
        WriteInt32(info, 1);
        WriteInt32(info, payload.Length);
        WriteInt32(info, payload.Length);
        info.Write([0, 0]); // Uncompressed block flags.
        WriteInt32(info, 1);
        WriteInt64(info, 0);
        WriteInt64(info, payload.Length);
        WriteInt32(info, 0);
        WriteString(info, "CAB-fixture");

        using var bundle = new MemoryStream();
        WriteString(bundle, "UnityFS");
        WriteInt32(bundle, 6);
        WriteString(bundle, "5.x.x");
        WriteString(bundle, "2017.4.30f1");
        WriteInt64(bundle, bundle.Position + 20 + info.Length + payload.Length);
        WriteInt32(bundle, (int)info.Length);
        WriteInt32(bundle, (int)info.Length);
        WriteInt32(bundle, 0x40); // Combined block info and directory.
        info.Position = 0;
        info.CopyTo(bundle);
        bundle.Write(payload);
        return bundle.ToArray();
    }

    private static void WriteString(Stream stream, string text)
    {
        stream.Write(Encoding.UTF8.GetBytes(text));
        stream.WriteByte(0);
    }
    private static void WriteInt32(Stream stream, int value)
    {
        Span<byte> data = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(data, value);
        stream.Write(data);
    }
    private static void WriteInt64(Stream stream, long value)
    {
        Span<byte> data = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(data, value);
        stream.Write(data);
    }
}

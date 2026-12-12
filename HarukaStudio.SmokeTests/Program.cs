using System.Buffers;
using System.Buffers.Binary;
using System.CommandLine;
using System.CommandLine.Parsing;
using System.IO.Compression;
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
            CheckNormalUnity(scratch);
            CheckPlanetClip();
            CheckArchiveInputs(scratch);
            CheckDuplicateAssetNames(scratch);
            CheckMapFailureRecovery(scratch);
            CheckSettings();
            CheckCommandLine(scratch);
            CheckDesktopWorkspace();
            CheckBinData(scratch);
            CheckNativeLibraries();
            CheckImageExport();
            CheckStreamedExport(scratch);
            Console.WriteLine("PASS: Standard Unity, Genshin and Petit Planet formats, asset maps, settings, CLI, WebView2 desktop assets, MCP menu defaults, UnityFS, BLB3 detection, native loaders and cropped PNG export.");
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

    private static void CheckArchiveInputs(string scratch)
    {
        byte[] WebData(byte value)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            var signature = "UnityWebData1.0\0"u8;
            var name = "shared.resS"u8;
            int headerEnd = signature.Length + 16 + name.Length;
            writer.Write(signature);
            writer.Write(headerEnd);
            writer.Write(headerEnd);
            writer.Write(1);
            writer.Write(name.Length);
            writer.Write(name);
            writer.Write(value);
            return stream.ToArray();
        }

        var first = WebData(11);
        using var input = new EndianBinaryReader(new MemoryStream(first));
        var unpack = Path.Combine(scratch, "unpacked-web");
        Assert(StreamFile.ExtractAll(unpack, new WebFile(input).fileList) == 1 &&
            File.ReadAllBytes(Path.Combine(unpack, "shared.resS")).SequenceEqual(new byte[] { 11 }), "UnityWebData extraction changed the payload.");

        var zipPath = Path.Combine(scratch, "split.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            foreach (var (folder, bytes) in new[] { ("A", first), ("B", WebData(22)) })
            {
                int middle = bytes.Length / 2;
                using (var tail = zip.CreateEntry(folder + "/data.web.split1").Open()) tail.Write(bytes.AsSpan(middle));
                using (var head = zip.CreateEntry(folder + "/data.web.split0").Open()) head.Write(bytes.AsSpan(0, middle));
            }
        }

        var manager = new AssetsManager { Game = GameManager.GetGame(GameType.GI) };
        try
        {
            int errors = Logger.ErrorCount;
            manager.LoadFiles(zipPath);
            Assert(manager.ResourceFileCount == 2 && Logger.ErrorCount == errors, "ZIP fragments were skipped or loaded twice.");
            foreach (var (folder, expected) in new[] { ("B", (byte)22), ("A", (byte)11) })
            {
                var owner = (SerializedFile)RuntimeHelpers.GetUninitializedObject(typeof(SerializedFile));
                owner.fullName = Path.Combine(zipPath, folder, "data.web", "scene.assets");
                owner.assetsManager = manager;
                Assert(new ResourceReader("shared.resS", owner, 0, 1).GetData()[0] == expected,
                    "External resource came from a different archive entry.");
            }
        }
        finally { manager.Clear(); }
    }

    private static void CheckDuplicateAssetNames(string scratch)
    {
        var path = Path.Combine(scratch, "duplicates.zip");
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            foreach (var member in new[] { "A/shared.assets", "B/shared.assets" })
            {
                using var stream = archive.CreateEntry(member).Open();
                // Version 1 header followed by empty little-endian metadata.
                foreach (var field in new[] { 16, 32, 1, 16 }) WriteInt32(stream, field);
                stream.Write(new byte[16]);
            }
        }
        var manager = new AssetsManager { Game = GameManager.GetGame(GameType.GI) };
        try
        {
            manager.LoadFiles(path);
            Assert(manager.assetsFileList.Count == 2, "A same-named archive member was dropped.");
            var a = manager.assetsFileList[0];
            var b = manager.assetsFileList[1];
            Assert(a.GetSourceExportDirectory(scratch) != b.GetSourceExportDirectory(scratch),
                "By-source export combined two different archive members.");
            var first = new MiHoYoBinData([1]) { assetsFile = a, m_PathID = 1 };
            var second = new MiHoYoBinData([2]) { assetsFile = b, m_PathID = 1 };
            a.AddObject(first);
            b.AddObject(second);
            var pointer = new PPtr<MiHoYoBinData>(0, 1, a);
            pointer.Set(second);
            Assert(pointer.m_FileID > 0 && pointer.Cast<MiHoYoBinData>().TryGet(out var found) && found == second,
                "Cross-file reference resolved to a same-named owner.");
            var filter = new AssetsManager.AssetFilterDataItem { Source = path, ArchiveEntry = "B/shared.assets", PathID = 1, Type = second.type };
            manager.FilterData.Items.Add(filter);
            var matches = manager.FilterData.CreateMatcher();
            Assert(!matches(first) && matches(second), "Map selection lost the archive member identity.");
        }
        finally { manager.Clear(); }

        var loose = Path.Combine(scratch, "unused.resS");
        File.WriteAllBytes(loose, [1, 2, 3, 4]);
        manager.LoadFiles(loose);
        using var exclusive = File.Open(loose, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        manager.Clear();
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

    private static void CheckStreamedExport(string scratch)
    {
        var path = Path.Combine(scratch, "clip.mp4");
        byte[] sample = [1, 2, 3, 4];
        using var reader = new BinaryReader(new MemoryStream(sample));
        var truncated = new ResourceReader(reader, 1, sample.Length);
        try
        {
            truncated.WriteData(path);
            throw new InvalidOperationException("Truncated streamed export reported success.");
        }
        catch (EndOfStreamException) { }
        Assert(!File.Exists(path), "Truncated streamed export left an incomplete file.");
        new ResourceReader(reader, 0, sample.Length).WriteData(path);
        Assert(File.ReadAllBytes(path).SequenceEqual(sample), "Retry lost streamed payload bytes.");

        var file = (SerializedFile)RuntimeHelpers.GetUninitializedObject(typeof(SerializedFile));
        file.header = new SerializedFileHeader();
        file.m_TargetPlatform = BuildTarget.StandaloneWindows64;
        var info = new ObjectInfo { byteStart = 1, byteSize = 4, classID = (int)ClassIDType.TextAsset };
        using var source = new MemoryStream();
        source.Write(sample);
        using var objectReader = new ObjectReader(new EndianBinaryReader(source), file, info, GameManager.GetGame(GameType.GI));
        var asset = new HarukaStudio.Object(objectReader);
        source.Position = 2;
        var folder = Directory.CreateDirectory(Path.Combine(scratch, "raw")).FullName;
        var rawPath = Path.Combine(folder, "asset.dat");
        try
        {
            asset.WriteRawData(rawPath);
            throw new InvalidOperationException("Truncated raw object reported success.");
        }
        catch (EndOfStreamException) { }
        Assert(source.Position == 2 && !Directory.EnumerateFiles(folder).Any(), "Failed raw export changed position or left a file.");
        source.Position = source.Length;
        source.Write([5, 6]);
        source.Position = 2;
        asset.WriteRawData(rawPath);
        Assert(source.Position == 2 && File.ReadAllBytes(rawPath).SequenceEqual(new byte[] { 2, 3, 4, 5 }),
            "Raw export retry lost its object boundary or reader position.");

        var unpacked = Path.Combine(scratch, "unpacked");
        var entry = new StreamFile { path = "entry.bin", stream = new InterruptedCopy() };
        try
        {
            StreamFile.ExtractAll(unpacked, [entry]);
            throw new InvalidOperationException("Interrupted unpack reported success.");
        }
        catch (IOException) { }
        Assert(!Directory.EnumerateFileSystemEntries(unpacked).Any(), "Interrupted unpack left a partial file.");
        entry.stream = new MemoryStream(sample);
        Assert(StreamFile.ExtractAll(unpacked, [entry]) == 1, "Unpack retry skipped the entry.");
        entry.stream = new InterruptedCopy();
        Assert(StreamFile.ExtractAll(unpacked, [entry]) == 0 && File.ReadAllBytes(Path.Combine(unpacked, entry.path)).SequenceEqual(sample),
            "Unpacking over a completed entry changed its contents.");
    }

    private sealed class InterruptedCopy : MemoryStream
    {
        public override void CopyTo(Stream destination, int bufferSize)
        {
            destination.WriteByte(123);
            throw new IOException("Simulated source read failure.");
        }
    }

    private static void CheckBinData(string scratch)
    {
        const uint kaeya = 4119662698;
        byte[] json = """{"id":10000015,"nameTextMapHash":4119662698}"""u8.ToArray();
        var path = Path.Combine(scratch, "TextMapCHS.json");
        File.WriteAllText(path, """{"4119662698":"凯亚"}""");
        var medium = Path.Combine(scratch, "TextMap_MediumCHS.json");
        File.WriteAllText(medium, """{"3429938205":"霜袭"}""");
        var workspace = typeof(HarukaStudio.Desktop.AssetItem).Assembly.GetType("HarukaStudio.Desktop.Workspace", throwOnError: true);
        var instance = Activator.CreateInstance(workspace, [new System.Windows.Window(), null, false]);
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        var import = (Task)workspace.GetMethod("LoadTextMap", fields).Invoke(instance, [new[] { path, medium }, false]);
        import.GetAwaiter().GetResult();
        var index = (BinDataTextMap)workspace.GetField("textMap", fields).GetValue(instance);
        Assert(index?.Count == 2 && index.TryGet("CHS", 3429938205, out var skill) && skill == "霜袭",
            "Desktop import did not load both user-supplied TextMap volumes.");
        var raw = BinDataInspector.Inspect(json, 0x93, index);
        var encoded = BinDataInspector.Inspect(json.Select(b => (byte)(b ^ 0x93)).ToArray(), 0x93, index);
        Assert(raw.IsJson && raw.XorKey == 0 && encoded.IsJson && encoded.XorKey == 0x93 &&
            BinDataTextMap.ReadHashFields(raw.Json).Single().Hash == kaeya &&
            index.TryGet("zh-CN", kaeya, out var text) && text == "凯亚",
            "BinData must choose the validated payload and resolve its named hash.");
        var previous = (MiHoYoBinData.Encrypted, MiHoYoBinData.Key);
        try
        {
            MiHoYoBinData.Encrypted = true;
            MiHoYoBinData.Key = 0x93;
            foreach (var scalar in new[] { "42", "null", "true", "\"text\"" })
            {
                var bytes = Encoding.UTF8.GetBytes(scalar);
                var encrypted = bytes.Select(b => (byte)(b ^ 0x93)).ToArray();
                Assert(new MiHoYoBinData(bytes).Dump() as string == scalar &&
                    new MiHoYoBinData(encrypted).Dump() as string == scalar,
                    "Plain and encrypted JSON scalars must export as complete JSON values.");
            }
        }
        finally { (MiHoYoBinData.Encrypted, MiHoYoBinData.Key) = previous; }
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
        Assert(GameManager.GetGameNames().ToHashSet().SetEquals(["GI", "Normal", "Planet"]), "Unexpected registered formats.");
        Assert(GameManager.GetGame(74).Type == GameType.Planet, "Planet AssetMap ID must match upstream.");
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
        const string liveJson = """{"GameType":2,"AssetEntries":[{"Name":"原神","PathID":42,"Source":"legacy.blk"}]}""";
        File.WriteAllText(jsonPath, liveJson);
        Assert(ResourceMap.FromFile(jsonPath) == 1 && (int)ResourceMap.GetGameType() == liveId, "Legacy JSON map failed.");
        Assert(ResourceMap.GetEntries().Single() is { Name: "原神", PathID: 42 }, "JSON entry data was lost.");

        string[] ReadJsonSources() => AssetsHelper.ParseAssetMap(jsonPath, ExportListType.JSON, [], [], []);
        var entryJson = """[{"Name":"原神","Source":"sample.blk","PathID":42}]""";
        File.WriteAllText(jsonPath, $$"""{"GameType":"GI","AssetEntries":{{entryJson}}}""");
        Assert(ReadJsonSources().SequenceEqual(["sample.blk"]), "CLI cannot reload the exported JSON map format.");
        File.WriteAllText(jsonPath, entryJson);
        Assert(ReadJsonSources().SequenceEqual(["sample.blk"]), "Legacy CLI JSON array map failed.");
        Assert(StringCache.Count == 0, "CLI JSON reads retained a path cache.");

        var xmlPath = Path.Combine(scratch, "selection.xml");
        File.WriteAllText(xmlPath, "<Assets/>");
        Assert(!AssetsHelper.ReadAssetMapEntries(xmlPath, ExportListType.XML, [], [], []).Any(), "Empty XML map failed.");
        File.WriteAllText(xmlPath, """
            <Assets><Asset><Name>A &amp; B</Name><Container>Art &amp; Audio</Container><Type>Mesh</Type>
            <PathID>42</PathID><Source>A &amp; B.blk</Source></Asset></Assets>
            """);
        var xmlEntry = AssetsHelper.ReadAssetMapEntries(xmlPath, ExportListType.XML, [], [new("^A & B$")], [new("^Art & Audio$")]).Single();
        Assert(xmlEntry is { Source: "A & B.blk", PathID: 42, Type: ClassIDType.Mesh, Offset: -1 }, "Legacy XML selection lost its identity.");

        var split = Path.Combine(scratch, "fixture.bundle");
        File.WriteAllBytes(split + ".split0", bundle[..20]);
        File.WriteAllBytes(split + ".split2", bundle[40..]);
        try { ImportHelper.MergeSplitAssets(scratch); }
        catch (FileNotFoundException) { }
        Assert(!File.Exists(split), "An incomplete split set published a truncated file.");
        File.WriteAllBytes(split + ".split1", bundle[20..40]);
        File.WriteAllBytes(split, bundle[..20]); // Truncated output from an older release.
        ImportHelper.MergeSplitAssets(scratch);
        Assert(File.ReadAllBytes(split).SequenceEqual(bundle), "Retry with complete parts did not recover the bundle.");
        var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bundle));
        Assert(File.ReadLines(split + ".split.sha256").First() == digest, "Split marker does not match the published data.");
        var replacement = bundle[..20];
        replacement[^1] ^= 1;
        File.WriteAllBytes(split + ".split0", replacement);
        ImportHelper.MergeSplitAssets(scratch);
        Assert(File.ReadAllBytes(split).SequenceEqual(replacement.Concat(bundle[20..])), "Equal-length split update used stale bytes.");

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
            foreach (var id in new[] {1, 3, 4, 5, 6, 7, 8, 11, 13, 17, 999})
            {
                Assert(GameManager.GetGame((GameType)id) == null, "Removed game was registered.");
                File.WriteAllText(rejectedPath, "{\"GameType\":" + id + ",\"AssetEntries\":[]}");
                Assert(ResourceMap.FromFile(rejectedPath) == -1, "Unsupported map was accepted.");
            }
            File.WriteAllText(rejectedPath, """{"AssetEntries":[]}""");
            Assert(ResourceMap.FromFile(rejectedPath) == -1, "An absent GameType was interpreted as Normal.");
            File.WriteAllText(rejectedPath, liveJson + "{}");
            Assert(ResourceMap.FromFile(rejectedPath) == -1, "Trailing JSON content was accepted.");
            Assert(ReferenceEquals(ResourceMap.GetEntries(), activeEntries), "Rejected map replaced the active entries.");
            Assert(StringCache.Count == 0, "Rejected map retained a path cache.");
        }
        finally
        {
            Console.SetOut(output);
        }
    }

    private static void CheckNormalUnity(string scratch)
    {
        var game = GameManager.GetGame(0);
        Assert(game.Name == "Normal" && game is not Blk, "Normal must use a standard Unity reader.");
        var script = "normal unity"u8.ToArray();
        const string name = "Note";
        using var file = new MemoryStream();
        using var writer = new BinaryWriter(file);
        writer.Write(new byte[20]); // Reserve the serialized file header.
        WriteString(file, "2017.4.30f1");
        writer.Write((int)BuildTarget.NoTarget); // Editor asset with prefab pointers.
        writer.Write(false); // No type tree.
        writer.Write(1);
        writer.Write((int)ClassIDType.TextAsset);
        writer.Write(false);
        writer.Write((short)-1);
        writer.Write(new byte[16]); // Type hash.
        writer.Write(1); // One object.
        while (file.Position % 4 != 0) writer.Write((byte)0);
        writer.Write(42L);
        writer.Write(0); // Object offset relative to data.
        writer.Write(28 + 4 + name.Length + 4 + script.Length);
        writer.Write(0); // Type index.
        writer.Write(0); // Script references.
        writer.Write(0); // External files.
        writer.Write((byte)0); // User information.
        int metadataSize = (int)file.Position - 20;
        while (file.Position % 16 != 0) writer.Write((byte)0);
        int dataOffset = (int)file.Position;
        writer.Write(new byte[28]); // Hide flags and two null prefab pointers.
        writer.Write(name.Length);
        writer.Write(Encoding.UTF8.GetBytes(name));
        writer.Write(script.Length);
        writer.Write(script);
        file.Position = 0;
        WriteInt32(file, metadataSize);
        WriteInt32(file, (int)file.Length);
        WriteInt32(file, 17);
        WriteInt32(file, dataOffset);

        var bundle = Path.Combine(scratch, "normal.bundle");
        File.WriteAllBytes(bundle, CreateBundle(file.ToArray()));
        var manager = new AssetsManager { Game = game };
        try
        {
            manager.LoadFiles(bundle);
            var asset = (TextAsset)manager.assetsFileList.Single().Objects.Single();
            Assert(asset.platform == BuildTarget.NoTarget && asset.Name == name && asset.m_Script.SequenceEqual(script),
                "Standard Unity editor TextAsset lost its name or payload.");
        }
        finally { manager.Clear(); }

        AssetsHelper.BuildAssetMap([bundle], "normal", game, scratch, ExportListType.JSON | ExportListType.MessagePack).GetAwaiter().GetResult();
        foreach (var ext in new[] { "json", "map" })
        {
            var path = Path.Combine(scratch, "normal." + ext);
            Assert(ResourceMap.FromFile(path) == 1 && ResourceMap.GetGameType() == GameType.Normal &&
                ResourceMap.GetEntries().Single() is { Name: name, PathID: 42, Type: ClassIDType.TextAsset },
                "Standard Unity AssetMap round trip failed for " + ext);
        }
    }

    private static void CheckPlanetClip()
    {
        // Real Planet clips can populate both ACL vectors between the constant curves and timing.
        byte[] bytes = [0,0,0,0, 0,0,0,0, // Streamed clip, including the two UInt16 counts.
            0,0,0,0, 0,0,0,0, 0,0,0,0, 0,0,0,0, 0,0,0,0, // Dense clip.
            0,0,0,0, // No constant curves.
            3,0,0,0, 1,2,3,0, 7,0,0,0, 2,0,0,0, 4,5,0,0, 0,0,128,63];
        var file = (SerializedFile)RuntimeHelpers.GetUninitializedObject(typeof(SerializedFile));
        file.header = new SerializedFileHeader();
        file.version = [2022, 3, 43];
        using var source = new EndianBinaryReader(new MemoryStream(bytes), EndianType.LittleEndian);
        using var reader = new ObjectReader(source, file, new ObjectInfo { byteSize = (uint)bytes.Length }, GameManager.GetGame(GameType.Planet));
        var clip = (PlanetACLClip)new Clip(reader).m_ACLClip;
        Assert(clip.CurveCount == 7 && clip.m_ClipData.AsSpan().SequenceEqual(new byte[] { 1, 2, 3 }) &&
            clip.m_DatabaseData.AsSpan().SequenceEqual(new byte[] { 4, 5 }) && reader.ReadSingle() == 1f,
            "Planet ACL vectors displaced the muscle clip timing.");
    }

    private static void CheckMapFailureRecovery(string scratch)
    {
        var xml = Path.Combine(scratch, "prior.xml");
        var json = Path.Combine(scratch, "prior.json");
        File.WriteAllText(xml, "original XML");
        File.WriteAllText(json, "original JSON");
        using (File.Open(json, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            try
            {
                AssetsHelper.BuildAssetMap([], "prior", GameManager.GetGame(GameType.GI), scratch,
                    ExportListType.XML | ExportListType.JSON).GetAwaiter().GetResult();
                throw new InvalidOperationException("Publishing a locked map unexpectedly succeeded.");
            }
            catch (IOException) { }
            Assert(File.ReadAllText(xml) == "original XML" && File.ReadAllText(json) == "original JSON",
                "Partial publication replaced an existing map.");
        }

        var index = Path.Combine(scratch, "index.json");
        File.WriteAllText(index, """{"Assets":{"1":{"Id":10}},"SubAssets":{"1":[{"PathHashLast":20,"Name":"asset.bytes"}]}}""");
        Assert(ResourceIndex.TryLoad(index), "Valid AssetIndex rejected.");
        File.WriteAllText(index, "{");
        Assert(!ResourceIndex.TryLoad(index) && ResourceIndex.GetContainer(10, 20) == "asset.bytes",
            "A failed AssetIndex load replaced the active lookup.");
        ResourceIndex.Clear();
    }

    private static void CheckSettings()
    {
        var oldSettings = "{\"Texture2D\":{\"Item1\":true,\"Item2\":false},\"NapAssetBundleIndexAsset\":{\"Item1\":true,\"Item2\":true}}";
        var parsed = TypeFlags.ParseTypes(oldSettings);
        Assert(parsed.Count == 1 && parsed[ClassIDType.Texture2D] == (true, false), "Supported preferences were lost during migration.");
        var settings = typeof(HarukaStudio.Desktop.AssetItem).Assembly.GetType("HarukaStudio.Desktop.Properties.Settings", throwOnError: true);
        var defaultValue = settings.GetProperty("selectedGame").GetCustomAttribute<System.Configuration.DefaultSettingValueAttribute>();
        Assert(defaultValue?.Value == "2", "New GUI settings must default to Genshin Live.");

        var preferences = (System.Configuration.ApplicationSettingsBase)settings.GetProperty("Default").GetValue(null);
        var previous = preferences["selectedGame"];
        var workspace = settings.Assembly.GetType("HarukaStudio.Desktop.Workspace", throwOnError: true);
        var instance = Activator.CreateInstance(workspace, [new System.Windows.Window(), null, false]);
        const BindingFlags methods = BindingFlags.Instance | BindingFlags.NonPublic;
        int? savedGame = null;
        void CaptureSave(object sender, System.ComponentModel.CancelEventArgs args)
        {
            savedGame = (int)preferences["selectedGame"];
            args.Cancel = true; // Exercise the menu without writing the user's settings.
        }
        preferences.SettingsSaving += CaptureSave;
        try
        {
            foreach (var (saved, expected) in new[] { (0, "Normal"), (2, "GI"), (74, "Planet"), (999, "GI") })
            {
                preferences["selectedGame"] = saved;
                workspace.GetMethod("ApplySettings", methods).Invoke(instance, null);
                var menus = System.Text.Json.JsonSerializer.SerializeToElement(workspace.GetMethod("GetMenus", methods).Invoke(instance, null));
                var mcp = menus.EnumerateArray().Single(menu => menu.GetProperty("id").GetString() == "mcp");
                var mcpItems = mcp.GetProperty("children").EnumerateArray().ToDictionary(item => item.GetProperty("id").GetString());
                Assert(!mcpItems["mcpToggle"].GetProperty("checked").GetBoolean() &&
                    !mcpItems["mcpConfig"].GetProperty("enabled").GetBoolean() && !mcpItems["mcpExport"].GetProperty("enabled").GetBoolean(),
                    "Desktop MCP must be off until the current window enables it.");
                var options = menus.EnumerateArray().Single(menu => menu.GetProperty("id").GetString() == "options");
                var formats = options.GetProperty("children").EnumerateArray().Single(menu => menu.GetProperty("id").GetString() == "game");
                var active = formats.GetProperty("children").EnumerateArray().Single(menu => menu.GetProperty("checked").GetBoolean());
                Assert(active.GetProperty("id").GetString() == "game:" + expected,
                    "Desktop format menu ignored the saved profile or the GI fallback.");
            }
            var select = workspace.GetMethod("InvokeMenu", methods);
            foreach (var format in new[] { GameType.Normal, GameType.Planet, GameType.GI })
            {
                ((Task)select.Invoke(instance, ["game:" + format, ""])).GetAwaiter().GetResult();
                Assert(savedGame == (int)format, "Changing the desktop format did not save the new selection.");
            }
        }
        finally
        {
            preferences.SettingsSaving -= CaptureSave;
            preferences["selectedGame"] = previous;
        }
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
        Assert(command.Parse([input, output, "--types", "textasset:Parse", "VideoClip"]).Errors.Count == 0,
            "CLI rejected valid case-insensitive type filters.");
        foreach (var invalid in new[] { "TextAset", "TextAsset:Invalid", "TextAsset:Both:extra" })
            Assert(command.Parse([input, output, "--types", "VideoClip", invalid]).Errors.Count > 0,
                $"CLI accepted invalid type filter {invalid}.");
        var regexFile = Path.Combine(scratch, "names.txt");
        File.WriteAllText(regexFile, "^valid$\n[");
        var badFilter = CommandLineParser.Parse(command, [input, output, "--names", regexFile], new ParserConfiguration());
        Assert(badFilter.Errors.Any(error => error.Message.Contains(regexFile + "(2)")), "Invalid regex file lost the offending line.");
        foreach (var game in GameManager.GetGameNames())
        {
            var accepted = CommandLineParser.Parse(command, [input, output, "--game", game], new ParserConfiguration());
            Assert(accepted.Errors.Count == 0, "Retained CLI format rejected: " + game);
        }
        foreach (var game in new[] { "GI_Pack", "GI_CB1", "GI_CB2", "GI_CB3", "GI_CB3Pre", "UnityCN", "BH3", "SR", "ZZZ", "AFKJourney" })
        {
            var rejected = CommandLineParser.Parse(command, [input, output, "--game", game], new ParserConfiguration());
            Assert(rejected.Errors.Count > 0, "Removed CLI game accepted: " + game);
        }
    }

    private static void CheckDesktopWorkspace()
    {
        var assembly = typeof(HarukaStudio.Desktop.AssetItem).Assembly;
        var references = assembly.GetReferencedAssemblies();
        Assert(references.Any(x => x.Name == "Microsoft.Web.WebView2.Wpf") &&
            references.All(x => x.Name != "System.Windows.Forms" && x.Name != "Microsoft.Web.WebView2.WinForms"),
            "Desktop workspace must use the WPF WebView2 host.");
        var web = Path.Combine(AppContext.BaseDirectory, "web");
        Assert(File.Exists(Path.Combine(web, "index.html")) &&
            File.Exists(Path.Combine(web, "fonts", "DreamHanSansSC-W17.ttf")) &&
            Directory.EnumerateFiles(Path.Combine(web, "assets"), "*.js").Any(),
            "Missing offline WebView2 frontend assets or bundled desktop font.");

        var workspace = assembly.GetType("HarukaStudio.Desktop.Workspace", throwOnError: true);
        var comparison = workspace.GetNestedType("MapComparison", BindingFlags.NonPublic);
        var compare = comparison.GetMethod("Create");
        var a = new AssetEntry { Name = "same", PathID = 1, Hash = "first", ArchiveEntry = "A/shared.assets" };
        var b = a with { Hash = "second", ArchiveEntry = "B/shared.assets" };
        var swapped = compare.Invoke(null, [new List<AssetEntry> { a, b },
            new List<AssetEntry> { b with { Hash = a.Hash }, a with { Hash = b.Hash } }]);
        var changed = (List<AssetEntry>)comparison.GetProperty("Changed").GetValue(swapped);
        Assert(changed.SequenceEqual([a, b]), "Swapped archive member payloads disappeared from the comparison.");
        var oldClip = a with { Type = ClassIDType.VideoClip, ArchiveEntry = null };
        var newClip = oldClip with { Hash = "video:first:bytes", ArchiveEntry = a.ArchiveEntry };
        var legacy = compare.Invoke(null, [new List<AssetEntry> { oldClip }, new List<AssetEntry> { newClip }]);
        Assert((int)comparison.GetProperty("Unverified").GetValue(legacy) == 1, "Legacy video hash was treated as comparable.");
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

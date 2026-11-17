using System.Buffers;
using System.Buffers.Binary;
using System.CommandLine;
using System.CommandLine.Parsing;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using AnimeStudio;
using MessagePack;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        var scratch = Path.Combine(Path.GetTempPath(), "AnimeStudio-GI-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            CheckFormatsAndMaps(scratch);
            CheckSettings();
            CheckCommandLine(scratch);
            CheckVersionSelector();
            CheckLocalizedControls();
            CheckNativeLibraries();
            Console.WriteLine("PASS: Genshin formats, legacy maps, settings, CLI, Chinese UI bindings, UnityFS and native loaders.");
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

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void CheckFormatsAndMaps(string scratch)
    {
        string[] names = ["GI", "GI_Pack", "GI_CB1", "GI_CB2", "GI_CB3", "GI_CB3Pre"];
        Assert(GameManager.GetGameNames().SequenceEqual(names), "The supported format list changed.");
        var payload = Encoding.UTF8.GetBytes("Genshin UnityFS extraction fixture");
        var bundle = CreateBundle(payload);
        for (var i = 0; i < names.Length; i++)
        {
            var id = i + 2;
            var game = GameManager.GetGame(id);
            Assert(game.Name == names[i] && (int)game.Type == id, "Legacy game IDs must remain stable.");
            Assert(GameManager.GetGameIndex(game) == id, "GUI setting index must remain stable.");

            // Construct the on-disk representation independently of AssetMap serialization.
            var bytes = new ArrayBufferWriter<byte>();
            var writer = new MessagePackWriter(bytes);
            writer.WriteArrayHeader(2);
            writer.Write(id);
            writer.WriteArrayHeader(0);
            writer.Flush();
            var mapPath = Path.Combine(scratch, "legacy.map");
            File.WriteAllBytes(mapPath, bytes.WrittenSpan.ToArray());
            Assert(ResourceMap.FromFile(mapPath) == 1 && (int)ResourceMap.GetGameType() == id, "Legacy MessagePack map failed.");

            var jsonPath = Path.Combine(scratch, "legacy.json");
            File.WriteAllText(jsonPath, "{\"GameType\":" + id + ",\"AssetEntries\":[]}");
            Assert(ResourceMap.FromFile(jsonPath) == 1 && (int)ResourceMap.GetGameType() == id, "Legacy JSON map failed.");

            using var reader = new FileReader(Path.Combine(scratch, "fixture.bundle"), new MemoryStream(bundle));
            Assert(reader.FileType == FileType.BundleFile, "UnityFS was not recognized.");
            var parsed = new BundleFile(reader, game);
            Assert(parsed.fileList.Count == 1 && parsed.fileList[0].fileName == "CAB-fixture", "UnityFS directory parsing changed.");
            using var data = new MemoryStream();
            using (parsed.fileList[0].stream) parsed.fileList[0].stream.CopyTo(data);
            Assert(data.ToArray().SequenceEqual(payload), "UnityFS payload extraction changed.");
        }

        foreach (var id in new[] {0, 1, 8, 11, 13, 999})
        {
            Assert(GameManager.GetGame((GameType)id) == null, "Removed game was registered.");
            var path = Path.Combine(scratch, "unsupported.json");
            File.WriteAllText(path, "{\"GameType\":" + id + ",\"AssetEntries\":[]}");
            var active = ResourceMap.GetGameType();
            var output = Console.Out;
            try
            {
                Console.SetOut(TextWriter.Null); // Rejection is expected; suppress the parser's diagnostic.
                Assert(ResourceMap.FromFile(path) == -1, "Unsupported map was accepted.");
            }
            finally
            {
                Console.SetOut(output);
            }
            Assert(ResourceMap.GetGameType() == active, "Rejected map replaced the active map.");
        }
    }

    private static void CheckSettings()
    {
        var oldSettings = "{\"Texture2D\":{\"Item1\":true,\"Item2\":false},\"NapAssetBundleIndexAsset\":{\"Item1\":true,\"Item2\":true}}";
        var parsed = TypeFlags.ParseTypes(oldSettings);
        Assert(parsed.Count == 1 && parsed[ClassIDType.Texture2D] == (true, false), "Supported preferences were lost during migration.");
        var settings = typeof(AnimeStudio.GUI.AssetItem).Assembly.GetType("AnimeStudio.GUI.Properties.Settings", throwOnError: true);
        var defaultValue = settings.GetProperty("selectedGame").GetCustomAttribute<System.Configuration.DefaultSettingValueAttribute>();
        Assert(defaultValue?.Value == "2", "New GUI settings must default to Genshin Live.");
    }

    private static void CheckCommandLine(string scratch)
    {
        var command = AnimeStudio.CLI.CommandLine.RegisterOptions();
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
        foreach (var game in new[] { "Normal", "UnityCN", "BH3", "SR", "ZZZ", "AFKJourney" })
        {
            var rejected = CommandLineParser.Parse(command, [input, output, "--game", game], new ParserConfiguration());
            Assert(rejected.Errors.Count > 0, "Removed CLI game accepted: " + game);
        }
    }

    private static void CheckVersionSelector()
    {
        var type = typeof(AnimeStudio.GUI.AssetItem).Assembly.GetType("AnimeStudio.GUI.GameSelector", throwOnError: true);
        using var selector = (Form)Activator.CreateInstance(type, new object[] { null });
        var field = type.GetField("versionCombo", BindingFlags.NonPublic | BindingFlags.Instance);
        var combo = (ComboBox)field.GetValue(selector);
        Assert(combo.Items.Count == 6 && ((Game)combo.SelectedItem).Type == GameType.GI, "Version selector has wrong choices or default.");
        Assert(combo.GetItemText(combo.SelectedItem) == "正式版", "The selected game is not displayed in Chinese.");
        combo.SelectedIndex = 5;
        Assert(((Game)combo.SelectedItem).Type == GameType.GI_CB3Pre, "Localization changed the selected game ID.");
    }

    private static void CheckLocalizedControls()
    {
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        var assembly = typeof(AnimeStudio.GUI.AssetItem).Assembly;
        using var options = new AnimeStudio.GUI.ExportOptions();
        var typeCombo = (ComboBox)options.GetType().GetField("typesComboBox", fields).GetValue(options);
        typeCombo.SelectedItem = ClassIDType.Texture2D;
        Assert(typeCombo.GetItemText(typeCombo.SelectedItem) == "二维贴图", "Resource types are not localized.");
        Assert((ClassIDType)typeCombo.SelectedItem == ClassIDType.Texture2D, "Localized display replaced the underlying resource type.");
        var pngButton = (RadioButton)options.GetType().GetField("topng", fields).GetValue(options);
        Assert(Enum.TryParse<AnimeStudio.ImageFormat>(pngButton.Text, out var format) && format == AnimeStudio.ImageFormat.Png,
            "Image format names must remain compatible with saved export settings.");

        var browserType = assembly.GetType("AnimeStudio.GUI.AssetBrowser", throwOnError: true);
        using var browser = (Form)Activator.CreateInstance(browserType, new object[] { null });
        var first = (List<AssetEntry>)browserType.GetField("_firstAssetEntries", fields).GetValue(browser);
        first.Add(new AssetEntry { Name = "texture_fixture", Container = "test/texture", Source = "fixture.bundle", Type = ClassIDType.Texture2D, PathID = 1 });
        first.Add(new AssetEntry { Name = "mesh_fixture", Container = "test/mesh", Source = "fixture.bundle", Type = ClassIDType.Mesh, PathID = 2 });
        browserType.GetMethod("updateDisplay", fields).Invoke(browser, null);
        var grid = (DataGridView)browserType.GetField("assetDataGridView", fields).GetValue(browser);
        Assert(grid.Columns["Name"].HeaderText == "名称" && grid.Columns["Type"].HeaderText == "类型",
            "Localized column headers must preserve property keys.");
        var selectedTypes = (List<string>)browserType.GetField("selectedTypes", fields).GetValue(browser);
        selectedTypes.Add("Texture2D");
        browserType.GetMethod("FilterAssetDataGrid", fields).Invoke(browser, null);
        var filtered = (List<AssetEntry>)browserType.GetField("_assetEntries", fields).GetValue(browser);
        Assert(filtered.Count == 1 && filtered[0].PathID == 1, "Type filtering broke after localization.");

        var versionType = assembly.GetType("AnimeStudio.GUI.AssetIndexVersionItem", throwOnError: true);
        var cached = Activator.CreateInstance(versionType, "6.2", true);
        Assert(cached.ToString() == "6.2（已缓存）" && (string)versionType.GetProperty("Version").GetValue(cached) == "6.2",
            "Cached version labels must not alter download version identifiers.");
    }

    private static void CheckNativeLibraries()
    {
        foreach (var name in new[] { "SR", "ZZZ", "ZZZV2" })
            Assert(!File.Exists(Path.Combine(AppContext.BaseDirectory, "AnimeStudio.ACL." + name + ".dll")), "Removed DLL was packaged: " + name);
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

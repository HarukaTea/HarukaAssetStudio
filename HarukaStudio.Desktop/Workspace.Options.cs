using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Newtonsoft.Json;
using Settings = HarukaStudio.Desktop.Properties.Settings;

namespace HarukaStudio.Desktop;

internal sealed partial class Workspace
{
    private sealed record Option(string Setting, string Text, string[] Choices = null, decimal Max = 0, decimal Step = 1);
    private static readonly Dictionary<string, Option> Options = new()
    {
        ["assetGroupOptions"] = new("assetGroupOption", "", ["type name", "container path", "source file name", "do not group"]),
        ["restoreExtensionName"] = new("restoreExtensionName", "Restore TextAsset extension name"),
        ["openAfterExport"] = new("openAfterExport", "Open folder after export"),
        ["minimalAssetMap"] = new("minimalAssetMap", "Minimal AssetMap"),
        ["converttexture"] = new("convertTexture", "Convert Texture2D"),
        ["enableHDR"] = new("enableHDR", "Convert texture to HDR if possible"),
        ["convertAudio"] = new("convertAudio", "Convert AudioClip to WAV (PCM)"),
        ["encrypted"] = new("encrypted", "Encrypted MiHoYoBinData"),
        ["key"] = new("key", "", Max: 255),
        ["fbxFormat"] = new("fbxFormat", "", ["Binary", "Ascii"]),
        ["fbxVersion"] = new("fbxVersion", "", ["6.1", "7.1", "7.2", "7.3", "7.4", "7.5"]),
        ["exportAllNodes"] = new("exportAllNodes", "Export all nodes"),
        ["exportMaterials"] = new("exportMaterials", "Export materials"),
        ["exportSkins"] = new("exportSkins", "Export skins"),
        ["exportAnimations"] = new("exportAnimations", "Export animations"),
        ["exportBlendShape"] = new("exportBlendShape", "Export blendshape"),
        ["collectAnimations"] = new("collectAnimations", "Collect animations"),
        ["castToBone"] = new("castToBone", "All nodes cast to bone"),
        ["eulerFilter"] = new("eulerFilter", "Euler filter"),
        ["filterPrecision"] = new("filterPrecision", "", Max: 100, Step: 0.01m),
        ["boneSize"] = new("boneSize", "", Max: 100),
        ["scaleFactor"] = new("scaleFactor", "", Max: 100, Step: 0.01m)
    };
    private static readonly Dictionary<string, ImageFormat> ImageChoices = new()
    {
        ["tobmp"] = ImageFormat.Bmp, ["topng"] = ImageFormat.Png, ["tojpg"] = ImageFormat.Jpeg, ["totga"] = ImageFormat.Tga
    };
    private static readonly string[] TextureMappings = ["Diffuse", "NormalMap", "Specular", "Bump", "Ambient", "Emissive", "Reflection", "Displacement"];
    private static readonly string[] UvNames = Enumerable.Range(0, 8).Select(i => "UV" + i).ToArray();
    private static readonly Dictionary<string, string> AboutLinks = new()
    {
        ["project"] = "https://github.com/HarukaTea/HarukaGIStudio",
        ["releases"] = "https://github.com/HarukaTea/HarukaGIStudio/releases",
        ["report"] = "https://github.com/HarukaTea/HarukaGIStudio/issues/new",
        ["escartem"] = "https://github.com/Escartem",
        ["yarik"] = "https://github.com/yarik0chka/YarikStudio",
        ["hashblen"] = "https://github.com/hashblen/ZZZ_Studio",
        ["razmoth"] = "https://github.com/RazTools/Studio",
        ["perfare"] = "https://github.com/Perfare/AssetStudio",
        ["aelurum"] = "https://github.com/aelurum/AssetStudio",
        ["hoyotoon"] = "https://discord.gg/hoyotoon"
    };

    private Dictionary<string, object> optionDraft;
    private Dictionary<ClassIDType, (bool Parse, bool Export)> typeDraft;
    private Dictionary<string, (bool Enabled, int Mapping)> uvDraft;
    private Dictionary<string, int> textureDraft;
    private ClassIDType[] typeChoices;
    private ImageFormat imageDraft;
    private int selectedType, selectedUv, selectedTextureMapping;
    private string textureName;

    private void OpenOptions()
    {
        var settings = Settings.Default;
        optionDraft = Options.ToDictionary(x => x.Key, x => settings[x.Value.Setting]);
        try { typeDraft = TypeFlags.ParseTypes(settings.types); }
        catch (Newtonsoft.Json.JsonException) { typeDraft = TypeFlags.ParseTypes((string)settings.Properties["types"].DefaultValue); }
        typeChoices = TypeFlags.ParseTypes((string)settings.Properties["types"].DefaultValue).Keys.OrderBy(x => x.ToString()).ToArray();
        uvDraft = JsonConvert.DeserializeObject<Dictionary<string, (bool, int)>>(settings.uvs) ?? [];
        textureDraft = JsonConvert.DeserializeObject<Dictionary<string, int>>(settings.texs) ?? [];
        selectedType = selectedUv = 0;
        textureName = textureDraft.Keys.FirstOrDefault() ?? "";
        selectedTextureMapping = textureDraft.GetValueOrDefault(textureName);
        imageDraft = settings.convertType;
        OpenDialog("export-options");
    }

    private void HandleOptions(string type, JsonElement message)
    {
        if (activeDialog != "export-options" || optionDraft == null) return;
        switch (type)
        {
            case "optionsReady": SendOptions(); return;
            case "optionsCancel": CloseDialog(); return;
            case "optionsReset":
                Logger.FileLogging = false;
                Settings.Default.Reset();
                ApplySettings();
                Logger.FileLogging = Settings.Default.enableFileLogging;
                UpdateConsole();
                CloseDialog();
                SendMenus();
                return;
            case "optionsSave":
                var settings = Settings.Default;
                foreach (var (id, value) in optionDraft) settings[Options[id].Setting] = value;
                settings.convertType = imageDraft;
                settings.types = JsonConvert.SerializeObject(typeDraft);
                settings.uvs = JsonConvert.SerializeObject(uvDraft);
                settings.texs = JsonConvert.SerializeObject(textureDraft);
                settings.Save();
                TypeFlags.SetTypes(typeDraft);
                MiHoYoBinData.Key = settings.key;
                MiHoYoBinData.Encrypted = settings.encrypted;
                AssetsHelper.Minimal = settings.minimalAssetMap;
                CloseDialog();
                return;
            case "optionsAddTexture":
                if (!string.IsNullOrWhiteSpace(textureName)) textureDraft.TryAdd(textureName, selectedTextureMapping);
                break;
            case "optionsRemoveTexture":
                if (textureDraft.Remove(textureName))
                {
                    textureName = textureDraft.Keys.FirstOrDefault() ?? "";
                    selectedTextureMapping = textureDraft.GetValueOrDefault(textureName);
                }
                break;
            case "optionsSet":
                SetOption(message.Text("field"), message.Field("value"));
                break;
            default: return;
        }
        SendOptions();
    }

    private void SetOption(string id, JsonElement value)
    {
        if (Options.TryGetValue(id, out var definition))
        {
            var existing = optionDraft[id];
            if (existing is bool && value.ValueKind is JsonValueKind.True or JsonValueKind.False) optionDraft[id] = value.GetBoolean();
            else if (value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var amount) &&
                amount >= 0 && (definition.Choices == null ? amount <= definition.Max : amount < definition.Choices.Length))
            {
                optionDraft[id] = existing switch
                {
                    byte => (object)(byte)amount,
                    int => (object)(int)amount,
                    decimal => decimal.Round(amount, definition.Step == 1 ? 0 : 2),
                    _ => existing
                };
            }
            return;
        }
        bool enabled = value.ValueKind == JsonValueKind.True;
        int number = value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var n) ? n : -1;
        if (ImageChoices.TryGetValue(id, out var format))
        {
            if (enabled) imageDraft = format;
            return;
        }
        var classType = typeChoices[selectedType];
        var types = typeDraft.GetValueOrDefault(classType);
        var uv = UvNames[selectedUv];
        var mapping = uvDraft.GetValueOrDefault(uv);
        switch (id)
        {
            case "typesComboBox" when number >= 0 && number < typeChoices.Length: selectedType = number; break;
            case "canParseCheckBox": typeDraft[classType] = (enabled, types.Export); break;
            case "canExportCheckBox": typeDraft[classType] = (types.Parse, enabled); break;
            case "uvsComboBox" when number >= 0 && number < UvNames.Length: selectedUv = number; break;
            case "uvEnabledCheckBox": uvDraft[uv] = (enabled, mapping.Mapping); break;
            case "uvTypesComboBox" when number >= 0 && number < TextureMappings.Length: uvDraft[uv] = (mapping.Enabled, number); break;
            case "texNameComboBox" when value.ValueKind == JsonValueKind.String:
                textureName = value.GetString().Trim();
                selectedTextureMapping = textureDraft.GetValueOrDefault(textureName);
                break;
            case "texTypeComboBox" when number >= 0 && number < TextureMappings.Length:
                selectedTextureMapping = number;
                if (textureDraft.ContainsKey(textureName)) textureDraft[textureName] = number;
                break;
        }
    }

    private void SendOptions()
    {
        var fields = new Dictionary<string, object>();
        object CheckField(string text, bool value) => new { kind = "check", text, value };
        object Choices(int value, string[] options) => new { kind = "select", value, options };
        foreach (var (id, option) in Options)
        {
            var value = optionDraft[id];
            fields[id] = value is bool flag ? CheckField(option.Text, flag) :
                option.Choices != null ? Choices((int)value, option.Choices) :
                new { kind = id == "key" ? "hex" : "number", value, min = 0, max = option.Max, step = option.Step };
        }
        foreach (var (id, format) in ImageChoices)
            fields[id] = new { kind = "radio", text = format.ToString(), value = imageDraft == format };
        var types = typeDraft.GetValueOrDefault(typeChoices[selectedType]);
        var uv = uvDraft.GetValueOrDefault(UvNames[selectedUv]);
        fields["typesComboBox"] = Choices(selectedType, typeChoices.Select(x => x.ToString()).ToArray());
        fields["canParseCheckBox"] = CheckField("Parse", types.Parse);
        fields["canExportCheckBox"] = CheckField("Export", types.Export);
        fields["uvsComboBox"] = Choices(selectedUv, UvNames);
        fields["uvTypesComboBox"] = Choices(uv.Mapping, TextureMappings);
        fields["uvEnabledCheckBox"] = CheckField("Export", uv.Enabled);
        fields["texNameComboBox"] = new { kind = "combo", text = textureName, value = -1, options = textureDraft.Keys };
        fields["texTypeComboBox"] = Choices(selectedTextureMapping, TextureMappings);
        Send(new { type = "optionsState", fields }, "export-options");
    }

    private sealed record AboutCell(string text, int column, string link = null, int span = 1);

    private void HandleAbout(string type, JsonElement message)
    {
        if (activeDialog != "about") return;
        switch (type)
        {
            case "aboutClose": CloseDialog(); return;
            case "aboutLink":
                if (AboutLinks.TryGetValue(message.Text("id"), out var link))
                    Process.Start(new ProcessStartInfo(link) { UseShellExecute = true });
                return;
            case "aboutReady": break;
            default: return;
        }
        string version = typeof(Workspace).Assembly.GetName().Version.ToString(3);
        string license = new[] { Path.Combine(AppContext.BaseDirectory, "LICENSE"), Path.Combine(AppContext.BaseDirectory, "..", "LICENSE") }
            .FirstOrDefault(File.Exists);
        AboutCell[] Row(string name, string project, string id) => [new(name, 1), new(project, 2), new("Project page", 3, id)];
        AboutCell[][] info =
        [
            [new("Product name", 1), new("HarukaStudio", 2), new("Project page", 3, "project")],
            [new("Version", 1), new(version, 2), new("Check for Updates", 3, "releases")],
            [new("Made with love by", 1), new("Escartem <3", 2), new("GitHub Profile", 3, "escartem")],
            [new("Report a bug", 1, "report", 3)]
        ];
        AboutCell[][] credits =
        [
            Row("yarik0chka", "Yarik Studio", "yarik"),
            Row("Hashblen", "ZZZ Studio", "hashblen"),
            Row("Razmoth", "Asset Studio", "razmoth"),
            Row("Perfare", "Original Studio", "perfare"),
            Row("aelurum", "Asset Studio Mod", "aelurum"),
            [new("hrothgar", 1)],
            [new("HoyoToon", 1), new("Discord", 3, "hoyotoon")]
        ];
        Send(new { type = "about", title = "HarukaStudio", version = $"v{version} [x64]",
            description = "Browse and export Genshin Impact assets.", info, credits,
            notice = "This project, its tools, authors, and contributors have no affiliation with Unity Technologies, miHoYo, or any other companies involved or their affiliates. Those companies have not sponsored or authorized this project.",
            license = license == null ? "MIT License" : File.ReadAllText(license) }, "about");
    }
}

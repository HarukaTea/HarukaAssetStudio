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
        ["assetGroupOptions"] = new("assetGroupOption", "", ["资源类型", "容器路径", "源文件名称", "不分组"]),
        ["restoreExtensionName"] = new("restoreExtensionName", "还原文本资源的文件扩展名"),
        ["openAfterExport"] = new("openAfterExport", "导出后打开文件夹"),
        ["minimalAssetMap"] = new("minimalAssetMap", "生成精简资源映射"),
        ["converttexture"] = new("convertTexture", "转换二维纹理（Texture2D）"),
        ["enableHDR"] = new("enableHDR", "尽可能将纹理转换为 HDR"),
        ["convertAudio"] = new("convertAudio", "将音频剪辑转换为 WAV（PCM）"),
        ["encrypted"] = new("encrypted", "处理已加密的 MiHoYoBinData"),
        ["key"] = new("key", "", Max: 255),
        ["fbxFormat"] = new("fbxFormat", "", ["二进制", "ASCII 文本"]),
        ["fbxVersion"] = new("fbxVersion", "", ["6.1", "7.1", "7.2", "7.3", "7.4", "7.5"]),
        ["exportAllNodes"] = new("exportAllNodes", "导出全部节点"),
        ["exportMaterials"] = new("exportMaterials", "导出材质"),
        ["exportSkins"] = new("exportSkins", "导出蒙皮"),
        ["exportAnimations"] = new("exportAnimations", "导出动画"),
        ["exportBlendShape"] = new("exportBlendShape", "导出混合形状"),
        ["collectAnimations"] = new("collectAnimations", "收集动画"),
        ["castToBone"] = new("castToBone", "将所有节点转换为骨骼"),
        ["eulerFilter"] = new("eulerFilter", "欧拉角滤波"),
        ["filterPrecision"] = new("filterPrecision", "", Max: 100, Step: 0.01m),
        ["boneSize"] = new("boneSize", "", Max: 100),
        ["scaleFactor"] = new("scaleFactor", "", Max: 100, Step: 0.01m)
    };
    private static readonly Dictionary<string, ImageFormat> ImageChoices = new()
    {
        ["tobmp"] = ImageFormat.Bmp, ["topng"] = ImageFormat.Png, ["tojpg"] = ImageFormat.Jpeg, ["totga"] = ImageFormat.Tga
    };
    private static readonly string[] TextureMappings = ["漫反射", "法线贴图", "镜面反射", "凹凸贴图", "环境光", "自发光", "反射", "置换贴图"];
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
                skillCatalog = null;
                promotionCatalog = null;
                Logger.FileLogging = false;
                Settings.Default.Reset();
                ApplySettings();
                Logger.FileLogging = Settings.Default.enableFileLogging;
                UpdateConsole();
                CloseDialog();
                SendMenus();
                if (currentAsset?.Asset is MiHoYoBinData) RefreshPreview();
                return;
            case "optionsSave":
                skillCatalog = null;
                promotionCatalog = null;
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
                if (currentAsset?.Asset is MiHoYoBinData) RefreshPreview();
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
        fields["typesComboBox"] = Choices(selectedType, typeChoices.Select(UiText.AssetTypeLabel).ToArray());
        fields["canParseCheckBox"] = CheckField("解析", types.Parse);
        fields["canExportCheckBox"] = CheckField("导出", types.Export);
        fields["uvsComboBox"] = Choices(selectedUv, UvNames);
        fields["uvTypesComboBox"] = Choices(uv.Mapping, TextureMappings);
        fields["uvEnabledCheckBox"] = CheckField("导出", uv.Enabled);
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
        string version = Program.DisplayVersion;
        string license = new[] { Path.Combine(AppContext.BaseDirectory, "LICENSE"), Path.Combine(AppContext.BaseDirectory, "..", "LICENSE") }
            .FirstOrDefault(File.Exists);
        AboutCell[] Row(string name, string project, string id) => [new(name, 1), new(project, 2), new("项目主页", 3, id)];
        AboutCell[][] info =
        [
            [new("产品名称", 1), new("HarukaStudio", 2), new("项目主页", 3, "project")],
            [new("版本", 1), new(version, 2), new("检查更新", 3, "releases")],
            [new("原作者", 1), new("Escartem <3", 2), new("GitHub 个人主页", 3, "escartem")],
            [new("报告问题", 1, "report", 3)]
        ];
        AboutCell[][] credits =
        [
            Row("yarik0chka", "Yarik Studio", "yarik"),
            Row("Hashblen", "ZZZ Studio", "hashblen"),
            Row("Razmoth", "Asset Studio", "razmoth"),
            Row("Perfare", "Original Studio", "perfare"),
            Row("aelurum", "Asset Studio Mod", "aelurum"),
            [new("Zed Industries", 1), new("GPUI（Apache 2.0）", 2)],
            [new("hrothgar", 1)],
            [new("HoyoToon", 1), new("Discord", 3, "hoyotoon")]
        ];
        Send(new { type = "about", title = "HarukaStudio", version = $"{version} [x64]",
            description = "浏览和导出原神正式服、普通 Unity 和星布谷地资源。", info, credits,
            notice = "本项目及其工具、作者和贡献者与 Unity Technologies、米哈游或其他相关公司及其关联方无隶属关系。这些公司未赞助或授权本项目。",
            license = license == null ? "MIT License" : File.ReadAllText(license) }, "about");
    }
}

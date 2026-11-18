using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace HarukaStudio.Desktop;

internal sealed partial class Workspace
{
    private const string ChineseLanguage = "CHS";
    private BinDataTextMap textMap;
    private static readonly JsonSerializerOptions PrettyJson = new()
    {
        WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private async Task ImportTextMap()
    {
        var paths = PickFiles("简体中文 TextMap（可多选 JSON 分卷）|*.json");
        if (paths.Length == 0) return;
        await RunOperation(() => LoadTextMap(paths));
    }

    private async Task LoadBundledTextMap()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "TextMap", "CHS");
        if (Directory.Exists(directory))
        {
            var paths = Directory.GetFiles(directory, "*.json");
            if (paths.Length > 0) await LoadTextMap(paths);
        }
    }

    private async Task LoadTextMap(string[] paths)
    {
        SetStatus("正在读取简体中文 TextMap…");
        try
        {
            textMap = await Task.Run(() => BinDataTextMap.Load(paths, ChineseLanguage));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or FormatException or InvalidDataException)
        {
            Logger.Warning("Could not import Chinese TextMap: " + ex.Message);
            SetStatus("简中 TextMap 导入失败。请选择以十进制文本哈希为键、译文为值的 JSON 字典，同一哈希的原文须一致。");
            return;
        }
        if (currentAsset?.Asset is MiHoYoBinData) RefreshPreview();
        SetStatus($"已加载 {paths.Length} 份简中 TextMap，共 {textMap.Count:N0} 条。");
    }

    private PreviewContent BinDataPreview(MiHoYoBinData bin)
    {
        const int hexLimit = 32 * 1024;
        const int textLimit = 64 * 1024;
        byte key = MiHoYoBinData.Encrypted ? MiHoYoBinData.Key : (byte)0;
        var data = bin.RawData;
        var result = BinDataInspector.Inspect(data, key, textMap);
        previewAvatars = result.Avatars;
        string title, evidence, json = null;
        string[] columns = null;
        IEnumerable<object> rows = null;
        var links = new List<object>();
        string Lookup(uint hash) => textMap != null && textMap.TryGet(ChineseLanguage, hash, out var text) ? text : null;
        if (result.IsJson)
        {
            title = result.Json.ValueKind == JsonValueKind.Object ? "JSON 对象" : "JSON 数组";
            evidence = "整个负载通过 UTF-8 和 JSON 结构校验。";
            json = result.Json.GetRawText();
            if (json.Length <= 8192) json = JsonSerializer.Serialize(result.Json, PrettyJson);
            if (json.Length > textLimit) json = json[..textLimit] + "\n…（其余内容已省略）";
            foreach (var (path, hash) in BinDataTextMap.ReadHashFields(result.Json))
                links.Add(new { path, hash, translation = Lookup(hash) });
        }
        else if (result.Avatars is { } avatars)
        {
            title = "角色配置表 · AvatarExcelConfigData";
            var version = avatars.IsBeta752 ? "国服测试 7.2.52" : "国服 7.2.0";
            evidence = $"{version} 角色表，共 {avatars.Count} 条记录。已校验行边界、角色 ID、主图标、侧栏图标和技能组字段。";
        }
        else if (result.Depots is { } depots)
        {
            title = "角色技能组表 · AvatarSkillDepotExcelConfigData";
            evidence = $"{depots.Count} 行通过表头、行边界、四个主动技能槽及五个固有天赋槽校验。";
            columns = ["技能组 ID", "技能槽 1–4", "元素爆发 ID", "固有天赋组（突破等级）"];
            rows = depots.Select(d => new object[] { d.Id, string.Join("，", d.Skills), d.EnergySkill,
                string.Join("，", d.InherentProudSkills.Where(p => p.GroupId != 0).Select(p => $"{p.GroupId}（{p.PromoteLevel}）")) });
        }
        else if (result.Skills is { } skills)
        {
            title = "角色技能表 · AvatarSkillExcelConfigData";
            evidence = $"{skills.Count} 行通过技能 ID、文本哈希及变长记录边界校验。";
            columns = ["技能 ID", "简中名称", "名称哈希", "描述哈希", "天赋组", "图标", "冷却（秒）"];
            rows = skills.Select(s => new object[] { s.Id, Lookup(s.NameHash), s.NameHash, s.DescHash, s.ProudSkillGroupId, s.Icon, s.CdTime });
        }
        else if (result.Levels is { } levels)
        {
            title = "天赋等级表 · ProudSkillExcelConfigData";
            evidence = $"{levels.Count} 行通过首尾标记、天赋组、等级与 ID 校验。每行含 25 个数值参数和 20 个倍率模板哈希。";
            columns = ["记录 ID", "天赋组", "等级", "名称哈希", "描述哈希", "参数 1", "参数 2"];
            rows = levels.Select(l => new object[] { l.Id, l.GroupId, l.Level, l.NameHash, l.DescHash, l.Parameters[0], l.Parameters[1] });
        }
        else if (result.TextMap is { } volume)
        {
            title = "游戏 TextMap 文本数据";
            evidence = $"7.2.0 格式的头部计数为 {volume.UniqueCount:N0}，尾部计数为 {volume.AliasCount:N0}，尾部哈希对的范围与负载末尾吻合。";
            if (volume.Shard is int shard) evidence += $" 已核对分片号 {shard}。";
            foreach (var field in volume.Fields)
                links.Add(new { path = $"文本哈希 @ 0x{field.Offset:X4}", hash = field.Hash, translation = Lookup(field.Hash), length = field.ByteLength });
        }
        else if (result.Recognized)
        {
            title = "能力配置 · 特效引用";
            evidence = $"偏移 0x01 的 17 字节特征与实测能力配置一致。探测范围内有 {result.Effects.Count:N0} 处字段，在 75 95 00 或 13 6B 00 标记后读到单字节长度和完整特效名。";
        }
        else
        {
            title = "未识别";
            evidence = "探测范围内未能确认负载格式。";
        }

        var summary = new
        {
            title, evidence, assetPath = BinDataAssetPath.Resolve(currentAsset?.Text, result),
            length = data.Length, recognized = result.Recognized,
            selectedKey = result.XorKey, configuredKey = key,
            scanLimit = result.Effects != null && data.Length > BinDataInspector.BinaryProbeLimit ? BinDataInspector.BinaryProbeLimit : 0,
            jsonLimit = !result.Recognized && data.Length > BinDataInspector.JsonProbeLimit ? BinDataInspector.JsonProbeLimit : 0,
            hex = Convert.ToBase64String(data, 0, Math.Min(data.Length, hexLimit)),
            fields = result.Effects?.Fields.Select(f => new { offset = f.Offset, length = f.Length, field = f.Action + ".effectPattern", name = f.Name }),
            totalFields = result.Effects?.Count ?? 0,
            betaDanicaId = result.Avatars?.IsBeta752 == true
                ? result.Avatars.Fields.FirstOrDefault(IsBetaDanica)?.Id : null,
            avatars = result.Avatars?.Fields.Select(f => new
            {
                id = f.Id, nameHash = f.NameHash, descHash = f.DescHash, icon = f.Icon, sideIcon = f.SideIcon,
                idOffset = f.IdOffset, nameOffset = f.NameHashOffset, descOffset = f.DescHashOffset,
                name = Lookup(f.NameHash), description = Lookup(f.DescHash),
                depotId = f.SkillDepotId, candidates = f.CandSkillDepotIds,
                canPreviewSkills = result.Avatars.IsBeta752 ? IsBetaDanica(f) : f.SkillDepotId != 0 || f.CandSkillDepotIds.Count > 0
            }),
            json, links, columns, rows, mapSource = textMap?.Source
        };
        return new("bindata", JsonSerializer.SerializeToUtf8Bytes(summary), "application/json; charset=utf-8");
    }
}

using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace HarukaStudio.Desktop;

internal sealed partial class Workspace
{
    private const string ChineseLanguage = "CHS";
    private BinDataTextMap textMap;
    private int textMapRevision;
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

    private async Task LoadTextMap(string[] paths = null, bool startup = false)
    {
        // A manual import or reset can finish while startup dictionaries are still being read.
        var revision = textMapRevision;
        var previousStatus = status;
        if (!startup) SetStatus("正在读取简体中文 TextMap…");
        try
        {
            var loaded = await Task.Run(() =>
            {
                if (paths == null)
                {
                    var directory = Path.Combine(AppContext.BaseDirectory, "TextMap", "CHS");
                    paths = Directory.Exists(directory) ? Directory.GetFiles(directory, "*.json") : [];
                }
                return paths.Length > 0 ? BinDataTextMap.Load(paths, ChineseLanguage) : null;
            });
            if (disposed || revision != textMapRevision) return;
            if (loaded == null)
            {
                if (!startup) SetStatus("就绪");
                return;
            }
            textMap = loaded;
            if (!startup) textMapRevision++;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or FormatException or InvalidDataException)
        {
            if (disposed || revision != textMapRevision) return;
            Logger.Warning("Could not import Chinese TextMap: " + ex.Message);
            if (!startup || !busy) SetStatus("简中 TextMap 导入失败。请选择以十进制文本哈希为键、译文为值的 JSON 字典，同一哈希的原文须一致。");
            return;
        }
        if (preview.Mode == "bindata") RefreshPreview();
        if (!startup || (!busy && status == previousStatus))
            SetStatus($"已加载 {paths.Length} 份简中 TextMap，共 {textMap.Count:N0} 条。");
    }

    private PreviewContent BinDataPreview(MiHoYoBinData bin)
    {
        const int hexLimit = 32 * 1024;
        const int textLimit = 64 * 1024;
        byte key = MiHoYoBinData.Encrypted ? MiHoYoBinData.Key : (byte)0;
        var data = bin.RawData;
        var result = currentAsset != null && rawBinReports.TryGetValue(currentAsset, out var cached) &&
            cached.Recognized && cached.TextMap == null && (cached.XorKey == 0 || cached.XorKey == key)
            ? cached : BinDataInspector.Inspect(data, key, textMap);
        previewAvatars = result.Avatars;
        previewDepots = result.Depots;
        previewBinData = result;
        string title, evidence, json = null;
        string[] columns = null;
        IEnumerable<object> rows = null;
        var links = new List<object>();
        string Lookup(uint hash) => textMap != null && textMap.TryGet(ChineseLanguage, hash, out var text) ? text : null;
        if (result.IsJson)
        {
            title = result.Json.ValueKind switch
            {
                JsonValueKind.Object => "JSON 对象",
                JsonValueKind.Array => "JSON 数组",
                _ => "JSON 标量"
            };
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
            evidence = $"{depots.Count} 行通过记录边界、四个主动技能槽及五个固有天赋槽校验。可按技能组 ID 查看关联技能。";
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
            evidence = $"{levels.Count} 行通过记录标记、天赋组、等级与 ID 校验，已解析数值参数及倍率模板哈希。";
            columns = ["记录 ID", "天赋组", "等级", "名称哈希", "描述哈希", "参数 1", "参数 2"];
            rows = levels.Select(l => new object[] { l.Id, l.GroupId, l.Level, l.NameHash, l.DescHash, l.Parameters[0], l.Parameters[1] });
        }
        else if (result.Weapons is { } weapons)
        {
            title = "武器配置表 · WeaponExcelConfigData";
            evidence = $"{weapons.Count} 行通过记录边界、武器 ID、图标和文本字段校验。突破组取自 weaponPromoteId。";
            columns = ["武器 ID", "简中名称", "星级", "突破组", "名称哈希", "描述哈希", "图标", "记录偏移"];
            rows = weapons.Select(w => new object[] { w.Id, Lookup(w.NameHash), w.RankLevel, w.PromoteId, w.NameHash,
                w.DescHash, w.Icon, $"0x{w.Offset:X}" });
        }
        else if (result.Materials is { } materials)
        {
            title = "材料配置表 · MaterialExcelConfigData";
            evidence = $"已定位 {materials.Count} 条材料记录，解析并核对材料 ID、名称及描述哈希、图标。其余属性与文件末尾完整性尚未验证。";
            columns = ["材料 ID", "简中名称", "名称哈希", "描述哈希", "图标", "记录偏移"];
            rows = materials.Select(m => new object[] { m.Id, Lookup(m.NameHash), m.NameHash, m.DescHash, m.Icon, $"0x{m.Offset:X}" });
        }
        else if (result.MaterialSources is { } sources)
        {
            title = "材料获取途径表 · MaterialSourceDataExcelConfigData";
            evidence = $"{sources.Count} 行通过材料 ID、文本槽与副本槽边界校验。仅显示词典中可查到的原文，原始哈希保留供核对。";
            columns = ["材料 ID", "获取途径原文", "文本哈希", "副本 ID", "字段偏移"];
            rows = sources.Select(s => new object[] { s.Id,
                string.Join("；", s.TextHashes.Concat(s.JumpHashes).Select(Lookup).Where(t => !string.IsNullOrWhiteSpace(t)).Distinct()),
                string.Join("，", s.TextHashes.Concat(s.JumpHashes).Where(h => h != 0)),
                string.Join("，", s.DungeonIds.Concat(s.DungeonGroup).Where(h => h != 0).Distinct()), $"0x{s.Offset:X}" });
        }
        else if (result.Dungeons is { } dungeons)
        {
            title = "副本配置表 · DungeonExcelConfigData";
            evidence = $"{dungeons.Count} 行通过副本记录结构及文本字段校验。材料来源的副本引用按 ID 关联到本表。";
            columns = ["副本 ID", "简中名称", "界面名称", "名称哈希", "界面名称哈希", "描述哈希", "记录偏移"];
            rows = dungeons.Select(d => new object[] { d.Id, Lookup(d.NameHash), Lookup(d.DisplayNameHash), d.NameHash,
                d.DisplayNameHash, d.DescHash, $"0x{d.Offset:X}" });
        }
        else if (result.Promotions is { } promotions)
        {
            title = promotions.IsWeapon ? "武器突破表 · WeaponPromoteExcelConfigData" : "角色突破表 · AvatarPromoteExcelConfigData";
            evidence = $"{promotions.Rows.Count} 行通过完整记录边界、突破阶段、材料槽及数量校验。可按突破组查看材料与获取途径。";
            columns = ["突破组", "突破阶段", "等级上限", "冒险等阶", "摩拉", "材料 ID × 数量", "记录偏移"];
            rows = promotions.Rows.Select(p => new object[] { p.GroupId, p.PromoteLevel, p.UnlockMaxLevel,
                p.RequiredPlayerLevel, p.CoinCost, string.Join("，", p.CostItems.Where(i => i.Id != 0 && i.Count != 0).Select(i => $"{i.Id} × {i.Count}")), $"0x{p.Offset:X}" });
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

        if (result.LayoutVersion != null) evidence = $"已验证布局 {result.LayoutVersion}。" + evidence;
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
            nativeAvatarText = result.Avatars?.IsBeta752 == true && currentAsset?.SourceFile != null,
            depotIds = result.Depots?.Select(d => d.Id),
            weaponIds = result.Weapons?.Select(w => w.Id),
            promotionKind = result.Promotions != null ? (result.Promotions.IsWeapon ? "weapon" : "avatar") : null,
            promotionGroups = result.Promotions?.Rows.Select(p => p.GroupId).Distinct(),
            avatars = result.Avatars?.Fields.Select(f => new
            {
                id = f.Id, nameHash = f.NameHash, descHash = f.DescHash, icon = f.Icon, sideIcon = f.SideIcon,
                idOffset = f.IdOffset, nameOffset = f.NameHashOffset, descOffset = f.DescHashOffset,
                name = Lookup(f.NameHash), description = Lookup(f.DescHash),
                depotId = f.SkillDepotId, candidates = f.CandSkillDepotIds,
                promoteId = f.AvatarPromoteId,
                canPreviewSkills = f.SkillDepotId != 0 || f.CandSkillDepotIds.Count > 0
            }),
            json, links, columns, rows, virtualizeRows = result.Materials != null, mapSource = textMap?.Source
        };
        return new("bindata", JsonSerializer.SerializeToUtf8Bytes(summary), "application/json; charset=utf-8");
    }
}

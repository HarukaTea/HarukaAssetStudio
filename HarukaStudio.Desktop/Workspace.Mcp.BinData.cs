using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace HarukaStudio.Desktop;

internal sealed partial class Workspace
{
    private BinDataInspection InspectBinDataAsset(AssetItem item)
    {
        if (item.Asset is not MiHoYoBinData bin)
            throw new McpException($"Asset '{item.Text}' is {item.TypeString}, expected MiHoYoBinData.");
        byte key = MiHoYoBinData.Encrypted ? MiHoYoBinData.Key : (byte)0;
        return rawBinReports.TryGetValue(item, out var cached) &&
            cached.Recognized && cached.TextMap == null && (cached.XorKey == 0 || cached.XorKey == key)
            ? cached
            : BinDataInspector.Inspect(bin.RawData, key, textMap);
    }

    private string LookupChsText(uint hash, LocalTextMap752 local = null)
    {
        if (hash == 0) return null;
        if (local != null && local.TryGet(hash, out var native)) return native;
        if (textMap != null && textMap.TryGet(ChineseLanguage, hash, out var text)) return text;
        return null;
    }

    private LocalTextMap752 TryGetLoadedLocalText() =>
        localSkillText is { IsCompletedSuccessfully: true } ? localSkillText.Result : null;

    [McpServerTool(Name = "inspect_bindata", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Inspect a Genshin MiHoYoBinData asset using HarukaStudio's native table parsers (avatars, skill depots, skills, proud skills, weapons, promotions, materials, material sources, dungeons, TextMap volumes, ability effects, or JSON). Supports optional query filter and paging (limit 1-200).")]
    private Task<DesktopBinDataSummary> InspectBinData(string assetId, CancellationToken token,
        string query = "", int offset = 0, int limit = 50) => OnDesktop(async () =>
    {
        if (offset < 0 || limit is < 1 or > 200)
            throw new McpException("Use offset >= 0 and limit between 1 and 200.");

        var item = visibleAssets[ResolveRow(assetId)];
        var bin = item.Asset as MiHoYoBinData
            ?? throw new McpException($"Asset '{item.Text}' is {item.TypeString}, expected MiHoYoBinData.");
        var result = InspectBinDataAsset(item);
        LocalTextMap752 local = null;
        if (result.Avatars?.IsBeta752 == true && item.SourceFile != null)
            local = await LoadLocalSkillText(item.SourceFile);

        string Lookup(uint h) => LookupChsText(h, local);
        bool Matches(params string[] values) => string.IsNullOrEmpty(query) ||
            values.Any(v => !string.IsNullOrEmpty(v) && v.Contains(query, StringComparison.OrdinalIgnoreCase));

        string kind;
        int totalRows = 0;
        var rows = new List<object>();
        string jsonPreview = null;
        object[] hashLinks = null;

        void AddRow(object row, params string[] searchable)
        {
            if (!Matches(searchable)) return;
            if (totalRows++ >= offset && rows.Count < limit)
                rows.Add(row);
        }

        if (result.IsJson)
        {
            kind = "json";
            var rawJson = result.Json.GetRawText();
            if (rawJson.Length <= 8192) rawJson = JsonSerializer.Serialize(result.Json, PrettyJson);
            jsonPreview = rawJson.Length > 32768 ? rawJson[..32768] + "\n…(truncated)" : rawJson;
            hashLinks = BinDataTextMap.ReadHashFields(result.Json)
                .Select(link => (object)new { path = link.Path, hash = link.Hash, translation = Lookup(link.Hash) })
                .ToArray();
            totalRows = hashLinks.Length;
        }
        else if (result.Avatars is { } avatars)
        {
            kind = "avatars";
            foreach (var f in avatars.Fields)
            {
                var name = Lookup(f.NameHash);
                var desc = Lookup(f.DescHash);
                AddRow(new
                {
                    id = f.Id, name, description = desc, nameHash = f.NameHash, descHash = f.DescHash,
                    icon = f.Icon, sideIcon = f.SideIcon, depotId = f.SkillDepotId,
                    candidateDepotIds = f.CandSkillDepotIds, promoteId = f.AvatarPromoteId
                }, f.Id.ToString(), name, f.Icon, f.SideIcon, f.SkillDepotId.ToString());
            }
        }
        else if (result.Depots is { } depots)
        {
            kind = "skill_depots";
            foreach (var d in depots)
            {
                AddRow(new
                {
                    id = d.Id, skills = d.Skills, energySkill = d.EnergySkill,
                    inherentProudSkills = d.InherentProudSkills.Where(p => p.GroupId != 0)
                        .Select(p => new { groupId = p.GroupId, promoteLevel = p.PromoteLevel }).ToArray()
                }, d.Id.ToString(), d.EnergySkill.ToString(), string.Join(',', d.Skills));
            }
        }
        else if (result.Skills is { } skills)
        {
            kind = "avatar_skills";
            foreach (var s in skills)
            {
                var name = Lookup(s.NameHash);
                AddRow(new
                {
                    id = s.Id, name, nameHash = s.NameHash, descHash = s.DescHash,
                    proudSkillGroupId = s.ProudSkillGroupId, icon = s.Icon, cooldown = s.CdTime
                }, s.Id.ToString(), name, s.Icon, s.ProudSkillGroupId.ToString());
            }
        }
        else if (result.Levels is { } levels)
        {
            kind = "proud_skills";
            foreach (var l in levels)
            {
                var name = Lookup(l.NameHash);
                AddRow(new
                {
                    id = l.Id, groupId = l.GroupId, level = l.Level, name,
                    nameHash = l.NameHash, descHash = l.DescHash, parameters = l.Parameters
                }, l.Id.ToString(), l.GroupId.ToString(), name);
            }
        }
        else if (result.Weapons is { } weapons)
        {
            kind = "weapons";
            foreach (var w in weapons)
            {
                var name = Lookup(w.NameHash);
                AddRow(new
                {
                    id = w.Id, name, rankLevel = w.RankLevel, promoteId = w.PromoteId,
                    nameHash = w.NameHash, descHash = w.DescHash, icon = w.Icon, offset = $"0x{w.Offset:X}"
                }, w.Id.ToString(), name, w.Icon, w.PromoteId.ToString());
            }
        }
        else if (result.Materials is { } materials)
        {
            kind = "materials";
            foreach (var m in materials)
            {
                var name = Lookup(m.NameHash);
                AddRow(new
                {
                    id = m.Id, name, nameHash = m.NameHash, descHash = m.DescHash,
                    icon = m.Icon, offset = $"0x{m.Offset:X}"
                }, m.Id.ToString(), name, m.Icon);
            }
        }
        else if (result.MaterialSources is { } sources)
        {
            kind = "material_sources";
            foreach (var s in sources)
            {
                var texts = s.TextHashes.Concat(s.JumpHashes).Select(Lookup)
                    .Where(t => !string.IsNullOrWhiteSpace(t)).Distinct().ToArray();
                AddRow(new
                {
                    id = s.Id, sources = texts,
                    textHashes = s.TextHashes.Concat(s.JumpHashes).Where(h => h != 0).Distinct().ToArray(),
                    dungeonIds = s.DungeonIds.Concat(s.DungeonGroup).Where(d => d != 0).Distinct().ToArray(),
                    offset = $"0x{s.Offset:X}"
                }, s.Id.ToString(), string.Join(' ', texts));
            }
        }
        else if (result.Dungeons is { } dungeons)
        {
            kind = "dungeons";
            foreach (var d in dungeons)
            {
                var name = Lookup(d.NameHash);
                var display = Lookup(d.DisplayNameHash);
                AddRow(new
                {
                    id = d.Id, name, displayName = display, nameHash = d.NameHash,
                    displayNameHash = d.DisplayNameHash, descHash = d.DescHash, offset = $"0x{d.Offset:X}"
                }, d.Id.ToString(), name, display);
            }
        }
        else if (result.Promotions is { } promotions)
        {
            kind = promotions.IsWeapon ? "weapon_promotions" : "avatar_promotions";
            foreach (var p in promotions.Rows)
            {
                var costItems = p.CostItems.Where(i => i.Id != 0 && i.Count != 0)
                    .Select(i => new { id = i.Id, count = i.Count }).ToArray();
                AddRow(new
                {
                    groupId = p.GroupId, promoteLevel = p.PromoteLevel, unlockMaxLevel = p.UnlockMaxLevel,
                    requiredPlayerLevel = p.RequiredPlayerLevel, coinCost = p.CoinCost, costItems,
                    offset = $"0x{p.Offset:X}"
                }, p.GroupId.ToString(), p.PromoteLevel.ToString());
            }
        }
        else if (result.TextMap is { } volume)
        {
            kind = "textmap_volume";
            foreach (var field in volume.Fields)
            {
                var translation = Lookup(field.Hash);
                AddRow(new
                {
                    offset = $"0x{field.Offset:X4}", hash = field.Hash, byteLength = field.ByteLength, translation
                }, field.Hash.ToString(), translation);
            }
        }
        else if (result.Recognized && result.Effects != null)
        {
            kind = "ability_effects";
            foreach (var f in result.Effects.Fields)
            {
                AddRow(new
                {
                    offset = $"0x{f.Offset:X}", length = f.Length, field = f.Action + ".effectPattern", name = f.Name
                }, f.Name, f.Action);
            }
        }
        else
        {
            kind = "unknown";
        }

        return new DesktopBinDataSummary(
            assetId, item.Text, kind, result.Recognized, result.LayoutVersion, result.XorKey,
            bin.RawData.Length, BinDataAssetPath.Resolve(item.Text, result),
            textMap != null, totalRows, offset, rows, jsonPreview, hashLinks);
    }, token, allowDialog: true).Unwrap();

    [McpServerTool(Name = "query_genshin_data", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Query linked Genshin native config tables from a loaded BinData asset (Avatar/SkillDepot/Weapon/Promote table). Kind: avatar_skills (pass avatarId as id, or skillDepotId as groupId), avatar_promotions (avatarId as id, or promoteGroupId as groupId), or weapon_promotions (weaponId as id, or promoteGroupId as groupId).")]
    private Task<object> QueryGenshinData(string assetId, string kind, CancellationToken token,
        uint id = 0, uint groupId = 0) => OnDesktop(async () =>
    {
        var normalized = (kind ?? "").Trim().ToLowerInvariant();
        if (normalized is not ("avatar_skills" or "avatar_promotions" or "weapon_promotions"))
            throw new McpException("Invalid kind. Use: avatar_skills, avatar_promotions, weapon_promotions.");
        if (id == 0 && groupId == 0)
            throw new McpException("Provide either id (avatarId/weaponId) or groupId (skillDepotId/promoteGroupId).");

        var item = visibleAssets[ResolveRow(assetId)];
        var inspection = InspectBinDataAsset(item);

        if (normalized == "avatar_skills")
        {
            uint resolvedDepotId = groupId;
            uint[] candidateDepots = [];
            string avatarName = null;
            if (id != 0)
            {
                var avatar = inspection.Avatars?.Fields.FirstOrDefault(r => r.Id == id)
                    ?? throw new McpException($"Avatar ID {id} was not found in this asset. Pass an AvatarExcelConfigData assetId, or pass groupId directly.");
                candidateDepots = avatar.CandSkillDepotIds.ToArray();
                if (resolvedDepotId == 0) resolvedDepotId = avatar.SkillDepotId;
                if (resolvedDepotId == 0 && candidateDepots.Length > 0) resolvedDepotId = candidateDepots[0];
                avatarName = LookupChsText(avatar.NameHash);
            }
            if (resolvedDepotId == 0)
                throw new McpException("Could not determine a skill depot ID.");

            var catalog = await LoadSkillCatalog(item);
            var local = inspection.LayoutVersion == "7.2.52" ? await LoadLocalSkillText(item.SourceFile) : null;
            if (avatarName == null && id != 0 && inspection.Avatars?.Fields.FirstOrDefault(r => r.Id == id) is { } av)
                avatarName = LookupChsText(av.NameHash, local);

            bool missingText = false;
            string Lookup(uint hash)
            {
                if (hash == 0) return null;
                var value = LookupChsText(hash, local);
                if (value == null) missingText = true;
                return value;
            }

            var notices = new List<string>();
            var skills = new List<object>();
            var passives = new List<object>();
            if (catalog.Depots == null)
            {
                notices.Add("关联的技能组表缺失或未通过格式校验。");
            }
            else if (!catalog.Depots.TryGetValue(resolvedDepotId, out var depot))
            {
                notices.Add($"技能组表中没有编号 {resolvedDepotId}。");
            }
            else
            {
                if (catalog.Skills == null) notices.Add("关联的技能表缺失或未通过格式校验。");
                if (catalog.Levels == null) notices.Add("关联的天赋等级表缺失或未通过格式校验。");

                void AddSkill(uint skillId, string slot)
                {
                    if (skillId == 0) return;
                    if (catalog.Skills == null || !catalog.Skills.TryGetValue(skillId, out var skill))
                    {
                        notices.Add($"{slot}引用技能 {skillId}，当前未找到对应记录。");
                        return;
                    }
                    var levels = catalog.Levels?[skill.ProudSkillGroupId].OrderBy(row => row.Level).Select(row => new
                    {
                        id = row.Id, level = row.Level, parameters = row.Parameters,
                        labels = row.ParameterDescriptions.Select(h => new { hash = h, text = Lookup(h) }).ToArray()
                    }).ToArray();
                    skills.Add(new
                    {
                        id = skillId, slot, groupId = skill.ProudSkillGroupId,
                        nameHash = skill.NameHash, descHash = skill.DescHash,
                        name = Lookup(skill.NameHash), description = Lookup(skill.DescHash),
                        icon = skill.Icon, cooldown = skill.CdTime, levels
                    });
                }

                for (int i = 0; i < depot.Skills.Count; i++) AddSkill(depot.Skills[i], $"技能槽 {i + 1}");
                AddSkill(depot.EnergySkill, "元素爆发");
                foreach (var passive in depot.InherentProudSkills.Where(row => row.GroupId != 0))
                {
                    var row = catalog.Levels?[passive.GroupId].FirstOrDefault(level => level.Level == 1);
                    if (row == null) notices.Add($"固有天赋组 {passive.GroupId} 未找到对应记录。");
                    passives.Add(new
                    {
                        groupId = passive.GroupId, promoteLevel = passive.PromoteLevel, id = row?.Id,
                        nameHash = row?.NameHash, descHash = row?.DescHash,
                        name = row == null ? null : Lookup(row.NameHash),
                        description = row == null ? null : Lookup(row.DescHash)
                    });
                }
            }
            if (missingText) notices.Add("部分文本尚未收录，可导入与客户端版本一致的简中 TextMap。");

            return (object)new
            {
                kind = "avatar_skills", avatarId = id, avatarName, depotId = resolvedDepotId,
                candidateDepotIds = candidateDepots, skills, passives, notices,
                textMapLoaded = textMap != null || local?.Entries.Count > 0
            };
        }
        else
        {
            bool weapon = normalized == "weapon_promotions";
            uint resolvedGroupId = groupId;
            string targetName = null;
            if (id != 0)
            {
                if (weapon)
                {
                    var row = inspection.Weapons?.FirstOrDefault(r => r.Id == id)
                        ?? throw new McpException($"Weapon ID {id} was not found in this asset. Pass a WeaponExcelConfigData assetId, or pass groupId directly.");
                    resolvedGroupId = row.PromoteId;
                    targetName = LookupChsText(row.NameHash);
                }
                else
                {
                    var row = inspection.Avatars?.Fields.FirstOrDefault(r => r.Id == id)
                        ?? throw new McpException($"Avatar ID {id} was not found in this asset. Pass an AvatarExcelConfigData assetId, or pass groupId directly.");
                    resolvedGroupId = row.AvatarPromoteId;
                    targetName = LookupChsText(row.NameHash);
                }
            }
            if (resolvedGroupId == 0)
                throw new McpException("Could not determine a promotion group ID.");

            var catalog = await LoadPromotionCatalog(item);
            var notices = new List<string>();
            var promotion = weapon ? catalog.Weapons : catalog.Avatars;
            string Lookup(uint h) => LookupChsText(h);
            if (promotion == null) notices.Add("突破配置表缺失或未通过结构校验，请将同版本的关联配置表放在一起。");
            if (catalog.Materials == null) notices.Add("材料配置表缺失或未通过结构校验，仍可查看材料 ID 与数量。");
            if (catalog.Sources == null) notices.Add("材料获取途径表缺失或未通过结构校验。");
            if (textMap == null) notices.Add("请导入简中 TextMap 以显示材料名称与游戏内获取途径。");

            bool missingText = false, missingDungeon = false;
            var stages = new List<object>();
            foreach (var row in (promotion?.Rows ?? []).Where(r => r.GroupId == resolvedGroupId).OrderBy(r => r.PromoteLevel))
            {
                var items = new List<object>();
                foreach (var cost in row.CostItems.Where(c => c.Id != 0 && c.Count != 0))
                {
                    var material = catalog.Materials?.GetValueOrDefault(cost.Id);
                    var source = catalog.Sources?.GetValueOrDefault(cost.Id);
                    var hashes = source == null ? [] : source.TextHashes.Concat(source.JumpHashes).Where(h => h != 0).Distinct().ToArray();
                    var texts = hashes.Select(Lookup).Where(t => !string.IsNullOrWhiteSpace(t) &&
                        !t.Contains("{0}", StringComparison.Ordinal) && !t.StartsWith("占位", StringComparison.Ordinal)).Distinct().ToArray();
                    var dungeonIds = source == null ? [] : source.DungeonIds.Concat(source.DungeonGroup).Where(d => d != 0).Distinct().ToArray();
                    var dungeons = dungeonIds.Select(dungeonId =>
                    {
                        var dungeon = catalog.Dungeons?.GetValueOrDefault(dungeonId);
                        var nameParts = dungeon == null ? [] : new[] { Lookup(dungeon.DisplayNameHash), Lookup(dungeon.NameHash) }
                            .Where(t => !string.IsNullOrWhiteSpace(t)).Distinct().ToArray();
                        string dName = nameParts.Length == 0 ? null : string.Join(" · ", nameParts);
                        if (dungeon == null) missingDungeon = true;
                        else if (dName == null) missingText = true;
                        return new { id = dungeonId, name = dName, nameHash = dungeon?.NameHash, displayNameHash = dungeon?.DisplayNameHash };
                    }).ToArray();
                    string mName = material == null ? null : Lookup(material.NameHash);
                    if (material != null && mName == null) missingText = true;
                    items.Add(new
                    {
                        id = cost.Id, count = cost.Count, name = mName, icon = material?.Icon,
                        description = material == null ? null : Lookup(material.DescHash),
                        sources = texts, dungeons, sourceHashes = hashes,
                        nameHash = material?.NameHash, descHash = material?.DescHash
                    });
                }
                stages.Add(new
                {
                    level = row.PromoteLevel, coinCost = row.CoinCost, unlockMaxLevel = row.UnlockMaxLevel,
                    requiredPlayerLevel = row.RequiredPlayerLevel, items
                });
            }
            if (promotion != null && stages.Count == 0) notices.Add($"突破配置中没有组 {resolvedGroupId}。");
            if (missingText) notices.Add("部分材料或副本文本未收录，请导入与客户端版本一致的简中 TextMap。");
            if (missingDungeon) notices.Add("部分副本名称尚未关联，保留副本 ID 供核对。");

            return (object)new
            {
                kind = normalized, id, name = targetName, groupId = resolvedGroupId,
                stages, notices, textMapLoaded = textMap != null
            };
        }
    }, token, allowDialog: true).Unwrap();

    [McpServerTool(Name = "lookup_textmap", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Look up Chinese TextMap entries by an array of decimal text hashes (1-200), or reverse-search loaded TextMap translations by substring query with paging (limit 1-100).")]
    private Task<DesktopTextMapLookup> LookupTextMap(CancellationToken token, uint[] hashes = null,
        string query = "", int offset = 0, int limit = 50) => OnDesktop(() =>
    {
        bool hasHashes = hashes is { Length: > 0 };
        bool hasQuery = !string.IsNullOrEmpty(query);
        if (!hasHashes && !hasQuery)
            throw new McpException("Provide either hashes (up to 200) or a non-empty query string.");
        if (hasHashes && hashes.Length > 200)
            throw new McpException("Provide at most 200 hashes per request.");
        if (offset < 0 || limit is < 1 or > 100)
            throw new McpException("Use offset >= 0 and limit between 1 and 100.");

        var local = TryGetLoadedLocalText();
        if (textMap == null && local == null)
            throw new McpException("No CHS TextMap is loaded in the desktop workspace. Import one via 映射 → 导入简中 TextMap… or place JSON files in bin/TextMap/CHS/.");

        if (hasHashes)
        {
            var entries = new List<DesktopTextMapEntry>(hashes.Length);
            foreach (var h in hashes)
            {
                if (local != null && local.TryGet(h, out var native))
                    entries.Add(new(h, native, true, "local_752"));
                else if (textMap != null && textMap.TryGet(ChineseLanguage, h, out var imported))
                    entries.Add(new(h, imported, true, "imported"));
                else
                    entries.Add(new(h, null, false, null));
            }
            return new DesktopTextMapLookup(textMap != null, textMap?.Count ?? 0, textMap?.Source, entries.Count, entries);
        }

        if (textMap == null)
            throw new McpException("Keyword search requires an imported CHS TextMap.");

        var matches = textMap.Search(ChineseLanguage, query, offset, limit, out int total)
            .Select(m => new DesktopTextMapEntry(m.Hash, m.Text, true, "imported"))
            .ToList();
        return new DesktopTextMapLookup(true, textMap.Count, textMap.Source, total, matches);
    }, token, allowDialog: true);

    private record DesktopBinDataSummary(string AssetId, string Name, string Kind, bool Recognized, string LayoutVersion,
        byte XorKey, int ByteLength, string ResolvedAssetPath, bool TextMapLoaded, int TotalRows, int Offset,
        List<object> Rows, string JsonPreview, object[] HashLinks);
    private record DesktopTextMapEntry(uint Hash, string Text, bool Found, string Source);
    private record DesktopTextMapLookup(bool Loaded, int LoadedCount, string Source, int Total, List<DesktopTextMapEntry> Entries);
}

using System.Text.Json;
using HarukaStudio;

internal static class SkillChainVerification
{
    public static void RunPromotions(string blockPath, string referenceDirectory)
    {
        if (!File.Exists(blockPath)) throw new FileNotFoundException("Game block not found.", blockPath);
        if (!Directory.Exists(referenceDirectory)) throw new DirectoryNotFoundException(referenceDirectory);
        TypeFlags.SetType(ClassIDType.MiHoYoBinData, true, true);
        TypeFlags.SetType(ClassIDType.IndexObject, true, false);
        var manager = new AssetsManager { Game = GameManager.GetGame(GameType.GI), Silent = true };
        try
        {
            manager.LoadFiles([Path.GetFullPath(blockPath)], mergeSplitAssets: false);
            var entries = manager.assetsFileList.SelectMany(file => file.Objects).OfType<IndexObject>()
                .SelectMany(index => index.AssetMap).ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.OrdinalIgnoreCase);
            byte[] Payload(string table)
            {
                string key = BinDataAssetPath.IndexHash("Data/_ExcelBinOutput/" + table).ToString("x8");
                if (!entries.TryGetValue(key, out var entry) || !entry.Object.TryGet<MiHoYoBinData>(out var bin))
                    throw new InvalidDataException($"Cannot resolve native {table}.");
                return bin.RawData;
            }
            NativePromotionResult avatarPromotions = null, weaponPromotions = null;
            foreach (bool weapon in new[] {false, true})
            {
                string table = weapon ? "WeaponPromoteExcelConfigData" : "AvatarPromoteExcelConfigData";
                byte[] payload = Payload(table);
                var parsed = NativePromotions.Inspect(payload);
                if (parsed == null || parsed.IsWeapon != weapon)
                    throw new InvalidDataException($"Could not identify {table} from its record structure.");
                var rows = parsed.Rows.ToDictionary(row => (row.GroupId, row.PromoteLevel));
                using var reference = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(referenceDirectory, table + ".json")));
                var keys = new HashSet<(uint, uint)>();
                foreach (var json in reference.RootElement.EnumerateArray())
                {
                    uint group = UInt(json, weapon ? "weaponPromoteId" : "avatarPromoteId");
                    uint level = UInt(json, "promoteLevel");
                    if (!keys.Add((group, level)) || !rows.TryGetValue((group, level), out var row))
                        throw new InvalidDataException($"{table}: duplicate reference or missing native group {group}, level {level}.");
                    void Check(bool matches, string field)
                    {
                        if (!matches) throw new InvalidDataException($"{table} group {group}, level {level}: {field} differs.");
                    }
                    Check(row.CoinCost == UInt(json, weapon ? "coinCost" : "scoinCost"), "coin cost");
                    Check(row.UnlockMaxLevel == UInt(json, "unlockMaxLevel"), "unlockMaxLevel");
                    Check(row.RequiredPlayerLevel == UInt(json, "requiredPlayerLevel"), "requiredPlayerLevel");
                    Check(row.CostItems.SequenceEqual(json.GetProperty("costItems").EnumerateArray()
                        .Select(item => new NativePromotionCost(UInt(item, "id"), UInt(item, "count")))), "costItems");
                }
                if (!parsed.IsBeta752 && rows.Count != keys.Count)
                    throw new InvalidDataException($"{table}: native and reference counts differ.");
                if (NativePromotions.Inspect(payload.AsSpan(0, payload.Length - 1)) != null)
                    throw new InvalidDataException($"{table}: truncated payload accepted.");
                Console.WriteLine($"{table}: {keys.Count} shared group/level rows match all decoded fields; " +
                    $"{rows.Count - keys.Count} additional rows; truncation rejected.");
                if (weapon) weaponPromotions = parsed;
                else avatarPromotions = parsed;
            }
            var avatars = BinDataAvatarProbe.Inspect(Payload("AvatarExcelConfigData"))
                ?? throw new InvalidDataException("Cannot parse native AvatarExcelConfigData.");
            var groups = avatarPromotions.Rows.Select(row => row.GroupId).ToHashSet();
            CheckLinks("avatar to promotion group", avatars.Fields.Select(row => row.AvatarPromoteId), groups.Contains);
            var weaponBytes = Payload("WeaponExcelConfigData");
            var weapons = NativeWeapons.Inspect(weaponBytes)?.ToDictionary(row => row.Id)
                ?? throw new InvalidDataException("Cannot parse native WeaponExcelConfigData.");
            VerifyTable(referenceDirectory, "WeaponExcelConfigData", "id", weapons, (json, row, check) =>
            {
                check(row.NameHash == UInt(json, "nameTextMapHash"), "nameTextMapHash");
                check(row.DescHash == UInt(json, "descTextMapHash"), "descTextMapHash");
                check(row.Icon == json.GetProperty("icon").GetString(), "icon");
                check(row.RankLevel == UInt(json, "rankLevel"), "rankLevel");
                check(row.PromoteId == UInt(json, "weaponPromoteId"), "weaponPromoteId");
            }, allowAdditionalNativeRows: weaponPromotions.IsBeta752);
            var weaponGroups = weaponPromotions.Rows.Select(row => row.GroupId).ToHashSet();
            CheckLinks("weapon to promotion group", weapons.Values.Select(row => row.PromoteId), weaponGroups.Contains);
            if (NativeWeapons.Inspect(weaponBytes.AsSpan(0, weaponBytes.Length - 1)) != null)
                throw new InvalidDataException("WeaponExcelConfigData: truncated payload accepted.");
            bool beta = weaponPromotions.IsBeta752;
            var materials = NativeMaterials.Inspect(Payload("MaterialExcelConfigData"))?.ToDictionary(row => row.Id)
                ?? throw new InvalidDataException("Cannot parse native MaterialExcelConfigData.");
            VerifyTable(referenceDirectory, "MaterialExcelConfigData", "id", materials, (json, row, check) =>
            {
                check(row.NameHash == UInt(json, "nameTextMapHash"), "nameTextMapHash");
                check(row.DescHash == UInt(json, "descTextMapHash"), "descTextMapHash");
                check(row.Icon == (json.TryGetProperty("icon", out var icon) ? icon.GetString() : null), "icon");
            }, allowAdditionalNativeRows: beta);
            var sourceBytes = Payload("MaterialSourceDataExcelConfigData");
            var sources = NativeMaterialSources.Read(sourceBytes)?.ToDictionary(row => row.Id)
                ?? throw new InvalidDataException("Cannot parse native MaterialSourceDataExcelConfigData.");
            VerifyTable(referenceDirectory, "MaterialSourceDataExcelConfigData", "id", sources, (json, row, check) =>
            {
                check(row.TextHashes.SequenceEqual(UInts(json, "textList")), "textList");
                check(row.JumpHashes.SequenceEqual(UInts(json, "jumpDescs")), "jumpDescs");
                check(row.DungeonIds.SequenceEqual(UInts(json, "dungeonList")), "dungeonList");
                check(row.DungeonGroup.SequenceEqual(UInts(json, "dungeonGroup")), "dungeonGroup");
            }, allowAdditionalNativeRows: beta);
            if (NativeMaterialSources.Read(sourceBytes.AsSpan(0, sourceBytes.Length - 1)) != null)
                throw new InvalidDataException("MaterialSourceDataExcelConfigData: truncated payload accepted.");
            var dungeonBytes = Payload("DungeonExcelConfigData");
            var dungeons = NativeDungeons.Inspect(dungeonBytes)?.ToDictionary(row => row.Id)
                ?? throw new InvalidDataException("Cannot parse native DungeonExcelConfigData.");
            using var dungeonReference = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(referenceDirectory, "DungeonExcelConfigData.json")));
            int sharedDungeons = 0;
            foreach (var json in dungeonReference.RootElement.EnumerateArray())
            {
                uint id = UInt(json, "id");
                // This beta removes ID 48. Its encoded ID and both description
                // hashes are absent from the native payload; all other old IDs remain.
                if (beta && id == 48)
                {
                    if (dungeons.ContainsKey(id)) throw new InvalidDataException("Expected removed beta dungeon ID 48 to be absent.");
                    Console.WriteLine("DungeonExcelConfigData: verified beta removal of reference ID 48.");
                    continue;
                }
                if (!dungeons.TryGetValue(id, out var row) || row.NameHash != UInt(json, "nameTextMapHash") ||
                    row.DescHash != UInt(json, "descTextMapHash") || row.DisplayNameHash != UInt(json, "displayNameTextMapHash"))
                    throw new InvalidDataException($"DungeonExcelConfigData ID {id}: missing record or text fields differ.");
                sharedDungeons++;
            }
            if (!beta && sharedDungeons != dungeons.Count) throw new InvalidDataException("DungeonExcelConfigData: live count differs.");
            if (NativeDungeons.Inspect(dungeonBytes.AsSpan(0, dungeonBytes.Length - 1)) != null)
                throw new InvalidDataException("DungeonExcelConfigData: truncated payload accepted.");
            Console.WriteLine($"DungeonExcelConfigData: {sharedDungeons} shared rows match; {dungeons.Count - sharedDungeons} additional native rows.");
            var costs = avatarPromotions.Rows.Concat(weaponPromotions.Rows).SelectMany(row => row.CostItems).Select(item => item.Id);
            CheckLinks("promotion cost to material", costs, materials.ContainsKey);
            CheckLinks("material source to material", sources.Keys, materials.ContainsKey);
            using var sourceReference = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(referenceDirectory, "MaterialSourceDataExcelConfigData.json")));
            var referenceDungeonIds = dungeonReference.RootElement.EnumerateArray().Select(row => UInt(row, "id")).ToHashSet();
            var referenceMissing = sourceReference.RootElement.EnumerateArray().SelectMany(row => UInts(row, "dungeonList"))
                .Where(id => id != 0 && !referenceDungeonIds.Contains(id)).ToHashSet();
            var dungeonLinks = sources.Values.SelectMany(row => row.DungeonIds).Where(id => id != 0).ToArray();
            var missingDungeons = dungeonLinks.Where(id => !dungeons.ContainsKey(id)).Distinct().Order().ToArray();
            if (missingDungeons.Any(id => !referenceMissing.Contains(id)))
                throw new InvalidDataException("A native material source references an unexpected missing dungeon.");
            Console.WriteLine($"material source to dungeon: {dungeonLinks.Count(dungeons.ContainsKey)} references resolve; " +
                $"existing unresolved reference IDs also present in the supplied export: {string.Join(", ", missingDungeons)}.");
            Console.WriteLine("PASS: Promotion costs, weapons, material identity, source descriptions and dungeon text fields match shared references; links introduce no unexplained missing targets.");
        }
        finally
        {
            manager.Clear();
        }
    }

    public static void Run(string blockPath, string referenceDirectory, bool beta = false)
    {
        if (!File.Exists(blockPath)) throw new FileNotFoundException("Game block not found.", blockPath);
        if (!Directory.Exists(referenceDirectory)) throw new DirectoryNotFoundException(referenceDirectory);
        TypeFlags.SetType(ClassIDType.MiHoYoBinData, true, true);
        TypeFlags.SetType(ClassIDType.IndexObject, true, false);
        var manager = new AssetsManager { Game = GameManager.GetGame(GameType.GI), Silent = true };
        try
        {
            manager.LoadFiles([Path.GetFullPath(blockPath)], mergeSplitAssets: false);
            var avatarEntry = manager.assetsFileList.SelectMany(f => f.Objects).OfType<IndexObject>()
                .SelectMany(index => index.AssetMap)
                .Single(entry => entry.Key.Equals("9930d6e8", StringComparison.OrdinalIgnoreCase));
            if (!avatarEntry.Value.Object.TryGet<MiHoYoBinData>(out var bin))
                throw new InvalidDataException("Cannot resolve the 7.2 AvatarExcelConfigData object.");
            var inspection = BinDataInspector.Inspect(bin.RawData, 0x93);
            if (inspection.Avatars == null || inspection.Avatars.IsBeta752 != beta || inspection.XorKey != 0 ||
                BinDataAssetPath.Resolve(avatarEntry.Key, inspection) != "Data/_ExcelBinOutput/AvatarExcelConfigData")
                throw new InvalidDataException("The avatar table failed raw payload or path validation.");

            var avatars = inspection.Avatars.Fields.ToDictionary(row => row.Id);
            var catalog = NativeSkillCatalog.Load(bin.assetsFile).GetAwaiter().GetResult();
            if (catalog.Depots == null || catalog.Skills == null || catalog.Levels == null)
                throw new InvalidDataException("The native skill catalog could not resolve all three companion tables.");
            var levels = catalog.Levels.SelectMany(group => group).ToDictionary(row => row.Id);

            var referenceAvatars = VerifyTable(referenceDirectory, "AvatarExcelConfigData", "id", avatars, (json, row, check) =>
            {
                check(row.NameHash == UInt(json, "nameTextMapHash"), "nameTextMapHash");
                check(row.DescHash == UInt(json, "descTextMapHash"), "descTextMapHash");
                check(row.Icon == json.GetProperty("iconName").GetString(), "iconName");
                check(row.SideIcon == json.GetProperty("sideIconName").GetString(), "sideIconName");
                check(row.SkillDepotId == UInt(json, "skillDepotId"), "skillDepotId");
                check(row.AvatarPromoteId == UInt(json, "avatarPromoteId"), "avatarPromoteId");
                check(row.CandSkillDepotIds.SequenceEqual(UInts(json, "candSkillDepotIds")), "candSkillDepotIds");
            }, allowAdditionalNativeRows: beta);
            VerifyTable(referenceDirectory, "AvatarSkillDepotExcelConfigData", "id", catalog.Depots, (json, row, check) =>
            {
                check(row.Skills.SequenceEqual(UInts(json, "skills")), "skills");
                check(row.EnergySkill == UInt(json, "energySkill"), "energySkill");
                var inherent = json.GetProperty("inherentProudSkillOpens").EnumerateArray()
                    .Select(open => new NativeProudSkillOpen(UInt(open, "proudSkillGroupId"), UInt(open, "needAvatarPromoteLevel")));
                check(row.InherentProudSkills.SequenceEqual(inherent), "inherentProudSkillOpens");
            }, allowAdditionalNativeRows: beta);
            VerifyTable(referenceDirectory, "AvatarSkillExcelConfigData", "id", catalog.Skills, (json, row, check) =>
            {
                check(row.NameHash == UInt(json, "nameTextMapHash"), "nameTextMapHash");
                check(row.DescHash == UInt(json, "descTextMapHash"), "descTextMapHash");
                check(row.ProudSkillGroupId == UInt(json, "proudSkillGroupId"), "proudSkillGroupId");
                string referenceIcon = json.TryGetProperty("skillIcon", out var icon) ? icon.GetString() : null;
                if (beta && row.Icon != referenceIcon)
                {
                    // These are observed content changes in the beta payload, not
                    // exceptions in the parser. Unexpected differences still fail.
                    var knownChange = row.Id switch
                    {
                        20705 => (Old: "Skill_S_Mitya_01", New: "Skill_TPS_Shoot_A_SniperRifle"),
                        20708 => (Old: "Skill_S_Odette_02", New: "Skill_TPS_Shoot_E_SniperRifle_LockTarget"),
                        _ => (Old: (string)null, New: (string)null)
                    };
                    check(knownChange.New != null && referenceIcon == knownChange.Old && row.Icon == knownChange.New,
                        "skillIcon (unexpected cross-version difference)");
                    Console.WriteLine($"AvatarSkillExcelConfigData ID {row.Id}: verified beta icon change {referenceIcon} -> {row.Icon}.");
                }
                else check(row.Icon == referenceIcon, "skillIcon");
                check(row.CdTime == (json.TryGetProperty("cdTime", out var cd) ? cd.GetSingle() : null), "cdTime");
            }, allowAdditionalNativeRows: beta);
            VerifyTable(referenceDirectory, "ProudSkillExcelConfigData", "proudSkillId", levels, (json, row, check) =>
            {
                check(row.GroupId == UInt(json, "proudSkillGroupId"), "proudSkillGroupId");
                check(row.Level == UInt(json, "level"), "level");
                check(row.NameHash == UInt(json, "nameTextMapHash"), "nameTextMapHash");
                check(row.DescHash == UInt(json, "descTextMapHash"), "descTextMapHash");
                check(row.ParameterDescriptions.SequenceEqual(UInts(json, "paramDescList")), "paramDescList");
                var parameters = json.GetProperty("paramList").EnumerateArray().Select(value => value.GetSingle()).ToArray();
                check(row.Parameters.Length == parameters.Length + (beta ? 5 : 0), "paramList length");
                check(row.Parameters.Take(parameters.Length).Select(BitConverter.SingleToUInt32Bits)
                    .SequenceEqual(parameters.Select(BitConverter.SingleToUInt32Bits)), "paramList");
                if (beta) check(row.Parameters.Skip(parameters.Length).All(value => BitConverter.SingleToUInt32Bits(value) == 0), "additional parameter slots");
            }, allowAdditionalNativeRows: beta);

            CheckLinks("avatar to depot", avatars.Values.SelectMany(row => row.CandSkillDepotIds.Prepend(row.SkillDepotId)), catalog.Depots.ContainsKey);
            CheckLinks("depot to skill", catalog.Depots.Values.SelectMany(row => row.Skills.Append(row.EnergySkill)), catalog.Skills.ContainsKey);
            CheckLinks("skill to talent group", catalog.Skills.Values.Select(row => row.ProudSkillGroupId), catalog.Levels.Contains);
            CheckLinks("depot to inherent talent group", catalog.Depots.Values.SelectMany(row => row.InherentProudSkills).Select(open => open.GroupId), catalog.Levels.Contains);
            if (beta)
            {
                foreach (var row in avatars.Values.Where(row => !referenceAvatars.Contains(row.Id)))
                {
                    var depotIds = row.CandSkillDepotIds.Prepend(row.SkillDepotId).Where(id => id != 0).Distinct();
                    foreach (uint depotId in depotIds)
                    {
                        var depot = catalog.Depots[depotId];
                        Console.WriteLine($"Additional avatar {row.Id} ({row.SideIcon}), depot {depotId}: " +
                            $"{depot.Skills.Append(depot.EnergySkill).Count(id => id != 0)} skill references, " +
                            $"{depot.InherentProudSkills.Count(open => open.GroupId != 0)} inherent talent references resolve.");
                    }
                }
            }
            Console.WriteLine(beta
                ? "PASS: All shared rows in the four beta tables match the supplied JSON; all nonzero references, including additional avatars, resolve."
                : "PASS: All four native skill-chain tables match the supplied JSON and all nonzero references resolve.");
        }
        finally
        {
            manager.Clear();
        }
    }

    private static HashSet<uint> VerifyTable<T>(string directory, string name, string idField, IReadOnlyDictionary<uint, T> decoded,
        Action<JsonElement, T, Action<bool, string>> compare, bool allowAdditionalNativeRows = false)
    {
        using var stream = File.OpenRead(Path.Combine(directory, name + ".json"));
        using var document = JsonDocument.Parse(stream);
        var ids = new HashSet<uint>();
        foreach (var json in document.RootElement.EnumerateArray())
        {
            uint id = json.GetProperty(idField).GetUInt32();
            if (!ids.Add(id) || !decoded.TryGetValue(id, out var row))
                throw new InvalidDataException($"{name} has a duplicate reference ID or a missing native row for {id}.");
            compare(json, row, (matches, field) =>
            {
                if (!matches) throw new InvalidDataException($"{name} ID {id}: native field {field} differs from reference.");
            });
        }
        if (!allowAdditionalNativeRows && ids.Count != decoded.Count)
            throw new InvalidDataException($"{name}: native row count {decoded.Count} differs from reference {ids.Count}.");
        Console.WriteLine(allowAdditionalNativeRows
            ? $"{name}: {ids.Count} shared rows match; {decoded.Count - ids.Count} additional native rows."
            : $"{name}: {ids.Count} rows match.");
        return ids;
    }

    private static uint UInt(JsonElement json, string field) =>
        json.TryGetProperty(field, out var value) ? value.GetUInt32() : 0;

    private static IEnumerable<uint> UInts(JsonElement json, string field) =>
        json.TryGetProperty(field, out var values) ? values.EnumerateArray().Select(value => value.GetUInt32()) : [];

    private static void CheckLinks(string label, IEnumerable<uint> ids, Func<uint, bool> exists)
    {
        int count = 0;
        foreach (uint id in ids.Where(id => id != 0))
        {
            if (!exists(id)) throw new InvalidDataException($"Missing {label} target {id}.");
            count++;
        }
        Console.WriteLine($"{label}: {count} references resolve.");
    }
}

using System.Text.Json;
using HarukaStudio;

internal static class SkillChainVerification
{
    public static void Run(string blockPath, string referenceDirectory)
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
            if (inspection.Avatars == null || inspection.XorKey != 0 ||
                BinDataAssetPath.Resolve(avatarEntry.Key, inspection) != "Data/_ExcelBinOutput/AvatarExcelConfigData")
                throw new InvalidDataException("The avatar table failed raw payload or path validation.");

            var avatars = inspection.Avatars.Fields.ToDictionary(row => row.Id);
            var catalog = NativeSkillCatalog.Load(bin.assetsFile).GetAwaiter().GetResult();
            if (catalog.Depots == null || catalog.Skills == null || catalog.Levels == null)
                throw new InvalidDataException("The native skill catalog could not resolve all three companion tables.");
            var levels = catalog.Levels.SelectMany(group => group).ToDictionary(row => row.Id);

            VerifyTable(referenceDirectory, "AvatarExcelConfigData", "id", avatars, (json, row, check) =>
            {
                check(row.NameHash == UInt(json, "nameTextMapHash"), "nameTextMapHash");
                check(row.DescHash == UInt(json, "descTextMapHash"), "descTextMapHash");
                check(row.Icon == json.GetProperty("iconName").GetString(), "iconName");
                check(row.SideIcon == json.GetProperty("sideIconName").GetString(), "sideIconName");
                check(row.SkillDepotId == UInt(json, "skillDepotId"), "skillDepotId");
                check(row.CandSkillDepotIds.SequenceEqual(UInts(json, "candSkillDepotIds")), "candSkillDepotIds");
            });
            VerifyTable(referenceDirectory, "AvatarSkillDepotExcelConfigData", "id", catalog.Depots, (json, row, check) =>
            {
                check(row.Skills.SequenceEqual(UInts(json, "skills")), "skills");
                check(row.EnergySkill == UInt(json, "energySkill"), "energySkill");
                var inherent = json.GetProperty("inherentProudSkillOpens").EnumerateArray()
                    .Select(open => new NativeProudSkillOpen(UInt(open, "proudSkillGroupId"), UInt(open, "needAvatarPromoteLevel")));
                check(row.InherentProudSkills.SequenceEqual(inherent), "inherentProudSkillOpens");
            });
            VerifyTable(referenceDirectory, "AvatarSkillExcelConfigData", "id", catalog.Skills, (json, row, check) =>
            {
                check(row.NameHash == UInt(json, "nameTextMapHash"), "nameTextMapHash");
                check(row.DescHash == UInt(json, "descTextMapHash"), "descTextMapHash");
                check(row.ProudSkillGroupId == UInt(json, "proudSkillGroupId"), "proudSkillGroupId");
                check(row.Icon == (json.TryGetProperty("skillIcon", out var icon) ? icon.GetString() : null), "skillIcon");
                check(row.CdTime == (json.TryGetProperty("cdTime", out var cd) ? cd.GetSingle() : null), "cdTime");
            });
            VerifyTable(referenceDirectory, "ProudSkillExcelConfigData", "proudSkillId", levels, (json, row, check) =>
            {
                check(row.GroupId == UInt(json, "proudSkillGroupId"), "proudSkillGroupId");
                check(row.Level == UInt(json, "level"), "level");
                check(row.NameHash == UInt(json, "nameTextMapHash"), "nameTextMapHash");
                check(row.DescHash == UInt(json, "descTextMapHash"), "descTextMapHash");
                check(row.ParameterDescriptions.SequenceEqual(UInts(json, "paramDescList")), "paramDescList");
                check(row.Parameters.SequenceEqual(json.GetProperty("paramList").EnumerateArray().Select(value => value.GetSingle())), "paramList");
            });

            CheckLinks("avatar to depot", avatars.Values.SelectMany(row => row.CandSkillDepotIds.Prepend(row.SkillDepotId)), catalog.Depots.ContainsKey);
            CheckLinks("depot to skill", catalog.Depots.Values.SelectMany(row => row.Skills.Append(row.EnergySkill)), catalog.Skills.ContainsKey);
            CheckLinks("skill to talent group", catalog.Skills.Values.Select(row => row.ProudSkillGroupId), catalog.Levels.Contains);
            CheckLinks("depot to inherent talent group", catalog.Depots.Values.SelectMany(row => row.InherentProudSkills).Select(open => open.GroupId), catalog.Levels.Contains);
            Console.WriteLine("PASS: All four native skill-chain tables match the supplied JSON and all nonzero references resolve.");
        }
        finally
        {
            manager.Clear();
        }
    }

    private static void VerifyTable<T>(string directory, string name, string idField, IReadOnlyDictionary<uint, T> decoded,
        Action<JsonElement, T, Action<bool, string>> compare)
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
        if (ids.Count != decoded.Count)
            throw new InvalidDataException($"{name}: native row count {decoded.Count} differs from reference {ids.Count}.");
        Console.WriteLine($"{name}: {ids.Count} rows match.");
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

using System.Text.Json;

namespace HarukaStudio.Desktop;

internal sealed partial class Workspace
{
    private BinDataAvatarResult previewAvatars;
    private SerializedFile skillFile;
    private Task<NativeSkillCatalog> skillCatalog;
    private SerializedFile betaFile;
    private Task<BetaDanicaSkills> betaSkills;

    private static bool IsBetaDanica(BinDataAvatarField row) =>
        row.Id == 10000147 && row.SkillDepotId == 14701 && row.NameHash == 2044438002 && row.DescHash == 3781395705;

    private Task<BetaDanicaSkills> LoadBetaSkills(SerializedFile file)
    {
        if (betaFile != file || betaSkills == null || betaSkills.IsFaulted)
        {
            betaSkills = BetaDanicaSkills.Load(file);
            betaFile = file;
        }
        return betaSkills;
    }

    private const string MissingBetaText = "未能读取或校验达妮卡的测试服数据。请从同一套 7.2.52 客户端打开角色表，并确认 blocks/01/36619619.blk 可访问。";

    private async Task SendBetaAvatarText()
    {
        if (previewAvatars?.IsBeta752 != true || !previewAvatars.Fields.Any(IsBetaDanica)) return;
        int revision = previewRevision;
        try
        {
            var data = await LoadBetaSkills(currentAsset.Asset.assetsFile);
            if (disposed || revision != previewRevision) return;
            Send(new { type = "betaAvatarText", revision, name = data.AvatarName, description = data.AvatarDescription,
                source = data.SourcePath }, "preview");
        }
        catch (Exception ex)
        {
            Logger.Warning("Could not read beta avatar text: " + ex.Message);
            if (!disposed && revision == previewRevision)
                Send(new { type = "betaAvatarText", revision, notice = MissingBetaText }, "preview");
        }
    }

    private async Task SendAvatarSkills(JsonElement message)
    {
        int revision = previewRevision;
        uint avatarId = (uint)message.Int("avatarId"), depotId = (uint)message.Int("depotId");
        var avatar = previewAvatars?.Fields.FirstOrDefault(a => a.Id == avatarId);
        if (avatar == null || (depotId != avatar.SkillDepotId && !avatar.CandSkillDepotIds.Contains(depotId))) return;
        var file = currentAsset.Asset.assetsFile;
        bool isBeta = previewAvatars.IsBeta752;
        try
        {
            if (isBeta)
            {
                if (!IsBetaDanica(avatar) || depotId != avatar.SkillDepotId) return;
                var data = await LoadBetaSkills(file);
                if (disposed || revision != previewRevision) return;
                var active = data.Entries.Where(e => !e.IsPassive).Select(e => new
                {
                    id = e.Id, slot = e.Slot, nameHash = e.NameHash, descHash = e.DescHash,
                    name = e.Name, description = e.Description
                });
                var inherent = data.Entries.Where(e => e.IsPassive).Select(e => new
                {
                    id = e.Id, groupId = e.GroupId, promoteLevel = e.PromoteLevel, nameHash = e.NameHash,
                    descHash = e.DescHash, name = e.Name, description = e.Description
                });
                Send(new { type = "avatarSkills", revision, avatarId, depotId, skills = active, passives = inherent,
                    source = data.SourcePath, notices = Array.Empty<string>() }, "preview");
                return;
            }
            if (skillFile != file || skillCatalog == null)
            {
                skillFile = file;
                skillCatalog = NativeSkillCatalog.Load(file);
            }
            var catalog = await skillCatalog;
            if (disposed || revision != previewRevision) return;
            string Lookup(uint hash) => textMap != null && textMap.TryGet(ChineseLanguage, hash, out var value) ? value : null;
            var notices = new List<string>();
            var skills = new List<object>();
            var passives = new List<object>();
            if (catalog.Depots == null) notices.Add("同一资源文件内的技能组表缺失或未通过格式校验。");
            else if (!catalog.Depots.TryGetValue(depotId, out var depot)) notices.Add($"技能组表中没有编号 {depotId}。");
            else
            {
                if (catalog.Skills == null) notices.Add("同一资源文件内的技能表缺失或未通过格式校验。");
                if (catalog.Levels == null) notices.Add("同一资源文件内的天赋等级表缺失或未通过格式校验。");
                void AddSkill(uint id, string slot)
                {
                    if (id == 0) return;
                    if (catalog.Skills == null || !catalog.Skills.TryGetValue(id, out var skill))
                    {
                        notices.Add($"{slot}引用技能 {id}，当前未找到对应记录。");
                        return;
                    }
                    var levels = catalog.Levels?[skill.ProudSkillGroupId].OrderBy(row => row.Level).Select(row => new
                    {
                        id = row.Id, level = row.Level, parameters = row.Parameters,
                        labels = row.ParameterDescriptions.Select(hash => new { hash, text = Lookup(hash) })
                    });
                    skills.Add(new
                    {
                        id, slot, groupId = skill.ProudSkillGroupId, nameHash = skill.NameHash, descHash = skill.DescHash,
                        name = Lookup(skill.NameHash), description = Lookup(skill.DescHash),
                        icon = skill.Icon, cooldown = skill.CdTime, levels
                    });
                }
                for (int i = 0; i < depot.Skills.Count; i++) AddSkill(depot.Skills[i], $"技能槽 {i + 1}");
                AddSkill(depot.EnergySkill, "元素爆发");
                foreach (var passive in depot.InherentProudSkills.Where(p => p.GroupId != 0))
                {
                    var row = catalog.Levels?[passive.GroupId].FirstOrDefault(r => r.Level == 1);
                    passives.Add(new
                    {
                        groupId = passive.GroupId, promoteLevel = passive.PromoteLevel, id = row?.Id,
                        nameHash = row?.NameHash, descHash = row?.DescHash,
                        name = row == null ? null : Lookup(row.NameHash),
                        description = row == null ? null : Lookup(row.DescHash)
                    });
                }
            }
            Send(new { type = "avatarSkills", revision, avatarId, depotId, skills, passives, notices }, "preview");
        }
        catch (Exception ex)
        {
            Logger.Warning("Could not read native avatar skills: " + ex.Message);
            if (!disposed && revision == previewRevision)
                Send(new { type = "avatarSkills", revision, avatarId, depotId, skills = Array.Empty<object>(),
                    passives = Array.Empty<object>(), notices = new[] { isBeta ? MissingBetaText : "技能数据读取失败。可在调试日志中查看原因。" } }, "preview");
        }
    }
}

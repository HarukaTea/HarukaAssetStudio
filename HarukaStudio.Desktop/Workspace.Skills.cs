using System.IO;
using System.Text.Json;

namespace HarukaStudio.Desktop;

internal sealed partial class Workspace
{
    private BinDataAvatarResult previewAvatars;
    private IReadOnlyList<NativeSkillDepotRow> previewDepots;
    private SerializedFile skillFile;
    private string skillRawFolder;
    private Task<NativeSkillCatalog> skillCatalog;
    private SerializedFile localTextFile;
    private Task<LocalTextMap752> localSkillText;

    private Task<NativeSkillCatalog> LoadSkillCatalog(AssetItem asset)
    {
        if (asset.SourceFile is { } file)
        {
            if (skillFile != file || skillCatalog == null || skillCatalog.IsFaulted)
            {
                skillFile = file;
                skillRawFolder = null;
                skillCatalog = NativeSkillCatalog.Load(file);
            }
        }
        else
        {
            var folder = Path.GetDirectoryName(asset.RawSourcePath);
            if (skillFile != null || !string.Equals(skillRawFolder, folder, StringComparison.OrdinalIgnoreCase) ||
                skillCatalog == null || skillCatalog.IsFaulted)
            {
                // Capture parsed immutable reports while the workspace owns its assets.
                var readReports = CaptureRawReports(folder);
                skillFile = null;
                skillRawFolder = folder;
                skillCatalog = Task.Run(() => NativeSkillCatalog.FromInspections(readReports()));
            }
        }
        return skillCatalog;
    }

    private async Task<LocalTextMap752> LoadLocalSkillText(SerializedFile file)
    {
        if (file == null) return null;
        try
        {
            if (localTextFile != file || localSkillText == null || localSkillText.IsFaulted)
            {
                localTextFile = file;
                localSkillText = LocalTextMap752.Load(file);
            }
            return await localSkillText;
        }
        catch (Exception ex)
        {
            Logger.Warning("Could not read local skill TextMap: " + ex.Message);
            return null;
        }
    }

    private async Task SendNativeAvatarText()
    {
        if (previewAvatars?.IsBeta752 != true || currentAsset?.SourceFile is not { } file) return;
        int revision = previewRevision;
        var fields = previewAvatars.Fields;
        var data = await LoadLocalSkillText(file);
        if (disposed || revision != previewRevision) return;
        string Lookup(uint hash) => data != null && data.TryGet(hash, out var text) ? text : null;
        var avatars = fields.Select(row => new
        {
            id = row.Id, name = Lookup(row.NameHash), description = Lookup(row.DescHash)
        }).Where(row => row.name != null || row.description != null).ToArray();
        string notice = avatars.Length == 0
            ? "未找到可关联的本机角色原文。可以导入同版本的简中 TextMap。"
            : "已关联本机已验证的部分角色原文，其他文本按当前导入词典查询。";
        Send(new { type = "nativeAvatarText", revision, avatars,
            source = data?.Entries.Count > 0 ? data.SourcePath : null, notice }, "preview");
    }

    private async Task SendAvatarSkills(JsonElement message)
    {
        int revision = previewRevision;
        uint avatarId = (uint)message.Int("avatarId"), depotId = (uint)message.Int("depotId");
        var asset = currentAsset;
        if (asset == null) return;
        if (avatarId == 0)
        {
            if (previewDepots == null || !previewDepots.Any(row => row.Id == depotId)) return;
        }
        else
        {
            var avatar = previewAvatars?.Fields.FirstOrDefault(row => row.Id == avatarId);
            if (avatar == null || (depotId != avatar.SkillDepotId && !avatar.CandSkillDepotIds.Contains(depotId))) return;
        }

        try
        {
            var catalogTask = LoadSkillCatalog(asset);
            var localTask = previewBinData?.LayoutVersion != "7.2.52"
                ? Task.FromResult<LocalTextMap752>(null) : LoadLocalSkillText(asset.SourceFile);
            var catalog = await catalogTask;
            var local = await localTask;
            if (disposed || revision != previewRevision) return;
            var imported = textMap;
            bool missingText = false;
            string Lookup(uint hash)
            {
                if (hash == 0) return null;
                if (local != null && local.TryGet(hash, out var native)) return native;
                if (imported != null && imported.TryGet(ChineseLanguage, hash, out var text)) return text;
                missingText = true;
                return null;
            }

            var notices = new List<string>();
            var skills = new List<object>();
            var passives = new List<object>();
            if (catalog.Depots == null) notices.Add("关联的技能组表缺失或未通过格式校验。");
            else if (!catalog.Depots.TryGetValue(depotId, out var depot)) notices.Add($"技能组表中没有编号 {depotId}。");
            else
            {
                if (catalog.Skills == null) notices.Add("关联的技能表缺失或未通过格式校验。");
                if (catalog.Levels == null) notices.Add("关联的天赋等级表缺失或未通过格式校验。");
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
                        labels = row.ParameterDescriptions.Select(hash => new { hash, text = Lookup(hash) }).ToArray()
                    }).ToArray();
                    skills.Add(new
                    {
                        id, slot, groupId = skill.ProudSkillGroupId, nameHash = skill.NameHash, descHash = skill.DescHash,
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
            var sources = new List<string>();
            if (local?.Entries.Count > 0) sources.Add("本机已验证的部分简中原文" + Environment.NewLine + local.SourcePath);
            if (imported != null) sources.Add("已加载的简中 TextMap" + Environment.NewLine + imported.Source);
            string source = sources.Count == 0 ? null : string.Join(Environment.NewLine, sources);
            Send(new { type = "avatarSkills", revision, avatarId, depotId, skills, passives, notices, source }, "preview");
        }
        catch (Exception ex)
        {
            Logger.Warning("Could not read native avatar skills: " + ex.Message);
            if (!disposed && revision == previewRevision)
                Send(new { type = "avatarSkills", revision, avatarId, depotId, skills = Array.Empty<object>(),
                    passives = Array.Empty<object>(), notices = new[] { "技能数据读取失败。请确认同目录的配置表版本一致且每张表只有一份不同内容，详情可查看调试日志。" } }, "preview");
        }
    }
}

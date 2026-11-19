using System.IO;
using System.Text.Json;

namespace HarukaStudio.Desktop;

internal sealed partial class Workspace
{
    private BinDataInspection previewBinData;
    private SerializedFile promotionFile;
    private string promotionRawFolder;
    private Task<NativePromotionCatalog> promotionCatalog;

    private Task<NativePromotionCatalog> LoadPromotionCatalog(AssetItem asset)
    {
        if (asset.SourceFile is { } file)
        {
            if (promotionFile != file || promotionCatalog == null || promotionCatalog.IsFaulted)
            {
                promotionFile = file;
                promotionRawFolder = null;
                promotionCatalog = NativePromotionCatalog.Load(file);
            }
        }
        else
        {
            string folder = Path.GetDirectoryName(asset.RawSourcePath);
            if (promotionFile != null || !string.Equals(folder, promotionRawFolder, StringComparison.OrdinalIgnoreCase) ||
                promotionCatalog == null || promotionCatalog.IsFaulted)
            {
                var readReports = CaptureRawReports(folder);
                promotionFile = null;
                promotionRawFolder = folder;
                promotionCatalog = Task.Run(() => NativePromotionCatalog.FromInspections(readReports()));
            }
        }
        return promotionCatalog;
    }

    private async Task SendPromotions(JsonElement message)
    {
        int revision = previewRevision;
        string kind = message.Text("kind");
        if (kind is not ("avatar" or "weapon") || currentAsset == null) return;
        uint id = (uint)message.Int("id"), groupId = (uint)message.Int("groupId");
        bool weapon = kind == "weapon";
        var asset = currentAsset;
        if (id != 0)
        {
            groupId = weapon ? previewBinData?.Weapons?.FirstOrDefault(r => r.Id == id)?.PromoteId ?? 0
                : previewAvatars?.Fields.FirstOrDefault(r => r.Id == id)?.AvatarPromoteId ?? 0;
            if (groupId == 0) return;
        }
        else if (previewBinData?.Promotions is not { } table || table.IsWeapon != weapon ||
            !table.Rows.Any(r => r.GroupId == groupId)) return;

        try
        {
            var catalog = await LoadPromotionCatalog(asset);
            if (disposed || revision != previewRevision) return;
            var notices = new List<string>();
            var promotion = weapon ? catalog.Weapons : catalog.Avatars;
            string Lookup(uint hash) => hash != 0 && textMap != null && textMap.TryGet(ChineseLanguage, hash, out var text) ? text : null;
            if (promotion == null) notices.Add("突破配置表缺失或未通过结构校验，请将同版本的关联配置表放在一起。");
            if (catalog.Materials == null) notices.Add("材料配置表缺失或未通过结构校验，仍可查看材料 ID 与数量。");
            if (catalog.Sources == null) notices.Add("材料获取途径表缺失或未通过结构校验。");
            if (textMap == null) notices.Add("请导入简中 TextMap 以显示材料名称与游戏内获取途径。");
            bool missingText = false, missingDungeon = false;
            var stages = new List<object>();
            foreach (var row in (promotion?.Rows ?? []).Where(r => r.GroupId == groupId).OrderBy(r => r.PromoteLevel))
            {
                var items = new List<object>();
                foreach (var cost in row.CostItems.Where(c => c.Id != 0 && c.Count != 0))
                {
                    var material = catalog.Materials?.GetValueOrDefault(cost.Id);
                    var source = catalog.Sources?.GetValueOrDefault(cost.Id);
                    var hashes = source == null ? [] : source.TextHashes.Concat(source.JumpHashes).Where(h => h != 0).Distinct().ToArray();
                    // Unused slots may contain a nonzero hash absent from TextMap. Keep
                    // all hashes as evidence, but do not invent labels for empty slots.
                    var texts = hashes.Select(Lookup).Where(t => !string.IsNullOrWhiteSpace(t) &&
                        !t.Contains("{0}", StringComparison.Ordinal) && !t.StartsWith("占位", StringComparison.Ordinal)).Distinct().ToArray();
                    var dungeonIds = source == null ? [] : source.DungeonIds.Concat(source.DungeonGroup).Where(d => d != 0).Distinct().ToArray();
                    var dungeons = dungeonIds.Select(dungeonId =>
                    {
                        var dungeon = catalog.Dungeons?.GetValueOrDefault(dungeonId);
                        var nameParts = dungeon == null ? [] : new[] { Lookup(dungeon.DisplayNameHash), Lookup(dungeon.NameHash) }
                            .Where(t => !string.IsNullOrWhiteSpace(t)).Distinct().ToArray();
                        string name = nameParts.Length == 0 ? null : string.Join(" · ", nameParts);
                        if (dungeon == null) missingDungeon = true;
                        else if (name == null) missingText = true;
                        return new { id = dungeonId, name, offset = dungeon?.Offset,
                            nameHash = dungeon?.NameHash, displayNameHash = dungeon?.DisplayNameHash };
                    }).ToArray();
                    string name = material == null ? null : Lookup(material.NameHash);
                    if (material != null && name == null) missingText = true;
                    items.Add(new { id = cost.Id, count = cost.Count, name, icon = material?.Icon,
                        description = material == null ? null : Lookup(material.DescHash), sources = texts, dungeons,
                        sourceHashes = hashes, nameHash = material?.NameHash, descHash = material?.DescHash,
                        offset = material?.Offset, sourceOffset = source?.Offset });
                }
                stages.Add(new { level = row.PromoteLevel, coinCost = row.CoinCost, unlockMaxLevel = row.UnlockMaxLevel,
                    requiredPlayerLevel = row.RequiredPlayerLevel, offset = row.Offset, items });
            }
            if (promotion != null && stages.Count == 0) notices.Add($"突破配置中没有组 {groupId}。");
            if (missingText) notices.Add("部分材料或副本文本未收录，请导入与客户端版本一致的简中 TextMap。");
            if (missingDungeon) notices.Add("部分副本名称尚未关联，保留副本 ID 供核对。");
            string tableSource = (asset.RawSourcePath ?? asset.SourceFile?.originalPath ?? asset.SourceFile?.fullName) +
                Environment.NewLine + string.Join(Environment.NewLine, NativePromotionCatalog.TableNames.Select(t => "Data/_ExcelBinOutput/" + t));
            Send(new { type = "nativePromotions", revision, kind, id, groupId, stages, notices,
                source = textMap?.Source, tableSource }, "preview");
        }
        catch (Exception ex)
        {
            Logger.Warning("Could not read native promotion data: " + ex.Message);
            if (!disposed && revision == previewRevision)
                Send(new { type = "nativePromotions", revision, kind, id, groupId, stages = Array.Empty<object>(),
                    notices = new[] { "突破关联数据读取失败。请确认同目录只有一份同版本的配置表，详情可查看调试日志。" } }, "preview");
        }
    }
}

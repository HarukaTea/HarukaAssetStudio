using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using static HarukaStudio.AssetsManager;

namespace HarukaStudio.Desktop;

internal sealed partial class Workspace
{
    private static readonly (string Name, int Width)[] MapColumns =
        [("名称", 160), ("容器路径", 165), ("源文件", 120), ("路径 ID", 135), ("类型", 148), ("资源哈希", 240)];
    private static readonly int[] SearchColumns = [0, 1, 2, 3, 5];

    private sealed record MapDocument(string Path, List<AssetEntry> Entries, ClassIDType[] Types);
    private sealed record MapQuery(string Text, string[] Fields, bool Regex, HashSet<ClassIDType> Types)
    {
        public static readonly MapQuery Empty = new("", SearchColumns.Select(_ => "").ToArray(), false, []);
    }

    private sealed record MapComparison(List<AssetEntry> MainOnly, List<AssetEntry> OtherOnly,
        List<AssetEntry> Changed, Dictionary<AssetEntry, AssetEntry> OtherVersions, int Unverified)
    {
        public static MapComparison Create(List<AssetEntry> main, List<AssetEntry> other)
        {
            static bool SizeOnly(string hash) => hash?.StartsWith("size:", StringComparison.Ordinal) == true;
            static bool LegacyAudio(AssetEntry entry) => entry.Type == ClassIDType.AudioClip &&
                entry.Hash?.StartsWith("audio:", StringComparison.Ordinal) != true;
            static bool LegacyVideo(AssetEntry entry) => entry.Type == ClassIDType.VideoClip &&
                entry.Hash?.StartsWith("video:", StringComparison.Ordinal) != true;
            static bool HasMember(AssetEntry entry) => !string.IsNullOrEmpty(entry.ArchiveEntry);
            static bool NoMember(AssetEntry entry) => !HasMember(entry);

            var memberIds = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            int MemberId(AssetEntry entry)
            {
                if (!memberIds.TryGetValue(entry.ArchiveEntry, out int id))
                {
                    id = memberIds.Count + 1;
                    memberIds.Add(entry.ArchiveEntry, id);
                }
                return id;
            }

            var heads = new Dictionary<(string Name, string Container, long PathID, ClassIDType Type, int Member, string Hash), int>(other.Count);
            var next = new int[other.Count];
            var used = new bool[other.Count];
            var paired = new int[main.Count];
            Array.Fill(paired, -1);
            int pairCount = 0;
            void Pair(bool byHash, bool byMember = false, Predicate<AssetEntry> mainFilter = null, Predicate<AssetEntry> otherFilter = null)
            {
                if (pairCount == main.Count || pairCount == other.Count) return;
                (string, string, long, ClassIDType, int, string) Key(AssetEntry entry) =>
                    (entry.Name, entry.Container, entry.PathID, entry.Type, byMember ? MemberId(entry) : 0, byHash ? entry.Hash : null);
                heads.Clear();
                // Prepend in reverse so ties always consume the earliest unused entry.
                for (int i = other.Count - 1; i >= 0; i--)
                {
                    if (used[i] || otherFilter?.Invoke(other[i]) == false) continue;
                    var key = Key(other[i]);
                    next[i] = heads.GetValueOrDefault(key, -1);
                    heads[key] = i;
                }
                for (int i = 0; i < main.Count; i++)
                {
                    if (paired[i] >= 0 || mainFilter?.Invoke(main[i]) == false) continue;
                    var key = Key(main[i]);
                    if (!heads.TryGetValue(key, out int match) || match < 0) continue;
                    paired[i] = match;
                    heads[key] = next[match];
                    used[match] = true;
                    pairCount++;
                }
            }

            if (main.Exists(HasMember) && other.Exists(HasMember))
            {
                Pair(byHash: true, byMember: true, HasMember, HasMember);
                Pair(byHash: false, byMember: true, HasMember, HasMember);
                // Fall back only when at least one of the two entries lacks a member path.
                bool mainMissing = main.Exists(NoMember), otherMissing = other.Exists(NoMember);
                foreach (bool byHash in new[] { true, false })
                {
                    if (otherMissing) Pair(byHash, mainFilter: HasMember, otherFilter: NoMember);
                    if (mainMissing) Pair(byHash, mainFilter: NoMember);
                }
            }
            else
            {
                Pair(byHash: true);
                Pair(byHash: false);
            }

            int unverified = 0;
            var mainOnly = new List<AssetEntry>();
            var changed = new List<AssetEntry>();
            var otherVersions = new Dictionary<AssetEntry, AssetEntry>(ReferenceEqualityComparer.Instance);
            for (int i = 0; i < main.Count; i++)
            {
                var entry = main[i];
                var match = paired[i];
                if (match < 0) { mainOnly.Add(entry); continue; }
                var peer = other[match];
                var otherHash = peer.Hash;
                if (string.IsNullOrEmpty(entry.Hash) || string.IsNullOrEmpty(otherHash) || SizeOnly(entry.Hash) != SizeOnly(otherHash) ||
                    LegacyAudio(entry) != LegacyAudio(peer) || LegacyVideo(entry) || LegacyVideo(peer))
                {
                    unverified++;
                    continue;
                }
                if (entry.Hash == otherHash)
                {
                    if (SizeOnly(entry.Hash) || LegacyAudio(entry)) unverified++;
                }
                else
                {
                    changed.Add(entry);
                    otherVersions[entry] = peer;
                }
            }
            return new(mainOnly, other.Where((_, i) => !used[i]).ToList(), changed, otherVersions, unverified);
        }
    }

    private readonly HashSet<int> mapSelection = [];
    private MapDocument mainMap, otherMap;
    private MapComparison mapComparison;
    private IReadOnlyList<AssetEntry> visibleMap = [];
    private MapQuery mapQuery = MapQuery.Empty;
    private CancellationTokenSource mapRefresh;
    private int compareMode, mapRevision, mapAnchor = -1, mapSort = -1;
    private bool mapReverse, mapNoticeError;
    private string mapNotice = "", mapQueryError = "";

    private void ClearMapBrowser()
    {
        mapRefresh?.Cancel();
        mapRefresh = null;
        mainMap = otherMap = null;
        mapComparison = null;
        visibleMap = [];
        mapQuery = MapQuery.Empty;
        compareMode = 0;
        mapSort = -1;
        mapReverse = false;
        mapNotice = mapQueryError = "";
        mapNoticeError = false;
        ResetMapSelection();
        ResourceMap.Clear();
        PublishMap();
    }

    private void ResetMapSelection()
    {
        mapSelection.Clear();
        mapAnchor = -1;
    }

    private void PublishMap()
    {
        mapRevision++;
        if (activeDialog != "map") return;
        SendMapGrid();
        SendMapControls();
        SendMapSelection();
    }

    private void SendMapGrid() => Send(new
    {
        type = "assetList", revision = mapRevision, count = visibleMap.Count,
        columns = MapColumns.Select(x => new { name = x.Name, width = x.Width }), search = "", sort = mapSort, reverse = mapReverse
    }, "map");

    private void SendMapControls()
    {
        static object Document(MapDocument map) => map == null ? null : new
        {
            name = Path.GetFileName(map.Path), path = map.Path, count = map.Entries.Count
        };

        Send(new
        {
            type = "mapControls", main = Document(mainMap), other = Document(otherMap), busy, updating = mapRefresh != null,
            compare = compareMode, results = visibleMap.Count, notice = mapNotice.Length == 0 && mapComparison?.Unverified > 0
                ? $"有 {mapComparison.Unverified:N0} 对条目缺少可比较的内容哈希。请用当前版本重建旧映射后再比较。" : mapNotice, noticeError = mapNoticeError, queryError = mapQueryError,
            counts = new[] { mainMap?.Entries.Count ?? 0, mapComparison?.MainOnly.Count ?? 0, mapComparison?.OtherOnly.Count ?? 0,
                mapComparison?.Changed.Count ?? 0 },
            types = (mainMap?.Types ?? []).Concat(otherMap?.Types ?? []).Concat(mapQuery.Types).Distinct()
                .OrderBy(value => value.ToString()).Select(value => new { id = value.ToString(), label = UiText.AssetTypeLabel(value) }),
            query = new { text = mapQuery.Text, fields = mapQuery.Fields, regex = mapQuery.Regex, types = mapQuery.Types.Select(value => value.ToString()) }
        }, "map");
    }

    private void SendMapSelection()
    {
        var entry = mapSelection.Count == 1 ? visibleMap[mapSelection.First()] : null;
        var other = entry != null && compareMode == 3 ? mapComparison?.OtherVersions.GetValueOrDefault(entry) : null;
        Send(new
        {
            type = "mapSelection", count = mapSelection.Count,
            detail = entry == null ? null : new
            {
                cells = Enumerable.Range(0, MapColumns.Length).Select(column => MapText(entry, column)),
                typeLabel = UiText.AssetTypeLabel(entry.Type),
                compared = other == null ? null : new { hash = other.Hash, source = other.Source }
            }
        }, "map");
    }

    private async Task RefreshMap(bool preserveSelection = false)
    {
        mapRefresh?.Cancel();
        using var refresh = new CancellationTokenSource();
        mapRefresh = refresh;
        mapQueryError = "";
        var selected = preserveSelection
            ? new HashSet<AssetEntry>(mapSelection.Select(i => visibleMap[i]), ReferenceEqualityComparer.Instance) : null;
        IReadOnlyList<AssetEntry> entries = compareMode switch
        {
            1 => mapComparison?.MainOnly,
            2 => mapComparison?.OtherOnly,
            3 => mapComparison?.Changed,
            _ => mainMap?.Entries
        } ?? [];
        var query = mapQuery;
        int sort = mapSort;
        bool reverse = mapReverse;
        SendMapControls();
        try
        {
            var results = await Task.Run(() => FilterMap(entries, query, sort, reverse, refresh.Token), refresh.Token);
            if (refresh.IsCancellationRequested || disposed) return;
            visibleMap = results;
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) when (ex is ArgumentException or RegexMatchTimeoutException)
        {
            if (refresh.IsCancellationRequested || disposed) return;
            visibleMap = [];
            mapQueryError = ex is RegexMatchTimeoutException
                ? "正则搜索耗时过长，请缩小范围或简化表达式。"
                : "正则表达式无效，请检查语法。";
        }
        finally
        {
            if (mapRefresh == refresh) mapRefresh = null;
        }

        ResetMapSelection();
        if (selected?.Count > 0)
        {
            for (int i = 0; i < visibleMap.Count; i++)
                if (selected.Contains(visibleMap[i])) mapSelection.Add(i);
            if (mapSelection.Count > 0) mapAnchor = mapSelection.Min();
        }
        PublishMap();
    }

    private sealed class MapMatcher(string text, bool regex)
    {
        private readonly Regex expression = regex
            ? new Regex(text, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout)
            : null;
        private readonly bool canMatchId = regex || (text.Length <= 20 &&
            text.AsSpan(text.StartsWith('-') ? 1 : 0).IndexOfAnyExceptInRange('0', '9') < 0);

        public bool Matches(AssetEntry entry, int column)
        {
            if (column == 3) return canMatchId && MatchesId(entry.PathID);
            var input = MapText(entry, column);
            return expression?.IsMatch(input) ?? input.Contains(text, StringComparison.OrdinalIgnoreCase);
        }

        private bool MatchesId(long pathId)
        {
            Span<char> id = stackalloc char[20]; // long.MinValue with its sign
            pathId.TryFormat(id, out int length, provider: CultureInfo.InvariantCulture);
            return expression?.IsMatch(id[..length]) ?? id[..length].Contains(text, StringComparison.Ordinal);
        }
    }

    private static IReadOnlyList<AssetEntry> FilterMap(IReadOnlyList<AssetEntry> entries, MapQuery query, int sort,
        bool reverse, CancellationToken cancellation)
    {
        var global = query.Text.Length == 0 ? null : new MapMatcher(query.Text, query.Regex);
        var fields = query.Fields.Select((value, index) => (value, column: SearchColumns[index]))
            .Where(field => field.value.Length != 0)
            .Select(field => (matcher: new MapMatcher(field.value, query.Regex), field.column)).ToArray();

        bool MatchesGlobal(AssetEntry entry)
        {
            foreach (var column in SearchColumns)
                if (global.Matches(entry, column)) return true;
            return false;
        }

        bool MatchesFields(AssetEntry entry)
        {
            foreach (var field in fields)
                if (!field.matcher.Matches(entry, field.column)) return false;
            return true;
        }

        if (global != null || fields.Length > 0 || query.Types.Count > 0)
        {
            var filtered = new List<AssetEntry>();
            var start = Stopwatch.GetTimestamp();
            for (int i = 0; i < entries.Count; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                if (query.Regex && i % 128 == 0 && Stopwatch.GetElapsedTime(start) > TimeSpan.FromSeconds(5))
                    throw new RegexMatchTimeoutException();
                var entry = entries[i];
                if (query.Types.Count > 0 && !query.Types.Contains(entry.Type)) continue;
                if (global != null && !MatchesGlobal(entry)) continue;
                if (MatchesFields(entry)) filtered.Add(entry);
            }
            entries = filtered;
        }

        if (sort == 3)
            return (reverse ? entries.OrderByDescending(entry => entry.PathID) : entries.OrderBy(entry => entry.PathID)).ToList();
        if (sort >= 0)
            return (reverse
                ? entries.OrderByDescending(entry => MapText(entry, sort), StringComparer.OrdinalIgnoreCase)
                : entries.OrderBy(entry => MapText(entry, sort), StringComparer.OrdinalIgnoreCase)).ToList();
        return entries;
    }

    private static string MapText(AssetEntry entry, int column) => (column switch
    {
        0 => entry.Name, 1 => entry.Container, 2 => entry.Source, 3 => entry.PathID.ToString(CultureInfo.InvariantCulture),
        4 => entry.Type.ToString(), _ => entry.Hash
    }) ?? "";

    private async Task HandleMap(string type, JsonElement message, string[] paths)
    {
        if (activeDialog != "map") return;
        if (type == "mapCommand" && message.Text("id") == "close") { CloseDialog(); return; }
        if (type == "mapReady") { SendMapControls(); SendMapSelection(); return; }
        if (type == "assetReady") { SendMapGrid(); return; }
        if (type == "assetRows")
        {
            if (message.Int("revision") != mapRevision) return;
            int start = Math.Clamp(message.Int("start", 0), 0, visibleMap.Count);
            int length = Math.Clamp(message.Int("length", 0), 0, Math.Min(512, visibleMap.Count - start));
            Send(new { type, revision = mapRevision, start, rows = Enumerable.Range(start, length).Select(i =>
                new { cells = Enumerable.Range(0, MapColumns.Length).Select(column => MapText(visibleMap[i], column)),
                    typeLabel = UiText.AssetTypeLabel(visibleMap[i].Type), selected = mapSelection.Contains(i) }) }, "map");
            return;
        }
        if (busy) return;
        switch (type)
        {
            case "mapCommand": await MapCommand(message.Text("id")); return;
            case "mapDrop" when paths is { Length: > 0 }:
                await OpenMapFiles(paths, message.Flag("compare"));
                return;
            case "mapFilter" when mainMap != null:
                static IEnumerable<string> Strings(JsonElement value) => value.ValueKind == JsonValueKind.Array
                    ? value.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()) : [];
                bool regex = message.Flag("regex");
                string Normalize(string value) => regex ? value : value.Trim();
                var query = new MapQuery(Normalize(message.Text("text")), Strings(message.Field("fields")).Take(SearchColumns.Length)
                    .Select(Normalize).ToArray(), regex,
                    Strings(message.Field("types")).Select(value => Enum.TryParse<ClassIDType>(value, out var id) ? (ClassIDType?)id : null)
                        .OfType<ClassIDType>().ToHashSet());
                if (query.Text == mapQuery.Text && query.Regex == mapQuery.Regex &&
                    query.Fields.SequenceEqual(mapQuery.Fields) && query.Types.SetEquals(mapQuery.Types)) return;
                mapQuery = query;
                await RefreshMap();
                return;
            case "mapCompare" when mapComparison != null && message.Int("index") is >= 0 and <= 3 && message.Int("index") != compareMode:
                compareMode = message.Int("index");
                await RefreshMap();
                return;
            case "mapCopyField" when mapRefresh == null && mapSelection.Count == 1:
                CopyMapField(message.Int("column"), message.Flag("compare"));
                return;
        }
        if (mapRefresh != null || message.Int("revision") != mapRevision) return;
        int index = message.Int("index");
        int column = message.Int("column");
        switch (type)
        {
            case "assetSort" when column >= 0 && column < MapColumns.Length:
                mapReverse = mapSort == column && !mapReverse;
                mapSort = column;
                await RefreshMap(preserveSelection: true);
                break;
            case "assetSelect" when index >= 0 && index < visibleMap.Count:
                SelectRow(mapSelection, ref mapAnchor, index, message.Flag("extend"), message.Flag("toggle"));
                SendMapSelection();
                break;
            case "assetSelectAll": mapSelection.UnionWith(Enumerable.Range(0, visibleMap.Count)); SendMapSelection(); break;
            case "assetCopy": CopyMapSelection(); break;
        }
    }

    private void ReportMap(string notice, bool error = false)
    {
        mapNotice = notice;
        mapNoticeError = error;
        if (activeDialog == "map") SendMapControls();
    }

    private async Task OpenMapFiles(string[] paths, bool comparison)
    {
        if (comparison && mainMap == null) return;
        int limit = mainMap == null && !comparison ? 2 : 1;
        if (paths.Length > limit || paths.Any(path => Path.GetExtension(path).ToLowerInvariant() is not (".map" or ".json" or ".xml")))
        {
            ReportMap(limit == 2 ? "请选择一份或两份 .map、.json 或 .xml 文件。" : "请将一份 .map、.json 或 .xml 文件拖到对应的映射位置。", true);
            return;
        }

        await RunOperation(async () =>
        {
            for (int i = 0; i < paths.Length; i++)
            {
                string path = paths[i];
                bool isOther = comparison || i > 0;
                ReportMap("正在读取 " + Path.GetFileName(path) + "…");
                var document = await Task.Run(() =>
                {
                    if (ResourceMap.FromFile(path, reportError: false, legacyGame: Studio.Game.Type) == -1) return null;
                    var entries = ResourceMap.GetEntries();
                    return new MapDocument(path, entries, entries.Select(entry => entry.Type).Distinct().ToArray());
                });
                if (disposed) return;
                if (document == null)
                {
                    ReportMap("无法读取 " + Path.GetFileName(path) + "。请确认文件是有效的资源映射。", true);
                    return;
                }
                if (ResourceMap.GetGameType() != Studio.Game.Type)
                {
                    ReportMap($"请在「选项 → 资源格式」选择「{UiText.GameVersion(ResourceMap.GetGameType())}」后打开此映射。", true);
                    return;
                }

                var main = isOther ? mainMap : document;
                var other = isOther ? document : otherMap;
                MapComparison differences = null;
                if (other != null)
                {
                    ReportMap("正在计算两份映射的差异…");
                    differences = await Task.Run(() => MapComparison.Create(main.Entries, other.Entries));
                }
                if (disposed) return;
                mainMap = main;
                otherMap = other;
                mapComparison = differences;
                compareMode = 0;
                ReportMap("");
                await RefreshMap();
            }
        });
    }

    private async Task MapCommand(string id)
    {
        switch (id)
        {
            case "openMain":
            case "openOther":
                var paths = PickFiles("资源映射文件|*.map;*.json;*.xml|MessagePack 资源映射|*.map|JSON 资源映射|*.json|XML 资源映射|*.xml",
                    mainMap == null && id == "openMain");
                if (paths.Length > 0) await OpenMapFiles(paths, id == "openOther");
                break;
            case "clearMain": ClearMapBrowser(); break;
            case "clearOther":
                otherMap = null;
                mapComparison = null;
                compareMode = 0;
                ReportMap("");
                await RefreshMap();
                break;
            case "clearSelection":
                ResetMapSelection();
                SendMapSelection();
                Send(new { type = "assetSelectionChanged" }, "map");
                break;
            case "copySelection" when mapRefresh == null: CopyMapSelection(); break;
            case "relocateSource" when mapRefresh == null && visibleMap.Count > 0:
                await RelocateMapSources();
                break;
            case "loadSelected" or "exportSelected" when mapRefresh == null && mapSelection.Count > 0:
                await UseMapSelection(id == "exportSelected");
                break;
        }
    }

    private void CopyMapSelection()
    {
        if (mapSelection.Count == 0) return;
        CopyMapText(string.Join(Environment.NewLine, mapSelection.Order().Select(i =>
            string.Join("\t", Enumerable.Range(0, MapColumns.Length).Select(column => MapText(visibleMap[i], column))))));
    }

    private void CopyMapField(int column, bool compare)
    {
        if (column < 0 || column >= MapColumns.Length) return;
        var entry = visibleMap[mapSelection.First()];
        if (compare) entry = mapComparison?.OtherVersions.GetValueOrDefault(entry);
        if (entry != null) CopyMapText(MapText(entry, column));
    }

    private void CopyMapText(string value)
    {
        if (value.Length == 0) return;
        try
        {
            Clipboard.SetText(value);
            ReportMap("已复制到剪贴板。");
        }
        catch (ExternalException) { ReportMap("剪贴板暂时不可用，请重试。", true); }
    }

    private async Task RelocateMapSources()
    {
        if (PickFolder("选择源文件所在的新文件夹") is not { } folder) return;
        var entries = visibleMap;
        await RunOperation(async () =>
        {
            ReportMap("正在查找源文件…");
            try
            {
                var locations = await Task.Run(() => FindMapSources(folder, entries));
                if (disposed) return;
                int changed = 0;
                int ambiguous = 0;
                foreach (var entry in entries)
                {
                    if (string.IsNullOrEmpty(entry.Source) || !locations.TryGetValue(entry.Source, out var newPath)) continue;
                    if (newPath == null) { ambiguous++; continue; }
                    entry.Source = newPath;
                    changed++;
                }
                var notice = $"已重新定位 {changed:N0} / {entries.Count:N0} 项源文件。";
                if (ambiguous > 0) notice += $"另有 {ambiguous:N0} 项有多个同名候选，已保留原路径。请选择更具体的文件夹。";
                ReportMap(notice);
                await RefreshMap(preserveSelection: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Logger.Warning(ex.Message);
                ReportMap("无法扫描该文件夹，请检查路径和访问权限。", true);
            }
        });
    }

    private static Dictionary<string, string> FindMapSources(string folder, IReadOnlyList<AssetEntry> entries)
    {
        var comparer = StringComparer.OrdinalIgnoreCase;
        var sources = entries.Select(entry => entry.Source).Where(path => !string.IsNullOrEmpty(path)).Distinct(comparer).ToArray();
        var names = sources.Select(Path.GetFileName).ToHashSet(comparer);
        var files = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Select(ImportHelper.GetLogicalPath).Where(path => names.Contains(Path.GetFileName(path)))
            .Distinct(comparer).Where(ImportHelper.AssetFileExists).ToLookup(Path.GetFileName, comparer);
        var result = new Dictionary<string, string>(comparer);
        foreach (var source in sources)
        {
            var normalized = source.Replace('/', '\\');
            var segments = normalized.Split('\\');
            var name = Path.GetFileName(normalized);
            if (!files.Contains(name)) continue;
            string best = null;
            int bestLength = 0;
            foreach (var path in files[name])
            {
                if (comparer.Equals(path, normalized)) { best = path; break; }
                var relative = Path.GetRelativePath(folder, path).Split(Path.DirectorySeparatorChar);
                int length = 0;
                while (length < segments.Length && length < relative.Length &&
                    comparer.Equals(segments[^(length + 1)], relative[^(length + 1)])) length++;
                if (length == bestLength) best = null;
                else if (length > bestLength) { bestLength = length; best = path; }
            }
            result.Add(source, best);
        }
        return result;
    }

    private async Task UseMapSelection(bool export)
    {
        var selected = mapSelection.Order().Select(i => visibleMap[i]).ToArray();
        List<AssetFilterDataItem> entries = null;
        await RunOperation(async () =>
        {
            ReportMap("正在检查选中项的源文件…");
            entries = await Task.Run(() =>
            {
                var available = selected.Select(entry => entry.Source).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)
                    .Where(ImportHelper.AssetFileExists).ToHashSet(StringComparer.OrdinalIgnoreCase);
                return selected.Where(entry => entry.Source != null && available.Contains(entry.Source))
                    .Select(AssetFilterDataItem.FromEntry).ToList();
            });
            ReportMap(entries.Count == 0 ? "选中项的源文件无法访问。可通过「管理映射」重新定位源文件。" : "", entries.Count == 0);
        });
        if (disposed || activeDialog != "map" || entries is not { Count: > 0 }) return;

        string output = export ? PickFolder("选择导出文件夹", true) : null;
        if (export && output == null) return;
        CloseDialog();
        if (export) await ExportMapEntries(entries, output);
        else await Load(entries.Select(entry => entry.Source).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(), entries);
        if (entries.Count != selected.Length) SetStatus($"已跳过 {selected.Length - entries.Count:N0} 项无法访问源文件的条目。");
    }

    private Task ExportMapEntries(List<AssetFilterDataItem> entries, string output) => RunOperation(async () =>
    {
        ClearWorkspace();
        var manager = Studio.assetsManager;
        var groups = entries.GroupBy(x => x.Source, StringComparer.OrdinalIgnoreCase).ToArray();
        int exported = 0;
        foreach (var group in groups)
        {
            manager.Game = Studio.Game;
            manager.SpecifyUnityVersion = unityVersion;
            manager.FilterData = new AssetFilterData { Items = group.ToList() };
            var assets = await Task.Run(() =>
            {
                manager.LoadFiles(group.Key);
                Studio.BuildAssetData();
                return Studio.exportableAssets.ToList();
            });
            if (manager.tokenSource.IsCancellationRequested) break;
            exported += await Studio.ExportAssets(output, assets, ExportType.Convert, false);
            if (manager.tokenSource.IsCancellationRequested) break;
            manager.Clear();
            Studio.exportableAssets.Clear();
        }
        bool cancelled = manager.tokenSource.IsCancellationRequested;
        ClearWorkspace();
        if (cancelled) SetStatus($"已中止导出。已导出 {exported:N0} / {entries.Count:N0} 项。");
        else if (Properties.Settings.Default.openAfterExport) Studio.OpenFolderInExplorer(output);
    });
}

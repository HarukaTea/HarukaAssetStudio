using System.ComponentModel;
using System.IO;
using System.Text.RegularExpressions;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace HarukaStudio.Desktop;

internal sealed partial class Workspace
{
    [McpServerTool(Name = "get_asset_map_status", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Read the currently loaded AssetMap documents (main and comparison map), version diff counts (mainOnly/otherOnly/changed/unverified), and current map browser state.")]
    private Task<DesktopAssetMapStatus> GetAssetMapStatus(CancellationToken token) => OnDesktop(() =>
    {
        static DesktopMapDocInfo DescribeDoc(MapDocument doc) => doc == null ? null : new(
            Path.GetFileName(doc.Path),
            doc.Path,
            doc.Entries.Count,
            doc.Types.Select(t => t.ToString()).Order().ToArray());

        string modeName = compareMode switch
        {
            1 => "main_only",
            2 => "other_only",
            3 => "changed",
            _ => "all"
        };

        return new DesktopAssetMapStatus(
            activeDialog == "map",
            mapRefresh != null,
            DescribeDoc(mainMap),
            DescribeDoc(otherMap),
            mapComparison != null,
            modeName,
            mainMap?.Entries.Count ?? 0,
            mapComparison?.MainOnly.Count ?? 0,
            mapComparison?.OtherOnly.Count ?? 0,
            mapComparison?.Changed.Count ?? 0,
            mapComparison?.Unverified ?? 0,
            visibleMap.Count,
            mapSelection.Count);
    }, token, allowDialog: true);

    [McpServerTool(Name = "search_asset_map", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Search entries in the loaded AssetMap or cross-version comparison without changing the desktop map browser UI. View: all (default), main_only, other_only, changed. Supports global query, per-field filters (name/container/source/pathId/hash), Unity type whitelist, regex, sort, and paging (limit 1-100).")]
    private async Task<DesktopAssetMapPage> SearchAssetMap(CancellationToken token, string view = "all",
        string query = "", string name = "", string container = "", string source = "", string pathId = "",
        string hash = "", string[] types = null, bool regex = false, string sortBy = "none",
        bool descending = false, int offset = 0, int limit = 50)
    {
        if (offset < 0 || limit is < 1 or > 100)
            throw new McpException("Use offset >= 0 and limit between 1 and 100.");

        var normalizedView = (view ?? "all").Trim().ToLowerInvariant();
        if (normalizedView is not ("all" or "main_only" or "other_only" or "changed"))
            throw new McpException("Invalid view. Use: all, main_only, other_only, changed.");

        int sortCol = (sortBy ?? "none").Trim().ToLowerInvariant() switch
        {
            "" or "none" or "default" => -1,
            "name" => 0,
            "container" => 1,
            "source" => 2,
            "pathid" or "path_id" => 3,
            "type" => 4,
            "hash" => 5,
            _ => throw new McpException("Invalid sortBy. Use: none, name, container, source, pathId, type, hash.")
        };

        var parsedTypes = new HashSet<ClassIDType>();
        if (types != null)
        {
            foreach (var raw in types)
            {
                if (string.IsNullOrWhiteSpace(raw) || !Enum.TryParse<ClassIDType>(raw.Trim(), true, out var parsed) || !Enum.IsDefined(parsed))
                    throw new McpException($"Unknown Unity asset type: '{raw}'.");
                parsedTypes.Add(parsed);
            }
        }

        string Norm(string s) => regex ? (s ?? "") : (s ?? "").Trim();
        var mapQuerySpec = new MapQuery(
            Norm(query),
            [Norm(name), Norm(container), Norm(source), Norm(pathId), Norm(hash)],
            regex,
            parsedTypes);

        var snapshot = await OnDesktop(() =>
        {
            if (mainMap == null)
                throw new McpException("No AssetMap is loaded in the desktop Map Browser. Open a .map, .json or .xml map first.");
            if (normalizedView != "all" && mapComparison == null)
                throw new McpException($"View '{normalizedView}' requires a comparison AssetMap to be loaded.");

            IReadOnlyList<AssetEntry> entries = normalizedView switch
            {
                "main_only" => mapComparison.MainOnly,
                "other_only" => mapComparison.OtherOnly,
                "changed" => mapComparison.Changed,
                _ => mainMap.Entries
            };
            var otherVersions = normalizedView == "changed" ? mapComparison.OtherVersions : null;
            return (Entries: entries, OtherVersions: otherVersions);
        }, token, allowDialog: true);

        try
        {
            return await Task.Run(() =>
            {
                var filtered = FilterMap(snapshot.Entries, mapQuerySpec, sortCol, descending, token);
                int total = filtered.Count;
                int start = Math.Min(offset, total);
                int count = Math.Min(limit, total - start);
                var items = new List<DesktopAssetMapItem>(count);
                for (int i = 0; i < count; i++)
                {
                    var entry = filtered[start + i];
                    var other = snapshot.OtherVersions?.GetValueOrDefault(entry);
                    items.Add(new DesktopAssetMapItem(
                        entry.Name ?? "",
                        entry.Container ?? "",
                        entry.Source ?? "",
                        entry.PathID.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        entry.Type.ToString(),
                        entry.Hash ?? "",
                        entry.ArchiveEntry,
                        entry.Offset,
                        other?.Hash,
                        other?.Source));
                }
                return new DesktopAssetMapPage(normalizedView, total, start, items);
            }, token);
        }
        catch (RegexMatchTimeoutException)
        {
            throw new McpException("Regex search timed out. Narrow the scope or simplify the expression.");
        }
        catch (ArgumentException ex)
        {
            throw new McpException("Invalid regular expression: " + ex.Message);
        }
    }

    private record DesktopMapDocInfo(string Name, string Path, int Count, string[] Types);
    private record DesktopAssetMapStatus(bool DialogOpen, bool Updating, DesktopMapDocInfo MainMap, DesktopMapDocInfo OtherMap,
        bool HasComparison, string CompareMode, int MainCount, int MainOnlyCount, int OtherOnlyCount, int ChangedCount,
        int UnverifiedCount, int VisibleCount, int SelectedCount);
    private record DesktopAssetMapItem(string Name, string Container, string Source, string PathId, string Type,
        string Hash, string ArchiveEntry, long Offset, string OtherHash, string OtherSource);
    private record DesktopAssetMapPage(string View, int Total, int Offset, List<DesktopAssetMapItem> Items);
}

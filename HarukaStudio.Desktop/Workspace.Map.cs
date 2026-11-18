using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using static HarukaStudio.AssetsManager;

namespace HarukaStudio.Desktop;

internal sealed partial class Workspace
{
    private static readonly (string Id, string Label, string Property)[] MapFields =
        [("nameTextBox", "Name", "Name"), ("containerTextBox", "Container", "Container"), ("sourceTextBox", "Source", "Source"),
         ("pathTextBox", "PathID", "PathID"), ("hashTextBox", "SHA256 Hash", "SHA256Hash")];
    private static readonly (string Name, int Width)[] MapColumns =
        [("Name", 180), ("Container", 220), ("Source", 190), ("PathID", 140), ("Type", 100), ("SHA256 Hash", 240)];
    private readonly Dictionary<string, string> mapInputs = [];
    private readonly HashSet<string> mapTypes = [];
    private readonly HashSet<int> mapSelection = [];
    private List<AssetEntry> firstMap = [], secondMap = [], visibleMap = [];
    private int compareMode, mapRevision, mapAnchor = -1, mapSort = -1;
    private bool mapReverse;

    private void ClearMapBrowser()
    {
        firstMap = [];
        secondMap = [];
        visibleMap = [];
        mapInputs.Clear();
        mapTypes.Clear();
        ResourceMap.Clear();
        RefreshMap();
    }

    private void SendMapGrid() => Send(new
    {
        type = "assetList", revision = mapRevision, count = visibleMap.Count,
        columns = MapColumns.Select(x => new { name = x.Name, width = x.Width }), search = "", sort = mapSort, reverse = mapReverse
    }, "map");

    private void SendMapControls()
    {
        var types = firstMap.Concat(secondMap).Select(x => x.Type.ToString()).Distinct().Order().ToArray();
        bool loaded = firstMap.Count > 0;
        object Button(string id, string label, bool enabled = true) => new { id, label, enabled = enabled && !busy };
        Send(new
        {
            type = "mapControls",
            buttons = new[] { Button("loadAssetMap", "Load AssetMap"), Button("clear", "Clear", loaded),
                Button("loadSelected", "Load Selected", loaded), Button("exportSelected", "Export Selected", loaded),
                Button("relocateSource", "Relocate source", loaded), Button("loadMapTwoBtn", "Load second map", loaded),
                Button("clearMapTwoBtn", "Clear second map", secondMap.Count > 0) },
            fields = MapFields.Select(x => new { id = x.Id, label = x.Label, value = mapInputs.GetValueOrDefault(x.Id, "") }),
            types = types.Length == 0 ? [] : new[] { "All" }.Concat(types), selectedTypes = mapTypes,
            comparisons = new[] { "Assets Only in First Map", "Assets Only in Second Map", "Assets with Differences" },
            compare = compareMode, canFilter = loaded && !busy, canCompare = secondMap.Count > 0 && !busy
        }, "map");
    }

    private void RefreshMap(bool rebuild = true, bool resetSelection = true)
    {
        if (rebuild)
        {
            IEnumerable<AssetEntry> entries = secondMap.Count == 0 ? firstMap : compareMode switch
            {
                0 => firstMap.Except(secondMap, new AssetEntryComparer()),
                1 => secondMap.Except(firstMap, new AssetEntryComparer()),
                _ => firstMap.Join(secondMap, x => (x.Name, x.Container, x.PathID), x => (x.Name, x.Container, x.PathID),
                    (first, second) => (first, second)).Where(x => x.first.Hash != x.second.Hash).Select(x => x.first)
            };
            try
            {
                var filters = MapFields.Where(x => !string.IsNullOrEmpty(mapInputs.GetValueOrDefault(x.Id)))
                    .ToDictionary(x => x.Property, x => new Regex(mapInputs[x.Id], RegexOptions.IgnoreCase, RegexTimeout));
                if (mapTypes.Count > 0 && !mapTypes.Contains("All")) entries = entries.Where(x => mapTypes.Contains(x.Type.ToString()));
                visibleMap = entries.Where(x => x.Matches(filters)).ToList();
            }
            catch (ArgumentException ex) { SetStatus("Invalid map filter. " + ex.Message); return; }
            catch (RegexMatchTimeoutException) { SetStatus("The map filter took too long."); return; }
            if (mapSort >= 0)
                visibleMap = (mapReverse ? visibleMap.OrderByDescending(x => MapCell(x, mapSort)) : visibleMap.OrderBy(x => MapCell(x, mapSort))).ToList();
        }
        if (resetSelection)
        {
            mapSelection.Clear();
            mapAnchor = -1;
        }
        mapRevision++;
        if (activeDialog == "map") { SendMapGrid(); SendMapControls(); }
    }

    private static object MapCell(AssetEntry entry, int index) => index switch
    {
        0 => entry.Name, 1 => entry.Container, 2 => entry.Source, 3 => entry.PathID, 4 => entry.Type.ToString(), _ => entry.Hash
    };

    private async Task HandleMap(string type, JsonElement message)
    {
        if (activeDialog != "map") return;
        if (type == "mapReady") { SendMapControls(); return; }
        if (type == "assetReady") { SendMapGrid(); return; }
        if (busy && type != "assetRows") return;
        switch (type)
        {
            case "mapCommand": await MapCommand(message.Text("id")); return;
            case "mapField":
                var id = message.Text("id");
                if (MapFields.Any(x => x.Id == id)) mapInputs[id] = message.Text("value");
                return;
            case "mapTypes":
                if (message.Field("selected") is { ValueKind: JsonValueKind.Array } selected)
                {
                    mapTypes.Clear();
                    mapTypes.UnionWith(selected.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()));
                }
                return;
            case "mapCompare" when message.Int("index") is >= 0 and <= 2:
                compareMode = message.Int("index");
                RefreshMap();
                return;
        }
        if (message.Int("revision") != mapRevision) return;
        int count = visibleMap.Count;
        int index = message.Int("index");
        int column = message.Int("column");
        switch (type)
        {
            case "assetRows":
                int start = Math.Clamp(message.Int("start", 0), 0, count);
                int length = Math.Clamp(message.Int("length", 0), 0, Math.Min(512, count - start));
                Send(new { type, revision = mapRevision, start, rows = Enumerable.Range(start, length).Select(i =>
                    new { cells = Enumerable.Range(0, MapColumns.Length).Select(c => MapCell(visibleMap[i], c)?.ToString() ?? ""),
                        selected = mapSelection.Contains(i) }) }, "map");
                break;
            case "assetSort" when column >= 0 && column < MapColumns.Length:
                mapReverse = mapSort == column && !mapReverse;
                mapSort = column;
                RefreshMap();
                break;
            case "assetSelect" when index >= 0 && index < count:
                SelectRow(mapSelection, ref mapAnchor, index, message.Flag("extend"), message.Flag("toggle"));
                break;
            case "assetSelectAll": mapSelection.UnionWith(Enumerable.Range(0, count)); break;
            case "assetCopy" when mapSelection.Count > 0:
                Clipboard.SetText(string.Join(Environment.NewLine, mapSelection.Order().Select(i =>
                    string.Join("\t", Enumerable.Range(0, MapColumns.Length).Select(c => MapCell(visibleMap[i], c))))));
                break;
        }
    }

    private async Task MapCommand(string id)
    {
        switch (id)
        {
            case "loadAssetMap":
            case "loadMapTwoBtn":
                if (PickFiles("AssetMap files|*.map;*.json|MessagePack AssetMap|*.map|JSON AssetMap|*.json", false) is not [var path]) return;
                await RunOperation(async () =>
                {
                    SetStatus("Loading AssetMap…");
                    if (await Task.Run(() => ResourceMap.FromFile(path)) == -1) { SetStatus("Could not read the AssetMap."); return; }
                    var entries = ResourceMap.GetEntries().ToList();
                    if (id == "loadAssetMap") firstMap = entries;
                    else secondMap = entries;
                    mapInputs.Clear();
                    mapTypes.Clear();
                    mapSort = -1;
                    RefreshMap();
                    SetStatus($"Loaded {entries.Count:N0} map entries.");
                });
                SendMapControls();
                break;
            case "clear": ClearMapBrowser(); break;
            case "clearMapTwoBtn": secondMap = []; compareMode = 0; RefreshMap(); break;
            case "searchBtn": RefreshMap(); break;
            case "relocateSource":
                if (PickFolder("Select the new source folder") is not { } folder) return;
                await RunOperation(async () =>
                {
                    var locations = await Task.Run(() => Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
                        .GroupBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(group => group.Key, group => group.Last(), StringComparer.OrdinalIgnoreCase));
                    int changed = 0;
                    foreach (var entry in visibleMap)
                    {
                        if (!string.IsNullOrEmpty(entry.Source) && locations.TryGetValue(Path.GetFileName(entry.Source), out var newPath))
                        { entry.Source = newPath; changed++; }
                    }
                    RefreshMap(rebuild: false, resetSelection: false);
                    SetStatus($"Relocated {changed:N0} of {visibleMap.Count:N0} entries.");
                });
                SendMapControls();
                break;
            case "loadSelected":
            case "exportSelected":
                var entries = mapSelection.Order().Select(i => visibleMap[i]).Where(x => File.Exists(x.Source)).Select(x =>
                    new AssetFilterDataItem { Source = x.Source, Type = x.Type, Name = x.Name, PathID = x.PathID, Offset = x.Offset }).ToList();
                if (entries.Count == 0) { SetStatus("Select entries with available source files."); return; }
                if (id == "loadSelected")
                {
                    CloseDialog();
                    await Load(entries.Select(x => x.Source).Distinct().ToArray(), entries);
                }
                else if (PickFolder("Select the export folder", true) is { } output)
                {
                    CloseDialog();
                    await ExportMapEntries(entries, output);
                }
                break;
        }
    }

    private Task ExportMapEntries(List<AssetFilterDataItem> entries, string output) => RunOperation(async () =>
    {
        ClearWorkspace();
        var manager = Studio.assetsManager;
        var groups = entries.GroupBy(x => x.Source).ToArray();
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
            await Studio.ExportAssets(output, assets, ExportType.Convert, false);
            manager.Clear();
            Studio.exportableAssets.Clear();
        }
        ClearWorkspace();
        if (Properties.Settings.Default.openAfterExport) Studio.OpenFolderInExplorer(output);
    });
}

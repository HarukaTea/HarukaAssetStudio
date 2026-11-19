using System.IO;

namespace HarukaStudio.Desktop;

internal sealed partial class Workspace
{
    private readonly Dictionary<AssetItem, BinDataInspection> rawBinReports = [];
    private static readonly string[] CompanionTables = ["AvatarExcelConfigData", "AvatarSkillDepotExcelConfigData",
        "AvatarSkillExcelConfigData", "ProudSkillExcelConfigData", "WeaponExcelConfigData",
        .. NativePromotionCatalog.TableNames];

    private static bool IsRawBinName(string path)
    {
        var extension = Path.GetExtension(path);
        var name = Path.GetFileNameWithoutExtension(path);
        return extension.Equals(".bin", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".MiHoYoBinData", StringComparison.OrdinalIgnoreCase) ||
            (extension.Length == 0 && name.Length == 8 && name.All(Uri.IsHexDigit));
    }

    private Func<BinDataInspection[]> CaptureRawReports(string folder)
    {
        var entries = rawBinReports.Where(e => string.Equals(Path.GetDirectoryName(e.Key.RawSourcePath),
            folder, StringComparison.OrdinalIgnoreCase)).GroupBy(e => e.Key.Hash).Select(g => g.First())
            .Select(e => (Data: ((MiHoYoBinData)e.Key.Asset).RawData, Report: e.Value)).ToArray();
        byte key = MiHoYoBinData.Encrypted ? MiHoYoBinData.Key : (byte)0;
        return () => entries.Select(e => e.Report.Recognized && (e.Report.XorKey == 0 || e.Report.XorKey == key)
            ? e.Report : BinDataInspector.Inspect(e.Data, key)).ToArray();
    }

    private async Task<bool> TryLoadRawBinData(string[] paths)
    {
        string[] files = paths is [var directory] && Directory.Exists(directory)
            ? Directory.GetFiles(directory).Where(IsRawBinName).ToArray() : paths;
        if (files.Length == 0 || files.Any(path => !File.Exists(path) || !IsRawBinName(path))) return false;
        // Do not intercept a Unity bundle merely because it has a .bin suffix.
        foreach (var path in files)
        {
            if (new FileInfo(path).Length > 16 * 1024 * 1024) return false;
            using var reader = new FileReader(path);
            if (reader.FileType != FileType.ResourceFile) return false;
        }

        var selected = files.Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var siblingDirectory in files.Select(path => Path.GetDirectoryName(Path.GetFullPath(path))).Distinct())
        foreach (var table in CompanionTables)
        foreach (var name in new[] { BinDataAssetPath.IndexHash("Data/_ExcelBinOutput/" + table).ToString("x8"), table })
        foreach (var suffix in new[] { "", ".bin", ".MiHoYoBinData" })
        {
            var path = Path.Combine(siblingDirectory, name + suffix);
            if (File.Exists(path) && new FileInfo(path).Length <= 16 * 1024 * 1024) selected.Add(path);
        }
        SetStatus("正在识别原始 BinData 并关联同目录配置表…");
        byte key = MiHoYoBinData.Encrypted ? MiHoYoBinData.Key : (byte)0;
        var loaded = await Task.Run(() => selected.Select(path =>
        {
            var item = new AssetItem(path, File.ReadAllBytes(path));
            var report = BinDataInspector.Inspect(((MiHoYoBinData)item.Asset).RawData, key, textMap);
            return (Item: item, Report: report);
        }).ToArray());
        foreach (var (item, report) in loaded)
        {
            Studio.exportableAssets.Add(item);
            rawBinReports[item] = report;
        }
        window.Title = $"HarukaStudio {Program.DisplayVersion} - 原始 BinData";
        resourceTab = 1;
        FilterAssets();
        RebuildScene();
        SendTreeState("classes");
        SendChrome();
        SetStatus($"已加载 {loaded.Length} 份原始 BinData，识别 {loaded.Count(x => x.Report.Recognized)} 份。可查看关联技能、突破材料与获取途径。");
        return true;
    }
}

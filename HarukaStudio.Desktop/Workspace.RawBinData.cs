using System.IO;

namespace HarukaStudio.Desktop;

internal sealed partial class Workspace
{
    private Dictionary<AssetItem, BinDataInspection> rawBinReports = [];
    private static readonly string[] CompanionTables = ["AvatarExcelConfigData", "AvatarSkillDepotExcelConfigData",
        "AvatarSkillExcelConfigData", "ProudSkillExcelConfigData", "WeaponExcelConfigData",
        .. NativePromotionCatalog.TableNames];

    private static bool IsRawBinName(string path)
    {
        var extension = Path.GetExtension(path);
        var name = Path.GetFileNameWithoutExtension(path);
        return extension.Equals(".bin", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".MiHoYoBinData", StringComparison.OrdinalIgnoreCase) ||
            (extension.Length == 0 && (name.Length == 8 && name.All(Uri.IsHexDigit) ||
                CompanionTables.Contains(name, StringComparer.OrdinalIgnoreCase)));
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

    private static bool IsRawBinFile(string path)
    {
        if (!IsRawBinName(path) || !File.Exists(path) || new FileInfo(path).Length > 16 * 1024 * 1024)
            return false;
        using var reader = new FileReader(path);
        return reader.FileType == FileType.ResourceFile;
    }

    private Dictionary<AssetItem, BinDataInspection> ReadRawBinData(string[] files)
    {
        var reports = new Dictionary<AssetItem, BinDataInspection>();
        if (files.Length == 0) return reports;
        var selected = files.Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var siblingDirectory in files.Select(path => Path.GetDirectoryName(Path.GetFullPath(path))).Distinct())
        foreach (var table in CompanionTables)
        foreach (var name in new[] { BinDataAssetPath.IndexHash("Data/_ExcelBinOutput/" + table).ToString("x8"), table })
        foreach (var suffix in new[] { "", ".bin", ".MiHoYoBinData" })
        {
            var path = Path.Combine(siblingDirectory, name + suffix);
            if (!selected.Contains(path) && IsRawBinFile(path)) selected.Add(path);
        }
        SetStatus("正在识别原始 BinData 并关联同目录配置表…");
        byte key = MiHoYoBinData.Encrypted ? MiHoYoBinData.Key : (byte)0;
        foreach (var path in selected)
        {
            if (Studio.assetsManager.tokenSource.IsCancellationRequested) break;
            var item = new AssetItem(path, File.ReadAllBytes(path));
            var report = BinDataInspector.Inspect(((MiHoYoBinData)item.Asset).RawData, key, textMap);
            reports.Add(item, report);
        }
        return reports;
    }
}

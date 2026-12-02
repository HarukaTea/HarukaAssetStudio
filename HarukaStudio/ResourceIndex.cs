using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.IO;

namespace HarukaStudio
{
    public static class ResourceIndex
    {
        private static volatile Dictionary<uint, Dictionary<uint, string>> bundleMap = new();

        public static void FromFile(string path) => TryLoad(path);

        public static bool TryLoad(string path)
        {
            try
            {
                using var file = File.OpenText(path);
                using var reader = new JsonTextReader(file);
                var serializer = new JsonSerializer { CheckAdditionalContent = true, NullValueHandling = NullValueHandling.Ignore };
                var index = serializer.Deserialize<AssetIndex>(reader) ?? throw new InvalidDataException("Empty AssetIndex.");
                var next = new Dictionary<uint, Dictionary<uint, string>>();
                foreach (var (key, asset) in index.Assets)
                {
                    if (!index.SubAssets.TryGetValue(key, out var entries)) continue;
                    if (!next.TryGetValue(asset.Id, out var bundle)) next[asset.Id] = bundle = new();
                    foreach (var entry in entries) bundle.Add(entry.PathHashLast, entry.Name);
                }
                bundleMap = next;
                Logger.Info("Loaded AssetIndex.");
                return true;
            }
            catch (Exception ex)
            {
                Logger.Error($"Failed to load AssetIndex {path}.", ex);
                return false;
            }
        }

        public static void Clear() => bundleMap = new();

        public static string GetContainer(uint id, uint last)
            => bundleMap.TryGetValue(id, out var bundle) && bundle.TryGetValue(last, out var path) ? path : string.Empty;
    }
}

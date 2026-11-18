using MessagePack;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.IO;

namespace HarukaStudio
{
    public static class ResourceMap
    {
        private static AssetMap Instance = new() { GameType = GameType.GI, AssetEntries = new List<AssetEntry>() };
        public static List<AssetEntry> GetEntries() => Instance.AssetEntries;
        public static GameType GetGameType() => Instance.GameType;

        public static List<String> GetTypes()
        {
            var types = new List<String>();
            foreach (var entry in Instance.AssetEntries)
            {
                if (!types.Contains(entry.Type.ToString()))
                {
                    types.Add(entry.Type.ToString());
                }
            }
            return types;
        }
        public static int FromFile(string path)
        {
            if (!string.IsNullOrEmpty(path))
            {
                Logger.Info(string.Format("正在解析…"));
                try
                {
                    var extension = Path.GetExtension(path).ToLower();
                    using var stream = File.OpenRead(path);
                    AssetMap parsed;
                    
                    if (extension == ".map")
                    {
                        // Deserialize map
                        parsed = MessagePackSerializer.Deserialize<AssetMap>(stream, MessagePackSerializerOptions.Standard.WithCompression(MessagePackCompression.Lz4BlockArray));
                    }
                    else if (extension == ".json")
                    {
                        // Deserialize json
                        using var reader = new StreamReader(stream);
                        using var json = new JsonTextReader(reader);
                        var serializer = JsonSerializer.CreateDefault();
                        serializer.CheckAdditionalContent = true;
                        parsed = serializer.Deserialize<AssetMap>(json);
                    }
                    else
                    {
                        throw new InvalidDataException("请选择 MessagePack（.map）或 JSON（.json）格式的资源索引。");
                    }

                    if (parsed == null || !parsed.GameType.IsGI() || parsed.AssetEntries == null)
                    {
                        throw new InvalidDataException("此资源索引不属于受支持的原神版本。");
                    }
                    // Commit only valid maps so a rejected file cannot replace the active map.
                    Instance = parsed;
                }
                catch (Exception e)
                {
                    Logger.Error("资源索引加载失败。");
                    Console.WriteLine(e.ToString());
                    return -1;
                }
                Logger.Info("加载完成。");
                return 1;
            } else
            {
                Logger.Error("资源索引加载失败。");
                return -1;
            }
        }

        public static void Clear()
        {
            Instance.GameType = GameType.GI;
            Instance.AssetEntries = new List<AssetEntry>();
        }
    }
}

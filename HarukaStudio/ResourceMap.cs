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
        public static int FromFile(string path) => FromFile(path, reportError: true);

        public static int FromFile(string path, bool reportError)
        {
            if (!string.IsNullOrEmpty(path))
            {
                Logger.Info(string.Format("Parsing...."));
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
                        throw new InvalidDataException("Select a MessagePack (.map) or JSON (.json) AssetMap.");
                    }

                    if (parsed == null || !parsed.GameType.IsGI() || parsed.AssetEntries == null)
                    {
                        throw new InvalidDataException("This AssetMap does not belong to a supported Genshin Impact version.");
                    }
                    // Commit only valid maps so a rejected file cannot replace the active map.
                    Instance = parsed;
                }
                catch (Exception e)
                {
                    if (reportError) Logger.Error("AssetMap was not loaded");
                    else Logger.Warning("AssetMap was not loaded");
                    Console.WriteLine(e.ToString());
                    return -1;
                }
                Logger.Info("Loaded !!");
                return 1;
            } else
            {
                Logger.Error("AssetMap was not loaded");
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

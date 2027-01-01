using MessagePack;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;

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

        public static int FromFile(string path, bool reportError) => FromFile(path, reportError, GameType.GI);

        public static int FromFile(string path, bool reportError, GameType legacyGame)
        {
            if (!string.IsNullOrEmpty(path))
            {
                Logger.Info("Loading AssetMap...");
                try
                {
                    var extension = Path.GetExtension(path).ToLowerInvariant();
                    using var stream = File.OpenRead(path);
                    AssetMap parsed;
                    
                    if (extension == ".map")
                    {
                        // Deserialize map
                        parsed = ReadMessagePack(stream);
                    }
                    else if (extension == ".json")
                    {
                        parsed = ReadJson(stream, legacyGame);
                    }
                    else if (extension == ".xml")
                    {
                        using var reader = XmlReader.Create(stream);
                        parsed = new AssetMap
                        {
                            GameType = AssetsHelper.ReadXmlGame(reader, legacyGame),
                            AssetEntries = AssetsHelper.ReadXmlEntries(reader).ToList()
                        };
                    }
                    else
                    {
                        throw new InvalidDataException("Select a MessagePack (.map), JSON (.json) or XML (.xml) AssetMap.");
                    }

                    if (parsed?.AssetEntries == null || GameManager.GetGame(parsed.GameType) == null)
                    {
                        throw new InvalidDataException("Unsupported or invalid AssetMap.");
                    }
                    foreach (var entry in parsed.AssetEntries) ValidateEntry(entry);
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

        internal static void ValidateEntry(AssetEntry entry)
        {
            if (entry == null) throw new InvalidDataException("Null entry in AssetMap.");
            // A moved source can be relocated later, but an entry still needs a usable path.
            if (string.IsNullOrWhiteSpace(entry.Source) || entry.Source.Contains('\0'))
                throw new InvalidDataException($"Missing or invalid AssetMap source for PathID {entry.PathID}.");
            if (entry.Offset < -1)
                throw new InvalidDataException($"Invalid AssetMap offset {entry.Offset} for PathID {entry.PathID}.");
        }

        internal static AssetMap ReadMessagePack(Stream stream)
        {
            using var paths = StringCache.BeginScope();
            var map = MessagePackSerializer.Deserialize<AssetMap>(stream, MessagePackSerializerOptions.Standard.WithCompression(MessagePackCompression.Lz4BlockArray));
            if (stream.ReadByte() != -1) throw new InvalidDataException("Unexpected data after AssetMap.");
            return map;
        }

        internal static AssetMap ReadJson(Stream stream, GameType? legacyArrayGame = null)
        {
            using var paths = StringCache.BeginScope();
            using var reader = new StreamReader(stream);
            using var json = new JsonTextReader(reader);
            var serializer = JsonSerializer.CreateDefault();
            serializer.CheckAdditionalContent = true;
            do
            {
                if (!json.Read()) throw new InvalidDataException("Empty AssetMap.");
            } while (json.TokenType == JsonToken.Comment);
            if (legacyArrayGame.HasValue && json.TokenType == JsonToken.StartArray)
                return new AssetMap { GameType = legacyArrayGame.Value, AssetEntries = serializer.Deserialize<List<AssetEntry>>(json) };
            return serializer.Deserialize<AssetMap>(json);
        }

        public static Dictionary<string, string> FindSources(string folder, IReadOnlyList<AssetEntry> entries)
        {
            var comparer = StringComparer.OrdinalIgnoreCase;
            var sources = entries.Select(entry => entry.Source).Where(path => !string.IsNullOrEmpty(path)).Distinct(comparer).ToArray();
            // Old maps may name any part of a split source. Match the logical file on both
            // sides, keeping the original map string as the key until relocation succeeds.
            var names = sources.Select(ImportHelper.GetLogicalPath).Select(Path.GetFileName).ToHashSet(comparer);
            var files = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
                .Select(ImportHelper.GetLogicalPath).Where(path => names.Contains(Path.GetFileName(path)))
                .Distinct(comparer).Where(ImportHelper.AssetFileExists).ToLookup(Path.GetFileName, comparer);
            var result = new Dictionary<string, string>(comparer);
            foreach (var source in sources)
            {
                var normalized = ImportHelper.GetLogicalPath(source).Replace('/', Path.DirectorySeparatorChar)
                    .Replace('\\', Path.DirectorySeparatorChar);
                var segments = normalized.Split(Path.DirectorySeparatorChar);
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

        public static void Clear()
        {
            Instance.GameType = GameType.GI;
            Instance.AssetEntries = new List<AssetEntry>();
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace HarukaStudio
{
    public sealed class BinDataTextMap
    {
        private readonly Dictionary<uint, string> entries;
        public string Language { get; }
        public string Source { get; }
        public int Count => entries.Count;

        private BinDataTextMap(string language, string source, Dictionary<uint, string> entries)
        {
            Language = language;
            Source = source;
            this.entries = entries;
        }

        private static string NormalizeLanguage(string language)
        {
            return language?.Trim().ToUpperInvariant() switch
            {
                "CHS" or "ZH-CN" or "ZH-HANS" => "zh-CN",
                var other => other
            };
        }

        public static BinDataTextMap Load(string path, string language) => Load(new[] { path }, language);

        public static BinDataTextMap Load(IEnumerable<string> paths, string language)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(language);
            var sources = new List<string>();
            Dictionary<uint, string> entries = null;
            long bytes = 0;
            var options = new JsonSerializerOptions { AllowDuplicateProperties = false, MaxDepth = 2 };
            foreach (string path in paths)
            {
                string source = Path.GetFullPath(path);
                using var input = File.OpenRead(source);
                bytes += input.Length;
                if (bytes > 256L * 1024 * 1024)
                    throw new InvalidDataException("The TextMap files exceed the 256 MiB import limit.");
                // Read each volume from its stream without retaining a JSON document.
                var volume = JsonSerializer.Deserialize<Dictionary<uint, string>>(input, options);
                if (volume == null || volume.Count == 0 || volume.ContainsValue(null))
                    throw new InvalidDataException("Expected a nonempty object mapping unsigned decimal hashes to strings.");
                if (entries == null)
                    entries = volume;
                else
                    foreach (var (hash, text) in volume)
                        if (!entries.TryAdd(hash, text) && entries[hash] != text)
                            throw new InvalidDataException($"TextMap volumes disagree on hash {hash}.");
                sources.Add(source);
            }
            if (entries == null)
                throw new InvalidDataException("No TextMap file was selected.");
            return new BinDataTextMap(NormalizeLanguage(language), string.Join(Environment.NewLine, sources), entries);
        }

        public bool TryGet(string language, uint hash, out string text)
        {
            text = null;
            return Language == NormalizeLanguage(language) && entries.TryGetValue(hash, out text);
        }

        public List<(uint Hash, string Text)> Search(string language, string query, int offset, int limit, out int total)
        {
            total = 0;
            var matches = new List<(uint Hash, string Text)>();
            if (Language != NormalizeLanguage(language) || string.IsNullOrEmpty(query) || offset < 0 || limit <= 0)
                return matches;

            foreach (var (hash, text) in entries)
            {
                if (!text.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
                if (total++ >= offset && matches.Count < limit)
                    matches.Add((hash, text));
            }
            return matches;
        }

        public static IEnumerable<(string Path, uint Hash)> ReadHashFields(JsonElement root)
        {
            var found = new List<(string Path, uint Hash)>();
            int remaining = 32768;
            Visit(root, "$", 0);
            return found;

            void Visit(JsonElement value, string path, int depth)
            {
                if (depth >= 32)
                    return;

                if (value.ValueKind == JsonValueKind.Array)
                {
                    int index = 0;
                    foreach (var child in value.EnumerateArray())
                    {
                        if (--remaining < 0 || found.Count == 128)
                            break;
                        if (child.ValueKind is JsonValueKind.Array or JsonValueKind.Object)
                            Visit(child, $"{path}[{index}]", depth + 1);
                        index++;
                    }
                }
                else if (value.ValueKind == JsonValueKind.Object)
                {
                    foreach (var field in value.EnumerateObject())
                    {
                        if (--remaining < 0 || found.Count == 128)
                            break;
                        if (field.NameEquals("nameTextMapHash") || field.NameEquals("descTextMapHash"))
                        {
                            if (TryReadHash(field.Value, out uint hash))
                                found.Add(($"{path}.{field.Name}", hash));
                        }
                        else if ((field.Value.ValueKind is JsonValueKind.Array or JsonValueKind.Object) && field.Name.Length <= 128)
                        {
                            Visit(field.Value, $"{path}.{field.Name}", depth + 1);
                        }
                    }
                }
            }
        }

        private static bool TryReadHash(JsonElement value, out uint hash)
        {
            hash = 0;
            return value.ValueKind switch
            {
                JsonValueKind.Number => value.TryGetUInt32(out hash),
                JsonValueKind.String => uint.TryParse(value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out hash),
                _ => false
            };
        }
    }
}

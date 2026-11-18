using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Unicode;

namespace HarukaStudio
{
    public sealed record BinDataInspection(byte XorKey, JsonElement Json = default, BinDataEffectResult Effects = null,
        BinDataAvatarResult Avatars = null, BinDataTextMapResult TextMap = null,
        IReadOnlyList<NativeSkillDepotRow> Depots = null, IReadOnlyList<NativeAvatarSkill> Skills = null,
        IReadOnlyList<NativeProudSkill> Levels = null)
    {
        public bool IsJson => Json.ValueKind is JsonValueKind.Object or JsonValueKind.Array;
        public bool Recognized => IsJson || Avatars != null || TextMap != null || Depots != null ||
            Skills != null || Levels != null || Effects?.Recognized == true;
    }

    public static class BinDataInspector
    {
        public const int BinaryProbeLimit = 256 * 1024;
        public const int JsonProbeLimit = 1024 * 1024;

        public static BinDataInspection Inspect(ReadOnlySpan<byte> payload, byte configuredXorKey, BinDataTextMap index = null)
        {
            var raw = InspectCandidate(payload, payload.Length, 0, index);
            if (configuredXorKey == 0 || raw.Recognized)
                return raw;

            int limit = NativeProudSkills.MatchesEnvelope(payload, configuredXorKey) ? payload.Length : Math.Min(JsonProbeLimit, payload.Length);
            var decoded = payload[..limit].ToArray();
            for (int i = 0; i < decoded.Length; i++)
                decoded[i] ^= configuredXorKey;

            var configured = InspectCandidate(decoded, payload.Length, configuredXorKey, index);
            if (configured.Recognized || configured.Effects.Count > raw.Effects.Count)
                return configured;
            return raw;
        }

        private static BinDataInspection InspectCandidate(ReadOnlySpan<byte> bytes, int totalLength, byte key, BinDataTextMap index)
        {
            var json = bytes.StartsWith("\uFEFF"u8) ? bytes[3..] : bytes;
            if (bytes.Length == totalLength && totalLength <= JsonProbeLimit && LooksLikeJson(json))
            {
                if (Utf8.IsValid(json))
                {
                    try
                    {
                        return new(key, JsonSerializer.Deserialize<JsonElement>(json));
                    }
                    catch (JsonException) { }
                }
            }
            if (bytes.Length == totalLength)
            {
                if (BinDataAvatarProbe.Inspect(bytes) is { } avatars) return new(key, Avatars: avatars);
                if (NativeSkillDepot.Inspect(bytes) is { } depots) return new(key, Depots: depots);
                if (NativeAvatarSkills.Inspect(bytes) is { } skills) return new(key, Skills: skills);
                if (NativeProudSkills.Read(bytes) is { } levels) return new(key, Levels: levels);
            }
            if (BinDataTextMapProbe.Inspect(bytes, totalLength, index) is { } textMap)
                return new(key, TextMap: textMap);
            return new(key, Effects: BinDataEffectProbe.Inspect(bytes[..Math.Min(BinaryProbeLimit, bytes.Length)]));
        }

        private static bool LooksLikeJson(ReadOnlySpan<byte> bytes)
        {
            foreach (int value in bytes)
            {
                if (value is not (' ' or '\r' or '\n' or '\t'))
                    return value is '{' or '[';
            }
            return false;
        }
    }
}

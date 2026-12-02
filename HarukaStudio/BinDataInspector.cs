using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Unicode;

namespace HarukaStudio
{
    public sealed record BinDataInspection(byte XorKey, JsonElement Json = default, BinDataEffectResult Effects = null,
        BinDataAvatarResult Avatars = null, BinDataTextMapResult TextMap = null,
        IReadOnlyList<NativeSkillDepotRow> Depots = null, IReadOnlyList<NativeAvatarSkill> Skills = null,
        IReadOnlyList<NativeProudSkill> Levels = null, NativePromotionResult Promotions = null,
        IReadOnlyList<NativeWeapon> Weapons = null, IReadOnlyList<NativeMaterial> Materials = null,
        IReadOnlyList<NativeMaterialSource> MaterialSources = null, IReadOnlyList<NativeDungeon> Dungeons = null,
        string LayoutVersion = null)
    {
        public bool IsJson => Json.ValueKind != JsonValueKind.Undefined;
        public bool Recognized => IsJson || Avatars != null || TextMap != null || Depots != null ||
            Skills != null || Levels != null || Promotions != null || Weapons != null || Materials != null ||
            MaterialSources != null || Dungeons != null || Effects?.Recognized == true;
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

            int limit = NativeProudSkills.MatchesEnvelope(payload, configuredXorKey) ||
                NativeMaterials.MatchesEnvelope(payload, configuredXorKey) || NativeMaterialSources.MatchesEnvelope(payload, configuredXorKey)
                ? payload.Length : Math.Min(JsonProbeLimit, payload.Length);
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
            if (bytes.Length == totalLength && totalLength <= JsonProbeLimit && TryReadJson(bytes, out var json))
                return new(key, json);
            if (bytes.Length == totalLength)
            {
                if (BinDataAvatarProbe.Inspect(bytes) is { } avatars) return new(key, Avatars: avatars, LayoutVersion: Version(avatars.IsBeta752));
                if (NativeSkillDepot.Inspect(bytes) is { } depots) return new(key, Depots: depots, LayoutVersion: Version(NativeSkillDepot.IsBeta752(bytes)));
                if (NativeAvatarSkills.Inspect(bytes) is { } skills) return new(key, Skills: skills, LayoutVersion: Version(NativeAvatarSkills.IsBeta752(bytes)));
                if (NativeProudSkills.Read(bytes) is { } levels) return new(key, Levels: levels, LayoutVersion: Version(Beta752ProudSkills.MatchesEnvelope(bytes, 0)));
                if (NativePromotions.Inspect(bytes) is { } promotions) return new(key, Promotions: promotions, LayoutVersion: Version(promotions.IsBeta752));
                if (NativeWeapons.Inspect(bytes) is { } weapons) return new(key, Weapons: weapons, LayoutVersion: Version(NativeWeapons.IsBeta752(bytes)));
                if (NativeMaterials.Inspect(bytes) is { } materials) return new(key, Materials: materials, LayoutVersion: Version(NativeMaterials.IsBeta752(bytes)));
                if (NativeMaterialSources.Read(bytes) is { } sources) return new(key, MaterialSources: sources, LayoutVersion: Version(NativeMaterialSources.IsBeta752(bytes)));
                if (NativeDungeons.Inspect(bytes) is { } dungeons) return new(key, Dungeons: dungeons, LayoutVersion: Version(NativeDungeons.IsBeta752(bytes)));
            }
            if (BinDataTextMapProbe.Inspect(bytes, totalLength, index) is { } textMap)
                return new(key, TextMap: textMap);
            return new(key, Effects: BinDataEffectProbe.Inspect(bytes[..Math.Min(BinaryProbeLimit, bytes.Length)]));
        }

        private static string Version(bool beta) => beta ? "7.2.52" : "7.2.0";

        internal static bool TryReadJson(ReadOnlySpan<byte> bytes, out JsonElement json)
        {
            json = default;
            if (bytes.StartsWith("\uFEFF"u8)) bytes = bytes[3..];
            if (!LooksLikeJson(bytes) || !Utf8.IsValid(bytes)) return false;
            try
            {
                json = JsonSerializer.Deserialize<JsonElement>(bytes);
                return true;
            }
            catch (JsonException) { return false; }
        }

        private static bool LooksLikeJson(ReadOnlySpan<byte> bytes)
        {
            foreach (int value in bytes)
            {
                if (value is not (' ' or '\r' or '\n' or '\t'))
                    return value is '{' or '[' or '"' or '-' or 't' or 'f' or 'n' or >= '0' and <= '9';
            }
            return false;
        }
    }
}

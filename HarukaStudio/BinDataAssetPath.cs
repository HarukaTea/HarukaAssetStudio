using System;
using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace HarukaStudio
{
    public static class BinDataAssetPath
    {
        private static readonly string[] Abilities =
        [
            "Data/_BinOutput/Ability/Beyond/AvatarAbilities/ConfigAbility_UGCAvatar_Beyd",
            "Data/_BinOutput/Ability/Beyond/AvatarAbilities/ConfigAbility_UGCAvatar_Beyd_Brawl",
            "Data/_BinOutput/Ability/Temp/MonsterAbilities/ConfigAbility_Monster_Abyss_Ice"
        ];
        private static readonly string[] Languages = ["CHS", "CHT"];

        public static string Resolve(string indexName, BinDataInspection result)
        {
            if (indexName?.Length != 8 || result == null ||
                !uint.TryParse(indexName, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint hash))
                return null;

            string table = result.Avatars != null ? "AvatarExcelConfigData"
                : result.Depots != null ? "AvatarSkillDepotExcelConfigData"
                : result.Skills != null ? "AvatarSkillExcelConfigData"
                : result.Levels != null ? "ProudSkillExcelConfigData"
                : result.Promotions != null ? (result.Promotions.IsWeapon ? "WeaponPromoteExcelConfigData" : "AvatarPromoteExcelConfigData")
                : result.Weapons != null ? "WeaponExcelConfigData"
                : result.Materials != null ? "MaterialExcelConfigData"
                : result.MaterialSources != null ? "MaterialSourceDataExcelConfigData"
                : result.Dungeons != null ? "DungeonExcelConfigData" : null;
            if (table != null)
            {
                string path = "Data/_ExcelBinOutput/" + table;
                return Matches(path, hash) ? path : null;
            }
            if (result.Effects?.Recognized == true)
                return Array.Find(Abilities, path => Matches(path, hash));
            if (result.TextMap?.Fields is not { Count: > 0 } fields)
                return null;

            // The first hash of every numbered CHS and CHT volume in 7.2.0
            // matched its path this way. EmbeddedData has a separate fixed name.
            uint shard = fields[0].Hash % 512;
            foreach (string language in Languages)
            {
                string medium = $"Data/_ExcelBinOutput/TextMap_Medium/{language}/Hash/{shard}";
                if (Matches(medium, hash)) return medium;
                string main = $"Data/_ExcelBinOutput/TextMap/{language}/Hash/{512 + shard}";
                if (Matches(main, hash)) return main;
                string embedded = $"Data/_ExcelBinOutput/TextMap/{language}/Hash/EmbeddedData";
                if (Matches(embedded, hash)) return embedded;
            }
            return null;
        }

        private static bool Matches(string path, uint indexHash) => IndexHash(path) == indexHash;

        public static uint IndexHash(string path)
        {
            // The 7.2 AssetIndex stores the low path-hash word in MD5 bytes [1,5).
            // All supported ASCII paths plus their Unity type suffix fit one 256-byte block.
            Span<byte> input = stackalloc byte[256];
            input.Clear();
            int length = Encoding.ASCII.GetBytes(path, input);
            ".MiHoYoBinData"u8.CopyTo(input[length..]);
            Span<byte> digest = stackalloc byte[16];
            MD5.HashData(input, digest);
            return BinaryPrimitives.ReadUInt32LittleEndian(digest[1..]);
        }
    }
}

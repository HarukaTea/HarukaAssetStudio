using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace HarukaStudio
{
    public sealed class NativePromotionCatalog
    {
        public static readonly string[] TableNames = ["AvatarPromoteExcelConfigData", "WeaponPromoteExcelConfigData",
            "MaterialExcelConfigData", "MaterialSourceDataExcelConfigData", "DungeonExcelConfigData"];

        public NativePromotionResult Avatars { get; }
        public NativePromotionResult Weapons { get; }
        public IReadOnlyDictionary<uint, NativeMaterial> Materials { get; }
        public IReadOnlyDictionary<uint, NativeMaterialSource> Sources { get; }
        public IReadOnlyDictionary<uint, NativeDungeon> Dungeons { get; }

        private NativePromotionCatalog(IEnumerable<BinDataInspection> inspections)
        {
            var tables = inspections.Where(t => t.Promotions != null || t.Avatars != null || t.Weapons != null ||
                t.Materials != null || t.MaterialSources != null || t.Dungeons != null).ToArray();
            if (tables.Select(t => t.LayoutVersion).Where(v => v != null).Distinct().Skip(1).Any())
                throw new InvalidDataException("Promotion tables have incompatible native layout versions.");
            Avatars = tables.Select(t => t.Promotions).SingleOrDefault(t => t?.IsWeapon == false);
            Weapons = tables.Select(t => t.Promotions).SingleOrDefault(t => t?.IsWeapon == true);
            Materials = tables.Select(t => t.Materials).SingleOrDefault(t => t != null)?.ToDictionary(r => r.Id);
            Sources = tables.Select(t => t.MaterialSources).SingleOrDefault(t => t != null)?.ToDictionary(r => r.Id);
            Dungeons = tables.Select(t => t.Dungeons).SingleOrDefault(t => t != null)?.ToDictionary(r => r.Id);
        }

        public static NativePromotionCatalog FromInspections(IEnumerable<BinDataInspection> inspections) => new(inspections);

        public static Task<NativePromotionCatalog> Load(SerializedFile file)
        {
            var payloads = TableNames.Select(name => NativeSkillCatalog.Payload(file, name)).ToArray();
            return Task.Run(() => new NativePromotionCatalog(payloads.Where(p => p != null).Select(p => BinDataInspector.Inspect(p, 0))));
        }
    }
}

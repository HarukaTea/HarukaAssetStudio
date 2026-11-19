using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace HarukaStudio
{
    public sealed class NativeSkillCatalog
    {
        public IReadOnlyDictionary<uint, NativeSkillDepotRow> Depots { get; }
        public IReadOnlyDictionary<uint, NativeAvatarSkill> Skills { get; }
        public ILookup<uint, NativeProudSkill> Levels { get; }

        private NativeSkillCatalog(IEnumerable<BinDataInspection> inspections)
        {
            var tables = inspections.Where(t => t.Avatars != null || t.Depots != null || t.Skills != null || t.Levels != null).ToArray();
            if (tables.Select(t => t.LayoutVersion).Where(v => v != null).Distinct().Skip(1).Any())
                throw new InvalidDataException("Skill tables have incompatible native layout versions.");
            Depots = tables.Where(t => t.Depots != null).Select(t => t.Depots).SingleOrDefault()?.ToDictionary(row => row.Id);
            Skills = tables.Where(t => t.Skills != null).Select(t => t.Skills).SingleOrDefault()?.ToDictionary(row => row.Id);
            Levels = tables.Where(t => t.Levels != null).Select(t => t.Levels).SingleOrDefault()?.ToLookup(row => row.GroupId);
        }

        public static NativeSkillCatalog FromInspections(IEnumerable<BinDataInspection> inspections) => new(inspections);

        internal static byte[] Payload(SerializedFile file, string table)
        {
            string name = BinDataAssetPath.IndexHash("Data/_ExcelBinOutput/" + table).ToString("x8");
            foreach (var index in file.Objects.OfType<IndexObject>())
            foreach (var entry in index.AssetMap)
            {
                var pointer = entry.Value.Object;
                if (entry.Key.Equals(name, StringComparison.OrdinalIgnoreCase) && pointer.m_FileID == 0 &&
                    pointer.TryGet<MiHoYoBinData>(out var bin)) return bin.RawData;
            }
            return null;
        }

        public static Task<NativeSkillCatalog> Load(SerializedFile file)
        {
            // Resolve pointers while the workspace owns this file. Only the immutable
            // payloads go to the worker, so closing a workspace cannot invalidate it.
            var depots = Payload(file, "AvatarSkillDepotExcelConfigData");
            var skills = Payload(file, "AvatarSkillExcelConfigData");
            var levels = Payload(file, "ProudSkillExcelConfigData");
            return Task.Run(() => new NativeSkillCatalog(new[] { depots, skills, levels }
                .Where(data => data != null).Select(data => BinDataInspector.Inspect(data, 0))));
        }
    }
}

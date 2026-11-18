using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace HarukaStudio
{
    public sealed class NativeSkillCatalog
    {
        public IReadOnlyDictionary<uint, NativeSkillDepotRow> Depots { get; }
        public IReadOnlyDictionary<uint, NativeAvatarSkill> Skills { get; }
        public ILookup<uint, NativeProudSkill> Levels { get; }

        private NativeSkillCatalog(byte[] depots, byte[] skills, byte[] levels)
        {
            Depots = NativeSkillDepot.Inspect(depots)?.ToDictionary(row => row.Id);
            Skills = NativeAvatarSkills.Inspect(skills)?.ToDictionary(row => row.Id);
            Levels = NativeProudSkills.Read(levels)?.ToLookup(row => row.GroupId);
        }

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
            return Task.Run(() => new NativeSkillCatalog(depots, skills, levels));
        }
    }
}

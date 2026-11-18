using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace HarukaStudio
{
    public sealed record BetaDanicaSkill(uint Id, string Slot, uint GroupId, uint PromoteLevel, bool IsPassive,
        uint NameHash, uint DescHash, string Name, string Description);

    // Only the verified CN 7.2.52 rows for avatar 10000147 and skill depot 14701.
    public sealed record BetaDanicaSkills(string SourcePath, string AvatarName, string AvatarDescription,
        IReadOnlyList<BetaDanicaSkill> Entries)
    {
        private sealed record TextField(uint TextHash, string IndexName, long PathId, string Sha256,
            int TextOffset, int ByteLength, string WordAddend);
        private sealed record SkillField(uint SkillId, string Slot, uint GroupId, int DepotOffset,
            int SkillIdOffset, int NameHashOffset, int DescHashOffset, TextField Name, TextField Description);

        private static readonly TextField AvatarNameField = new(2044438002, "a35728e3", 446,
            "0B695071A606479A625F465708346617AE170A7FE402695C24CF305D059263E7", 3077, 9, "0x3d624daa969bc77e");
        private static readonly TextField AvatarDescriptionField = new(3781395705, "cc132eaa", 170,
            "A271D66FE508115E2BB53AC6053D1562FC3065CEA05D5B5C91ACBF2135AAF1C9", 3539, 12, "0x44b1a4fa5d951828");
        private static readonly UTF8Encoding StrictUtf8 = new(false, true);

        public static Task<BetaDanicaSkills> Load(SerializedFile avatarFile)
        {
            // Capture the source before leaving the thread that owns the workspace.
            var source = avatarFile.originalPath;
            var game = avatarFile.game;
            var depot = NativeSkillCatalog.Payload(avatarFile, "AvatarSkillDepotExcelConfigData");
            var skills = NativeSkillCatalog.Payload(avatarFile, "AvatarSkillExcelConfigData");
            var levels = NativeSkillCatalog.Payload(avatarFile, "ProudSkillExcelConfigData");
            return Task.Run(() =>
            {
                CheckDigest(depot, "A6C53C64AA4DDF7517E7C9018656ACC4281788172461115C977910BE79B3B639", "AvatarSkillDepotExcelConfigData");
                CheckDigest(skills, "706F06359FFA9F62F3CB643D26E527A352D73C34D5BAE376155EA7E3C17424EC", "AvatarSkillExcelConfigData");
                CheckDigest(levels, "2FA97C1892071B8E6F3514F78CA3782050C0A2F1BB443C33817E009AE6588BF5", "ProudSkillExcelConfigData");
                if ((ReadWord(depot, 0x5E7B) ^ 0x0A40A46Cu) != 14701)
                    throw new InvalidDataException("Unexpected skill depot ID in the CN 7.2.52 Danica row.");

                var blocks = Path.GetDirectoryName(Path.GetDirectoryName(source));
                if (string.IsNullOrEmpty(blocks)) throw new IOException("Could not locate the client's blocks directory from the avatar archive.");
                var path = Path.Combine(blocks, "01", "36619619.blk");
                if (!File.Exists(path)) throw new FileNotFoundException("The adjacent CN 7.2.52 CHS Medium archive is missing.", path);

                using var profile = typeof(BetaDanicaSkills).Assembly.GetManifestResourceStream("HarukaStudio.Danica752.json")
                    ?? throw new InvalidDataException("The CN 7.2.52 skill shard profile is missing.");
                var fields = JsonSerializer.Deserialize<SkillField[]>(profile, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                var texts = ReadTexts(path, game, fields.SelectMany(row => new[] { row.Name, row.Description })
                    .Append(AvatarNameField).Append(AvatarDescriptionField));
                var entries = new List<BetaDanicaSkill>(fields.Length);
                foreach (var row in fields)
                {
                    bool passive = row.GroupId != 0;
                    byte[] table = passive ? levels : skills;
                    uint nameWord = ReadWord(table, row.NameHashOffset);
                    uint descWord = ReadWord(table, row.DescHashOffset);
                    uint nameHash = unchecked(nameWord - (passive ? 0x720EAC55u : 0xD4226E20u));
                    uint descHash = passive ? unchecked(descWord - 0x47C9E39Bu) : unchecked((descWord ^ 0x095A06ABu) - 0xD89E9474u);
                    if (nameHash != row.Name.TextHash || descHash != row.Description.TextHash)
                        throw new InvalidDataException($"Text hashes did not match the shard records for skill {row.SkillId}.");
                    var (id, group, promote) = ReadReference(row, depot, table);
                    entries.Add(new(id, row.Slot, group, promote, passive,
                        nameHash, descHash, texts[nameHash], texts[descHash]));
                }
                return new BetaDanicaSkills(path, texts[AvatarNameField.TextHash], texts[AvatarDescriptionField.TextHash], entries);
            });
        }

        private static uint ReadWord(byte[] table, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(table.AsSpan(offset));

        private static (uint Id, uint Group, uint Promote) ReadReference(SkillField row, byte[] depot, byte[] table)
        {
            uint idWord = ReadWord(table, row.SkillIdOffset);
            if (row.GroupId == 0)
            {
                uint id = idWord ^ 0x2F6D531Eu;
                uint depotWord = ReadWord(depot, row.DepotOffset);
                uint reference = row.DepotOffset == 0x5E0F ? unchecked(depotWord - 0x18F06Au) : depotWord ^ 0x120378F6u;
                if (id != row.SkillId || id != reference)
                    throw new InvalidDataException($"Active skill row and depot reference differ for {row.SkillId}.");
                return (id, 0, 0);
            }

            uint proudId = unchecked(idWord - 0x5672BC4Fu);
            uint group = ReadWord(table, row.DescHashOffset + 4) ^ 0xDBF51E68u;
            uint depotGroup = unchecked(ReadWord(depot, row.DepotOffset + 2) + 0x842u) ^ 0x07710A97u;
            if (proudId != row.SkillId || group != depotGroup || group != row.GroupId)
                throw new InvalidDataException($"Passive talent row and depot group differ for {row.SkillId}.");
            uint promote = BinaryPrimitives.ReadUInt16LittleEndian(depot.AsSpan(row.DepotOffset)) switch
            {
                0x9F42 => 0,
                0x9F3A => ReadWord(depot, row.DepotOffset + 6) switch
                {
                    0x4026D330 => 1,
                    0x4026D335 => 4,
                    _ => throw new InvalidDataException($"Unexpected promotion level for group {group}.")
                },
                _ => throw new InvalidDataException($"Unexpected passive talent slot for group {group}.")
            };
            return (proudId, group, promote);
        }

        private static Dictionary<uint, string> ReadTexts(string path, Game game, IEnumerable<TextField> fields)
        {
            var requested = fields.ToLookup(field => field.PathId);
            var output = new Dictionary<uint, string>();
            using var reader = new FileReader(path);
            var bundle = new Blb3File(reader);
            var manager = new AssetsManager { Game = game };
            try
            {
                foreach (var node in bundle.fileList)
                {
                    using var cab = new FileReader(node.fileName, node.stream, leaveOpen: true);
                    if (cab.FileType != FileType.AssetsFile) continue;
                    var file = new SerializedFile(cab, manager);
                    if (file.IsVersionStripped) file.SetVersion(bundle.m_Header.unityRevision);
                    var objectById = file.m_Objects.Where(info => info.classID == (int)ClassIDType.MiHoYoBinData)
                        .ToDictionary(info => info.m_PathID);
                    foreach (var info in file.m_Objects.Where(info => info.classID == (int)ClassIDType.IndexObject))
                    {
                        var index = new IndexObject(new ObjectReader(cab, file, info, game));
                        foreach (var entry in index.AssetMap)
                        {
                            var pointer = entry.Value.Object;
                            if (pointer.m_FileID != 0 || !requested.Contains(pointer.m_PathID) ||
                                !objectById.TryGetValue(pointer.m_PathID, out var data)) continue;
                            var matches = requested[pointer.m_PathID].Where(field => field.IndexName.Equals(entry.Key, StringComparison.OrdinalIgnoreCase)).ToArray();
                            if (matches.Length == 0) continue;
                            var raw = new MiHoYoBinData(new ObjectReader(cab, file, data, game)).RawData;
                            CheckDigest(raw, matches[0].Sha256, $"CHS shard {entry.Key}");
                            foreach (var field in matches) output.Add(field.TextHash, Decode(raw, field));
                        }
                    }
                }
            }
            finally
            {
                foreach (var node in bundle.fileList) node.stream.Dispose();
                manager.tokenSource.Dispose();
            }
            if (output.Count != requested.Sum(group => group.Count()))
                throw new InvalidDataException("The adjacent CHS Medium archive is missing verified text shards.");
            return output;
        }

        private static void CheckDigest(byte[] data, string digest, string subject)
        {
            if (data == null || !Convert.ToHexString(SHA256.HashData(data)).Equals(digest, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"{subject} does not match the verified CN 7.2.52 raw payload.");
        }

        private static string Decode(byte[] raw, TextField field)
        {
            byte[] bytes = raw.AsSpan(field.TextOffset, field.ByteLength).ToArray();
            ulong addend = ulong.Parse(field.WordAddend.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
            Span<byte> word = stackalloc byte[8];
            for (int i = 0; i < bytes.Length; i += 8)
            {
                var part = bytes.AsSpan(i, Math.Min(8, bytes.Length - i));
                word.Clear();
                part.CopyTo(word);
                BinaryPrimitives.WriteUInt64LittleEndian(word, unchecked(BinaryPrimitives.ReadUInt64LittleEndian(word) - addend));
                word[..part.Length].CopyTo(part);
            }
            return StrictUtf8.GetString(bytes);
        }
    }
}

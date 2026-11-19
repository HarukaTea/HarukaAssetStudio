using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace HarukaStudio
{
    /// <summary>
    /// Reads the independently verified CHS Medium records from the adjacent 7.2.52
    /// client archive. This is a partial local TextMap, indexed only by text hash.
    /// Configuration tables and character IDs are deliberately outside this reader.
    /// Unknown hashes remain available for lookup in an imported TextMap.
    /// </summary>
    public sealed class LocalTextMap752
    {
        private sealed record TextField(uint TextHash, string IndexName, string Sha256,
            int TextOffset, int ByteLength, string WordAddend);

        // Record boundaries and constants were verified against the native CHS shards.
        // The plaintext used for calibration came from the matching Nanoka 7.2.52 data.
        // Only offsets, hashes and constants are embedded; there is no embedded plaintext.
        private static readonly Lazy<TextField[]> Profile = new(() =>
        {
            using var stream = typeof(LocalTextMap752).Assembly.GetManifestResourceStream("HarukaStudio.LocalTextMap752.json")
                ?? throw new InvalidDataException("The verified 7.2.52 local TextMap profile is missing.");
            return JsonSerializer.Deserialize<TextField[]>(stream, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                ?? throw new InvalidDataException("The verified 7.2.52 local TextMap profile is invalid.");
        });
        private static readonly UTF8Encoding StrictUtf8 = new(false, true);

        public string SourcePath { get; }
        public IReadOnlyDictionary<uint, string> Entries { get; }
        public int MissingCount { get; }

        private LocalTextMap752(string source, Dictionary<uint, string> entries)
        {
            SourcePath = source;
            Entries = new ReadOnlyDictionary<uint, string>(entries);
            MissingCount = Profile.Value.Length - entries.Count;
        }

        public bool TryGet(uint hash, out string text) => Entries.TryGetValue(hash, out text);

        public static Task<LocalTextMap752> Load(SerializedFile file)
        {
            // Capture immutable inputs before the workspace can close or replace the file.
            return Load(file.originalPath, file.game);
        }

        public static Task<LocalTextMap752> Load(string sourceArchivePath, Game game)
        {
            var blocks = string.IsNullOrEmpty(sourceArchivePath) ? null : Path.GetDirectoryName(Path.GetDirectoryName(sourceArchivePath));
            var path = string.IsNullOrEmpty(blocks) ? null : Path.Combine(blocks, "01", "36619619.blk");
            return Task.Run(() => ReadArchive(path, game));
        }

        public static LocalTextMap752 ReadArchive(string path, Game game)
        {
            var output = new Dictionary<uint, string>();
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return new(path, output);

            var requested = Profile.Value.ToLookup(field => field.IndexName, StringComparer.OrdinalIgnoreCase);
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
                            if (pointer.m_FileID != 0 || !requested.Contains(entry.Key) ||
                                !objectById.TryGetValue(pointer.m_PathID, out var data)) continue;
                            var fields = requested[entry.Key].ToArray();
                            var raw = new MiHoYoBinData(new ObjectReader(cab, file, data, game)).RawData;
                            string digest = Convert.ToHexString(SHA256.HashData(raw));
                            if (!fields.All(field => digest.Equals(field.Sha256, StringComparison.OrdinalIgnoreCase)))
                            {
                                // A changed shard must not invalidate the separately parsed skill tables.
                                Logger.Warning($"Skipping local TextMap shard {entry.Key}: the raw payload differs from the verified profile.");
                                continue;
                            }
                            foreach (var field in fields)
                            {
                                if (field.TextOffset < 0 || field.ByteLength <= 0 || field.TextOffset > raw.Length - field.ByteLength)
                                    throw new InvalidDataException("A local TextMap record is outside its verified payload.");
                                output[field.TextHash] = Decode(raw.AsSpan(field.TextOffset, field.ByteLength), field.WordAddend);
                            }
                        }
                    }
                }
            }
            finally
            {
                foreach (var node in bundle.fileList) node.stream.Dispose();
                manager.tokenSource.Dispose();
            }
            return new(path, output);
        }

        private static string Decode(ReadOnlySpan<byte> encoded, string constant)
        {
            ulong addend = ulong.Parse(constant.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
            byte[] bytes = encoded.ToArray();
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

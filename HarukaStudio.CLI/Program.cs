using System;
using System.Globalization;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarukaStudio.CLI.Properties;
using Newtonsoft.Json;
using static HarukaStudio.CLI.Studio;

namespace HarukaStudio.CLI 
{
    public class Program
    {
        public static int Main(string[] args)
        {
            CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.GetCultureInfo("en-US");
            return CommandLine.Init(args);
        }

        public static int Run(Options o)
        {
            bool previousSilent = Logger.Silent;
            try
            {
                Logger.Silent = o.Silent;
                var game = GameManager.GetGame(o.GameName);

                if (game == null)
                {
                    Console.WriteLine("Invalid Game !!");
                    Console.WriteLine(GameManager.SupportedGames());
                    return 1;
                }

                var filters = o.TypeFilter?.Select(OptionsBinder.ParseTypeFilter).ToArray() ?? [];
                // Use the same root candidates when building, loading and directly
                // exporting VFX. GameObject is otherwise parse-only by default.
                if (o.ExportVfx && filters.Length == 0)
                    filters = [(ClassIDType.GameObject, TypeFlag.Both)];
                Studio.Game = game;
                Logger.Default = new ConsoleLogger { UseColor = CommandLine.UseColor };
                Logger.Flags = o.LoggerFlags.Aggregate(LoggerEvent.None, (flags, value) => flags | value);
                Logger.FileName = "cli-log.txt";
                Logger.FileLogging = !o.Silent && Settings.Default.enableFileLogging;
                int previousErrors = Logger.ErrorCount;
                AssetsHelper.Minimal = Settings.Default.minimalAssetMap;
                AssetsHelper.SetUnityVersion(o.UnityVersion);

                TypeFlags.SetTypes(TypeFlags.ParseTypes(Settings.Default.types));

                var classTypeFilter = filters.Select(filter => filter.Type).ToArray();
                foreach (var (type, flags) in filters)
                    TypeFlags.SetType(type, flags.HasFlag(TypeFlag.Parse), flags.HasFlag(TypeFlag.Export));

                // A type may need parsing for another asset while its own output stays raw.
                var exportOnly = classTypeFilter.Where(type => type.CanExport() && !type.CanParse()).ToHashSet();
                void RequireParsing(ClassIDType type) => TypeFlags.SetType(type, true, type.CanExport());
                if (classTypeFilter.Any(type => (type is ClassIDType.GameObject or ClassIDType.Animator)
                    && type.CanExport() && (type.CanParse() || o.ExportVfx)))
                {
                    RequireParsing(ClassIDType.GameObject);
                    RequireParsing(ClassIDType.Animator);
                    RequireParsing(ClassIDType.Texture2D);
                    if (Settings.Default.exportMaterials) RequireParsing(ClassIDType.Material);
                }
                if (o.GroupAssetsType == AssetGroupOption.ByContainer &&
                    (!exportOnly.Contains(ClassIDType.AssetBundle) ||
                     classTypeFilter.Any(type => type != ClassIDType.AssetBundle && type.CanExport())))
                    RequireParsing(ClassIDType.AssetBundle);

                assetsManager.Silent = o.Silent;
                assetsManager.ResolveDependencies = false;
                assetsManager.Game = game;
                assetsManager.SpecifyUnityVersion = o.UnityVersion;

                if (o.Key != default)
                {
                    MiHoYoBinData.Encrypted = true;
                    MiHoYoBinData.Key = o.Key;
                }

                if (o.AIFile != null && game.Type.IsGI())
                {
                    if (!ResourceIndex.TryLoad(o.AIFile.FullName)) return 1;
                }

                if (o.DummyDllFolder != null)
                {
                    assemblyLoader.Load(o.DummyDllFolder.FullName);
                }

                bool directoryInput = Directory.Exists(o.Input.FullName);
                if (!directoryInput && !ImportHelper.AssetFileExists(o.Input.FullName))
                    throw new FileNotFoundException("Input path does not exist.", o.Input.FullName);
                string baseFolder = directoryInput ? o.Input.FullName : o.Input.DirectoryName;
                string[] files;
                ILookup<string, AssetEntry> mapEntries = null;

                bool loadMap = o.MapOp.HasFlag(MapOpType.Load);
                bool cabMap = o.MapOp.HasFlag(MapOpType.CABMap);
                bool assetMap = o.MapOp.HasFlag(MapOpType.AssetMap);
                if (o.MapOp == MapOpType.Load)
                {
                    var extension = Path.GetExtension(o.MapName).ToLowerInvariant();
                    cabMap = extension == ".bin";
                    assetMap = extension is ".json" or ".map" or ".xml";
                    if (!cabMap && !assetMap)
                        throw new ArgumentException("Specify a .bin, .map, .json or .xml file, or use --map_op Load,CABMap or Load,AssetMap.");
                }
                if (loadMap && cabMap)
                {
                    if (!AssetsHelper.EnsureCABMap(o.MapName)) return 1;
                    assetsManager.ResolveDependencies = true;
                }
                if (loadMap && assetMap)
                {
                    mapEntries = AssetsHelper.ReadAssetMapEntries(o.MapName, o.MapType, classTypeFilter, o.NameFilter, o.ContainerFilter, game.Type)
                        .ToLookup(entry => ImportHelper.GetLogicalPath(Path.GetFullPath(entry.Source)), StringComparer.OrdinalIgnoreCase);
                    files = mapEntries.Select(group => group.Key).ToArray();
                }
                else
                {
                    Logger.Info("Scanning for files...");
                    files = directoryInput
                        ? Directory.EnumerateFiles(o.Input.FullName, "*.*", SearchOption.AllDirectories).OrderBy(x => x.Length).ToArray()
                        : [o.Input.FullName];
                }
                Logger.Info($"Found {files.Length} files");
                o.Output.Create();
                if (o.MapOp.HasFlag(MapOpType.Both) || (!loadMap && cabMap && assetMap))
                    AssetsHelper.BuildBoth(files, o.MapName, baseFolder, game, o.Output.FullName, o.MapType, classTypeFilter, o.NameFilter, o.ContainerFilter).GetAwaiter().GetResult();
                else if (!loadMap && cabMap)
                    AssetsHelper.BuildCABMap(files, o.MapName, baseFolder, game);
                else if (!loadMap && assetMap)
                    AssetsHelper.BuildAssetMap(files, o.MapName, game, o.Output.FullName, o.MapType, classTypeFilter, o.NameFilter, o.ContainerFilter).GetAwaiter().GetResult();

                if (files.Length > 0 && (o.MapOp.Equals(MapOpType.None) || loadMap))
                {
                    var i = 0;

                    var toReadFile = ImportHelper.ProcessingSplitFiles(files.ToList());

                    var fileList = new List<string>(toReadFile);
                    var vfxExporter = o.ExportVfx ? new VfxPackageExporter(o.Output.FullName) : null;
                    foreach (var file in fileList)
                    {
                        assetsManager.FilterData.Items = mapEntries == null ? [] :
                            mapEntries[file].Select(AssetsManager.AssetFilterDataItem.FromEntry).ToList();
                        if (mapEntries != null && assetsManager.FilterData.Items.Count == 0) continue;
                        assetsManager.LoadFiles([file], mergeSplitAssets: false);
                        if (assetsManager.assetsFileList.Count > 0)
                        {
                            BuildAssetData(classTypeFilter, exportOnly, o, assetsManager.ResolveDependencies ? file : null, ref i);
                            if (vfxExporter != null)
                            {
                                foreach (var item in exportableAssets)
                                {
                                    if (item.Asset is not GameObject go || string.IsNullOrEmpty(go.m_Name)) continue;
                                    if (go.m_Transform != null && !go.m_Transform.m_Father.IsNull) continue;
                                    if (!go.HasVfx()) continue;
                                    vfxExporter.ExportEffectPrefab(go, (VfxExportMetadata)null);
                                }
                            }
                            else
                            {
                                ExportAssets(o.Output.FullName, exportableAssets, o.GroupAssetsType, o.AssetExportType);
                            }
                        }
                        exportableAssets.Clear();
                        assetsManager.Clear();
                    }
                    if (vfxExporter != null)
                    {
                        Logger.Info($"Exported {vfxExporter.ExportedEffects} VFX packages (textures={vfxExporter.ExportedTextures}, meshes={vfxExporter.ExportedMeshes}, missingTex={vfxExporter.MissingTextures}, missingMesh={vfxExporter.MissingMeshes}).");
                    }
                }
                if (Properties.Settings.Default.scrapeMonos)
                {
                    File.WriteAllLines("./Maps/PathStrings_Sorted.txt", PathStrings.Distinct().OrderBy(p => p));
                    File.WriteAllLines("./Maps/VOStrings_Sorted.txt", VOStrings.Distinct().OrderBy(p => p));
                    File.WriteAllLines("./Maps/EventStrings_Sorted.txt", EventStrings.Distinct().OrderBy(p => p));
                }
                return Logger.ErrorCount == previousErrors ? 0 : 1;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                if (Logger.FileLogging && Logger.Flags.HasFlag(LoggerEvent.Error))
                    Logger.File.Log(LoggerEvent.Error, e.ToString());
                return 1;
            }
            finally
            {
                Logger.FileLogging = false;
                Logger.Silent = previousSilent;
            }
        }
    }
}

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
            try
            {
                var game = GameManager.GetGame(o.GameName);

                if (game == null)
                {
                    Console.WriteLine("Invalid Game !!");
                    Console.WriteLine(GameManager.SupportedGames());
                    return 1;
                }

                var filters = o.TypeFilter?.Select(OptionsBinder.ParseTypeFilter).ToArray() ?? [];
                Studio.Game = game;
                Logger.Default = new ConsoleLogger { UseColor = CommandLine.UseColor };
                Logger.Flags = o.LoggerFlags.Aggregate((e, x) => e |= x);
                Logger.FileName = "cli-log.txt";
                Logger.FileLogging = Settings.Default.enableFileLogging;
                int previousErrors = Logger.ErrorCount;
                AssetsHelper.Minimal = Settings.Default.minimalAssetMap;
                AssetsHelper.SetUnityVersion(o.UnityVersion);

                TypeFlags.SetTypes(TypeFlags.ParseTypes(Settings.Default.types));

                var classTypeFilter = filters.Select(filter => filter.Type).ToArray();
                if (filters.Length > 0)
                {
                    var exportTexture2D = false;
                    var exportMaterial = false;
                    foreach (var (type, flags) in filters)
                    {
                        bool export = flags.HasFlag(TypeFlag.Export);
                        if (type == ClassIDType.Texture2D) exportTexture2D = export;
                        else if (type == ClassIDType.Material) exportMaterial = export;
                        TypeFlags.SetType(type, flags.HasFlag(TypeFlag.Parse), export);
                    }

                    if (ClassIDType.GameObject.CanExport() || ClassIDType.Animator.CanExport())
                    {
                        TypeFlags.SetType(ClassIDType.Texture2D, true, exportTexture2D);
                        if (Settings.Default.exportMaterials)
                        {
                            TypeFlags.SetType(ClassIDType.Material, true, exportMaterial);
                        }
                        if (ClassIDType.GameObject.CanExport())
                        {
                            TypeFlags.SetType(ClassIDType.Animator, true, false);
                        }
                        else if(ClassIDType.Animator.CanExport())
                        {
                            TypeFlags.SetType(ClassIDType.GameObject, true, false);
                        }
                    }
                }

                if (o.GroupAssetsType == AssetGroupOption.ByContainer)
                {
                    TypeFlags.SetType(ClassIDType.AssetBundle, true, false);
                }

                assetsManager.Silent = o.Silent;
                assetsManager.Game = game;
                assetsManager.SpecifyUnityVersion = o.UnityVersion;
                o.Output.Create();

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
                if (!directoryInput && !File.Exists(o.Input.FullName))
                    throw new FileNotFoundException("Input path does not exist.", o.Input.FullName);
                string baseFolder = directoryInput ? o.Input.FullName : o.Input.DirectoryName;
                string[] files;
                ILookup<string, AssetEntry> mapEntries = null;

                bool loadMap = o.MapOp.HasFlag(MapOpType.Load);
                bool cabMap = o.MapOp.HasFlag(MapOpType.CABMap);
                bool assetMap = o.MapOp.HasFlag(MapOpType.AssetMap);
                if (loadMap && cabMap)
                {
                    bool ok = File.Exists(o.MapName)
                        ? AssetsHelper.LoadCABMap(o.MapName)
                        : AssetsHelper.LoadCABMapInternal(o.MapName.EndsWith(".bin", StringComparison.OrdinalIgnoreCase) ? o.MapName[..^4] : o.MapName);
                    if (!ok) return 1;
                    assetsManager.ResolveDependencies = true;
                }
                if (loadMap && assetMap)
                {
                    mapEntries = AssetsHelper.ReadAssetMapEntries(o.MapName, o.MapType, classTypeFilter, o.NameFilter, o.ContainerFilter, game.Type)
                        .ToLookup(entry => Path.GetFullPath(entry.Source), StringComparer.OrdinalIgnoreCase);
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
                            if (vfxExporter != null)
                            {
                                foreach (var sf in assetsManager.assetsFileList)
                                {
                                    foreach (var obj in sf.Objects)
                                    {
                                        if (obj is not GameObject go || string.IsNullOrEmpty(go.m_Name)) continue;
                                        if (go.m_Transform != null && !go.m_Transform.m_Father.IsNull) continue;
                                        if (!o.NameFilter.IsNullOrEmpty() && !o.NameFilter.Any(r => r.IsMatch(go.m_Name))) continue;
                                        if (!go.HasVfx()) continue;
                                        vfxExporter.ExportEffectPrefab(go, (VfxExportMetadata)null);
                                    }
                                }
                            }
                            else
                            {
                                BuildAssetData(classTypeFilter, o.NameFilter, o.ContainerFilter, ref i);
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
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;

namespace HarukaStudio
{
    public class AssetInfo
    {
        public int preloadIndex;
        public int preloadSize;
        public PPtr<Object> asset;

        public AssetInfo(ObjectReader reader)
        {
            preloadIndex = reader.ReadInt32();
            preloadSize = reader.ReadInt32();
            asset = new PPtr<Object>(reader);
        }
    }

    public sealed class ContainerReferences
    {
        private readonly List<(PPtr<Object> Target, string Path)> preloads = new();
        private readonly List<(PPtr<Object> Target, string Path)> direct = new();

        public void Add(AssetBundle bundle, bool useBundleName = false)
        {
            foreach (var (key, info) in bundle.m_Container)
            {
                string path = useBundleName && !string.IsNullOrEmpty(bundle.Name) && int.TryParse(key, out _)
                    ? bundle.Name : key;
                if (!info.asset.IsNull) direct.Add((info.asset, path));
                if (info.preloadSize == 0) continue;
                if (info.preloadIndex < 0 || info.preloadSize < 0 ||
                    info.preloadIndex > bundle.m_PreloadTable.Count - info.preloadSize)
                {
                    Logger.Warning($"Skipping invalid preload range for container {key} in {bundle.assetsFile.fileName}.");
                    continue;
                }
                int end = info.preloadIndex + info.preloadSize;
                for (int i = info.preloadIndex; i < end; i++)
                    preloads.Add((bundle.m_PreloadTable[i], path));
            }
        }

        public void Add(ResourceManager manager)
        {
            foreach (var (path, target) in manager.m_Container)
                direct.Add((target, path));
        }

        // Apply shared dependencies first so an asset's own path always wins, across bundles too.
        public IEnumerable<((SerializedFile File, long PathID) Key, string Path)> Resolve()
        {
            foreach (var (target, path) in preloads.Concat(direct))
                if (target.TryResolveTarget(out var file, out var pathID))
                    yield return ((file, pathID), path);
        }
    }

    public sealed class AssetBundle : NamedObject
    {
        public List<PPtr<Object>> m_PreloadTable;
        public List<KeyValuePair<string, AssetInfo>> m_Container;

        public AssetBundle(ObjectReader reader) : base(reader)
        {

            var m_PreloadTableSize = reader.ReadInt32();
            m_PreloadTable = new List<PPtr<Object>>();
            for (int i = 0; i < m_PreloadTableSize; i++)
            {
                m_PreloadTable.Add(new PPtr<Object>(reader));
            }

            var m_ContainerSize = reader.ReadInt32();
            m_Container = new List<KeyValuePair<string, AssetInfo>>();
            for (int i = 0; i < m_ContainerSize; i++)
            {
                m_Container.Add(new KeyValuePair<string, AssetInfo>(reader.ReadAlignedString(), new AssetInfo(reader)));
            }
        }
    }
}

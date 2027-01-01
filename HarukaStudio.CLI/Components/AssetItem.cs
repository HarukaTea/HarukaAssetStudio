namespace HarukaStudio.CLI
{
    public class AssetItem
    {
        private readonly Object _pinnedAsset;

        public string Text;
        public SerializedFile SourceFile;
        public string Container = string.Empty;
        public string TypeString;
        public long m_PathID;
        public long FullSize;
        public ClassIDType Type;
        public string InfoText;
        public string UniqueID;
        internal bool ExportRawOnly { get; init; }

        public Object Asset => _pinnedAsset ?? SourceFile?.GetObject(m_PathID);

        public AssetItem(SerializedFile sourceFile, ObjectSummary summary)
        {
            SourceFile = sourceFile;
            Text = summary.Name;
            Type = summary.Type;
            TypeString = Type.ToString();
            m_PathID = summary.PathID;
            FullSize = summary.FullSize;
        }

        public AssetItem(Object asset)
        {
            SourceFile = asset.assetsFile;
            if (SourceFile == null || !SourceFile.TryGetObjectInfo(asset.m_PathID, out _))
                _pinnedAsset = asset;
            Text = asset.Name;
            Type = asset.type;
            TypeString = Type.ToString();
            m_PathID = asset.m_PathID;
            FullSize = asset.byteSize;
        }
    }
}

namespace HarukaStudio.Desktop
{
    public class AssetItem
    {
        private readonly Object _pinnedAsset;
        private string _hash;

        public string Text;
        public SerializedFile SourceFile;
        public string Container = string.Empty;
        internal (string Container, string Name)? IndexSource;
        public string TypeString;
        public long m_PathID;
        public long FullSize;
        public ClassIDType Type;
        public string InfoText;
        public string UniqueID;
        public GameObjectTreeNode TreeNode;
        public string RawSourcePath;

        public Object Asset => _pinnedAsset ?? SourceFile?.GetObject(m_PathID);

        public string Hash
        {
            get
            {
                if (_hash != null)
                    return _hash;
                var asset = Asset;
                if (asset == null)
                    return _hash = string.Empty;
                try { _hash = asset.GetHash(); }
                catch (System.Exception ex) when (asset is AudioClip or VideoClip && ex is System.IO.IOException or System.UnauthorizedAccessException)
                {
                    _hash = string.Empty;
                    Logger.Warning($"Could not hash {asset.type} {Text}: {ex.Message}");
                }
                return _hash;
            }
            set => _hash = value;
        }

        public AssetItem(string path, byte[] payload)
        {
            RawSourcePath = System.IO.Path.GetFullPath(path);
            _pinnedAsset = new MiHoYoBinData(payload);
            Text = System.IO.Path.GetFileNameWithoutExtension(path);
            Type = ClassIDType.MiHoYoBinData;
            TypeString = Type.ToString();
            FullSize = payload.Length;
            _hash = System.Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(payload)).ToLowerInvariant();
            UniqueID = _hash[..16];
        }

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

        public string[] Cells() => [Text, Container, UiText.AssetType(Type), RawSourcePath == null ? m_PathID.ToString() : "—", FullSize.ToString(), Hash];
    }
}

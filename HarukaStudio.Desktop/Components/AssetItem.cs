namespace HarukaStudio.Desktop
{
    public class AssetItem
    {
        public string Text;
        public Object Asset;
        public SerializedFile SourceFile;
        public string Container = string.Empty;
        internal (string Container, string Name)? IndexSource;
        public string TypeString;
        public long m_PathID;
        public long FullSize;
        public ClassIDType Type;
        public string Hash;
        public string InfoText;
        public string UniqueID;
        public GameObjectTreeNode TreeNode;
        public string RawSourcePath;

        public AssetItem(string path, byte[] payload)
        {
            RawSourcePath = System.IO.Path.GetFullPath(path);
            Asset = new MiHoYoBinData(payload);
            Text = System.IO.Path.GetFileNameWithoutExtension(path);
            Type = ClassIDType.MiHoYoBinData;
            TypeString = Type.ToString();
            FullSize = payload.Length;
            Hash = System.Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(payload)).ToLowerInvariant();
            UniqueID = Hash[..16];
        }

        public AssetItem(Object asset)
        {
            Asset = asset;
            Text = asset.Name;
            SourceFile = asset.assetsFile;
            Type = asset.type;
            TypeString = Type.ToString();
            m_PathID = asset.m_PathID;
            FullSize = asset.byteSize;
            try { Hash = asset.GetHash(); }
            catch (System.Exception ex) when (asset is AudioClip or VideoClip && ex is System.IO.IOException or System.UnauthorizedAccessException)
            {
                Hash = string.Empty;
                Logger.Warning($"Could not hash {asset.type} {Text}: {ex.Message}");
            }
        }

        public string[] Cells() => [Text, Container, UiText.AssetType(Type), RawSourcePath == null ? m_PathID.ToString() : "—", FullSize.ToString(), Hash];
    }
}

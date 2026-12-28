namespace HarukaStudio.Desktop
{
    internal sealed record AssetIndexVersionItem(string Version, bool IsCached)
    {
        public override string ToString() => Version + (IsCached ? "（已缓存）" : "");
    }

    internal static class UiText
    {
        public static string AssetType(ClassIDType type) => type.ToString();

        public static string AssetTypeLabel(ClassIDType type)
        {
            var label = type switch
            {
                ClassIDType.Animation => "动画",
                ClassIDType.AnimationClip => "动画剪辑",
                ClassIDType.Animator => "动画器",
                ClassIDType.AnimatorController => "动画器控制器",
                ClassIDType.AnimatorOverrideController => "动画器覆盖控制器",
                ClassIDType.AssetBundle => "资源包",
                ClassIDType.AudioClip => "音频剪辑",
                ClassIDType.Avatar => "化身",
                ClassIDType.Font => "字体",
                ClassIDType.GameObject => "游戏对象",
                ClassIDType.LineRenderer => "线条渲染器",
                ClassIDType.Material => "材质",
                ClassIDType.Mesh => "网格",
                ClassIDType.MeshFilter => "网格过滤器",
                ClassIDType.MeshRenderer => "网格渲染器",
                ClassIDType.MonoScript => "脚本资源",
                ClassIDType.MovieTexture => "影片纹理",
                ClassIDType.ParticleSystem => "粒子系统",
                ClassIDType.ParticleSystemRenderer => "粒子系统渲染器",
                ClassIDType.PlayerSettings => "Player 设置",
                ClassIDType.RectTransform => "矩形变换",
                ClassIDType.ResourceManager => "资源管理器",
                ClassIDType.Shader => "着色器",
                ClassIDType.SkinnedMeshRenderer => "蒙皮网格渲染器",
                ClassIDType.Sprite => "精灵",
                ClassIDType.SpriteAtlas => "精灵图集",
                ClassIDType.TextAsset => "文本资源",
                ClassIDType.Texture2D => "二维纹理",
                ClassIDType.TrailRenderer => "拖尾渲染器",
                ClassIDType.Transform => "变换",
                ClassIDType.VideoClip => "视频剪辑",
                _ => null
            };
            return label == null ? type.ToString() : $"{label}（{type}）";
        }

        public static string Column(string name) => name is "Hash" or "SHA256Hash" ? "SHA256 Hash" : name;

        public static string GameVersion(GameType type) => type switch
        {
            GameType.GI => "原神正式服",
            GameType.Normal => "普通 Unity",
            GameType.Planet => "星布谷地 1.0.0",
            _ => type.ToString()
        };

        public static string LogLevel(LoggerEvent level) => level.ToString();

        public static string LogLevelLabel(LoggerEvent level) => level switch
        {
            LoggerEvent.Verbose => "详细",
            LoggerEvent.Debug => "调试",
            LoggerEvent.Info => "信息",
            LoggerEvent.Warning => "警告",
            LoggerEvent.Error => "错误",
            _ => level.ToString()
        };
    }
}

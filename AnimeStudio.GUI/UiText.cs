using System;

namespace AnimeStudio.GUI
{
    internal sealed record AssetIndexVersionItem(string Version, bool IsCached)
    {
        public override string ToString() => Version + (IsCached ? "（已缓存）" : "");
    }

    // Translate presentation only. Persisted enum names and resource identifiers remain stable.
    internal static class UiText
    {
        public static string AssetType(ClassIDType type) => type switch
        {
            ClassIDType.UnknownType => "未知类型",
            ClassIDType.Object => "对象",
            ClassIDType.GameObject => "游戏对象",
            ClassIDType.Component => "组件",
            ClassIDType.Transform => "变换",
            ClassIDType.RectTransform => "矩形变换",
            ClassIDType.Camera => "相机",
            ClassIDType.Material => "材质",
            ClassIDType.Mesh => "网格",
            ClassIDType.MeshFilter => "网格过滤器",
            ClassIDType.MeshRenderer => "网格渲染器",
            ClassIDType.SkinnedMeshRenderer => "蒙皮网格渲染器",
            ClassIDType.Renderer => "渲染器",
            ClassIDType.Texture => "贴图",
            ClassIDType.Texture2D => "二维贴图",
            ClassIDType.Texture3D => "三维贴图",
            ClassIDType.Texture2DArray => "二维贴图数组",
            ClassIDType.RenderTexture => "渲染贴图",
            ClassIDType.Cubemap => "立方体贴图",
            ClassIDType.Shader => "着色器",
            ClassIDType.ComputeShader => "计算着色器",
            ClassIDType.ShaderVariantCollection => "着色器变体集合",
            ClassIDType.TextAsset => "文本资源",
            ClassIDType.AudioClip => "音频片段",
            ClassIDType.AudioSource => "音频源",
            ClassIDType.AudioListener => "音频监听器",
            ClassIDType.Animation => "动画",
            ClassIDType.AnimationClip => "动画片段",
            ClassIDType.Animator => "动画器",
            ClassIDType.AnimatorController => "动画控制器",
            ClassIDType.RuntimeAnimatorController => "运行时动画控制器",
            ClassIDType.AnimatorOverrideController => "动画覆盖控制器",
            ClassIDType.Avatar => "骨骼映射",
            ClassIDType.Font => "字体",
            ClassIDType.AssetBundle => "资源包",
            ClassIDType.ResourceManager => "资源管理器",
            ClassIDType.IndexObject => "索引对象",
            ClassIDType.MiHoYoBinData => "米哈游二进制数据",
            ClassIDType.MonoBehaviour => "脚本组件",
            ClassIDType.MonoScript => "脚本",
            ClassIDType.MovieTexture => "影片贴图",
            ClassIDType.VideoClip => "视频片段",
            ClassIDType.PlayerSettings => "播放器设置",
            ClassIDType.Sprite => "精灵",
            ClassIDType.SpriteAtlas => "精灵图集",
            ClassIDType.SpriteRenderer => "精灵渲染器",
            ClassIDType.Light => "光源",
            ClassIDType.ParticleSystem => "粒子系统",
            ClassIDType.ParticleSystemRenderer => "粒子系统渲染器",
            ClassIDType.Canvas => "画布",
            ClassIDType.CanvasRenderer => "画布渲染器",
            ClassIDType.CanvasGroup => "画布组",
            ClassIDType.Terrain => "地形",
            ClassIDType.TerrainData => "地形数据",
            ClassIDType.TextMesh => "文本网格",
            ClassIDType.LightmapSettings => "光照贴图设置",
            ClassIDType.RenderSettings => "渲染设置",
            ClassIDType.PreloadData => "预加载数据",
            _ => type.ToString(),
        };

        public static string AssetTypeName(string name) => name == "All" ? "全部"
            : Enum.TryParse<ClassIDType>(name, out var type) ? AssetType(type) : name;

        public static string Column(string name) => name switch
        {
            "Name" => "名称",
            "Container" => "容器路径",
            "Source" => "源文件",
            "PathID" => "路径 ID",
            "Type" => "类型",
            "Hash" or "SHA256Hash" => "SHA256 哈希",
            _ => name,
        };

        public static string GameVersion(GameType type) => type switch
        {
            GameType.GI => "正式版",
            GameType.GI_Pack => "封装版（Pack）",
            GameType.GI_CB1 => "第一次封测（CBT 1）",
            GameType.GI_CB2 => "第二次封测（CBT 2）",
            GameType.GI_CB3 => "第三次封测（CBT 3）",
            GameType.GI_CB3Pre => "第三次封测预备版（CBT 3 Pre）",
            _ => type.ToString(),
        };

        public static string LogLevel(LoggerEvent level) => level switch
        {
            LoggerEvent.None => "关闭",
            LoggerEvent.Verbose => "详细",
            LoggerEvent.Debug => "调试",
            LoggerEvent.Info => "信息",
            LoggerEvent.Warning => "警告",
            LoggerEvent.Error => "错误",
            LoggerEvent.All => "全部",
            _ => level.ToString(),
        };
    }
}

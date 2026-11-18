namespace HarukaStudio.Desktop
{
    internal sealed record AssetIndexVersionItem(string Version, bool IsCached)
    {
        public override string ToString() => Version + (IsCached ? " (Cached)" : "");
    }

    internal static class UiText
    {
        public static string AssetType(ClassIDType type) => type.ToString();

        public static string Column(string name) => name is "Hash" or "SHA256Hash" ? "SHA256 Hash" : name;

        public static string GameVersion(GameType type) => GameManager.GetGame(type)?.DisplayName ?? type.ToString();

        public static string LogLevel(LoggerEvent level) => level.ToString();
    }
}

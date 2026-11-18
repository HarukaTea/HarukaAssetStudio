using System;
using static HarukaStudio.CryptoHelper;

namespace HarukaStudio
{
    public static class GameManager
    {
        private static readonly Game Live = new Mhy(GameType.GI, "Live", GIMhyShiftRow, GIMhyKey, GIMhyMul, GIExpansionKey, GISBox, GIInitVector, GIInitSeed);

        public static Game GetGameByType(GameType gameType) => gameType.IsGI() ? Live : null;
        public static Game GetGame(GameType gameType) => GetGameByType(gameType);
        public static Game GetGame(int index) => GetGame((GameType)index) ?? throw new ArgumentException("Only Genshin Impact Live assets are supported.", nameof(index));
        public static Game GetGame(string name) => name == nameof(GameType.GI) ? Live : null;
        public static int GetGameIndex(Game game) => (int)game.Type;
        public static string[] GetGameNames() => [nameof(GameType.GI)];
        public static string SupportedGames() => "Supported Genshin Impact version: GI (Live)";
    }

    public record Game
    {
        public string Name { get; set; }
        public GameType Type { get; }
        public string DisplayName { get; set; }

        public Game(GameType type, string displayName)
        {
            if (!type.IsGI())
                throw new ArgumentOutOfRangeException(nameof(type), "Only Genshin Impact assets are supported.");
            Name = type.ToString();
            Type = type;
            DisplayName = displayName;
        }

        public sealed override string ToString() => Name;
        public string ToDisplayString() => DisplayName;
    }

    public record Blk : Game
    {
        public byte[] ExpansionKey { get; }
        public byte[] SBox { get; }
        public byte[] InitVector { get; }
        public ulong InitSeed { get; }

        public Blk(GameType type, string displayName, byte[] expansionKey = null, byte[] sBox = null, byte[] initVector = null, ulong initSeed = 0) : base(type, displayName)
        {
            ExpansionKey = expansionKey ?? Array.Empty<byte>();
            SBox = sBox ?? Array.Empty<byte>();
            InitVector = initVector ?? Array.Empty<byte>();
            InitSeed = initSeed;
        }
    }

    public record Mhy : Blk
    {
        public byte[] MhyShiftRow { get; }
        public byte[] MhyKey { get; }
        public byte[] MhyMul { get; }

        public Mhy(GameType type, string displayName, byte[] mhyShiftRow, byte[] mhyKey, byte[] mhyMul, byte[] expansionKey = null, byte[] sBox = null, byte[] initVector = null, ulong initSeed = 0) : base(type, displayName, expansionKey, sBox, initVector, initSeed)
        {
            MhyShiftRow = mhyShiftRow;
            MhyKey = mhyKey;
            MhyMul = mhyMul;
        }
    }

    public enum GameType
    {
        GI = 2,
    }

    public static class GameTypes
    {
        public static bool IsGI(this GameType type) => type == GameType.GI;
    }
}

using System;
using System.Linq;
using static HarukaStudio.CryptoHelper;

namespace HarukaStudio
{
    public static class GameManager
    {
        private static readonly Game[] Games =
        [
            new Mhy(GameType.GI, "Live", GIMhyShiftRow, GIMhyKey, GIMhyMul, GIExpansionKey, GISBox, GIInitVector, GIInitSeed),
            new Game(GameType.Normal, "Unity"),
            new Game(GameType.Planet, "Petit Planet 1.0.0")
        ];

        public static Game GetGameByType(GameType gameType) => Array.Find(Games, game => game.Type == gameType);
        public static Game GetGame(GameType gameType) => GetGameByType(gameType);
        public static Game GetGame(int index) => GetGame((GameType)index) ?? throw new ArgumentOutOfRangeException(nameof(index));
        public static Game GetGame(string name) => Array.Find(Games, game => game.Name == name);
        public static int GetGameIndex(Game game) => (int)game.Type;
        public static string[] GetGameNames() => Games.Select(game => game.Name).ToArray();
        public static string SupportedGames() => "Supported formats: GI (Genshin Impact Live), Normal (standard Unity), Planet (Petit Planet 1.0.0).";
    }

    public record Game
    {
        public string Name { get; set; }
        public GameType Type { get; }
        public string DisplayName { get; set; }

        public Game(GameType type, string displayName)
        {
            if (type is not (GameType.GI or GameType.Normal or GameType.Planet))
                throw new ArgumentOutOfRangeException(nameof(type));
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
        Normal = 0,
        GI = 2,
        Planet = 74, // Serialized ID used by AnimeStudio PR #147.
    }

    public static class GameTypes
    {
        public static bool IsGI(this GameType type) => type == GameType.GI;
    }
}

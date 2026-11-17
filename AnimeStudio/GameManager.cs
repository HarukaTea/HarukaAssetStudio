using System;
using System.Linq;
using System.Collections.Generic;
using static AnimeStudio.CryptoHelper;

namespace AnimeStudio
{
    public static class GameManager
    {
        // Keep the original IDs: GUI settings and AssetMaps persist these values.
        private static readonly Dictionary<int, Game> Games = new()
        {
            [(int)GameType.GI] = new Mhy(GameType.GI, "Live", GIMhyShiftRow, GIMhyKey, GIMhyMul, GIExpansionKey, GISBox, GIInitVector, GIInitSeed),
            [(int)GameType.GI_Pack] = new Mr0k(GameType.GI_Pack, "Pack", PackExpansionKey, blockKey: PackBlockKey),
            [(int)GameType.GI_CB1] = new Mr0k(GameType.GI_CB1, "CBT 1"),
            [(int)GameType.GI_CB2] = new Blk(GameType.GI_CB2, "CBT 2", GI_CBXExpansionKey, initVector: GI_CBXInitVector, initSeed: GI_CBXInitSeed),
            [(int)GameType.GI_CB3] = new Blk(GameType.GI_CB3, "CBT 3", GI_CBXExpansionKey, initVector: GI_CBXInitVector, initSeed: GI_CBXInitSeed),
            [(int)GameType.GI_CB3Pre] = new Mhy(GameType.GI_CB3Pre, "CBT 3 Pre", GI_CBXMhyShiftRow, GI_CBXMhyKey, GI_CBXMhyMul, GI_CBXExpansionKey, GI_CBXSBox, GI_CBXInitVector, GI_CBXInitSeed),
        };

        public static Game GetGameByType(GameType gameType) => Games.GetValueOrDefault((int)gameType);
        public static Game GetGame(GameType gameType) => GetGameByType(gameType);
        public static Game GetGame(int index) => Games.TryGetValue(index, out var game)
            ? game : throw new ArgumentException("不支持此原神资源版本。", nameof(index));
        public static Game GetGame(string name) => Games.Values.FirstOrDefault(x => x.Name == name);
        public static Game GetGameByDisplayName(string displayName) => Games.Values.FirstOrDefault(x => x.DisplayName == displayName);
        public static int GetGameIndex(Game game) => (int)game.Type;
        public static Game[] GetGames() => Games.Values.ToArray();
        public static string[] GetGameNames() => Games.Values.Select(x => x.Name).ToArray();
        public static string SupportedGames() => $"Supported Genshin Impact versions:\n{string.Join("\n", GetGameNames())}";
    }

    public record Game
    {
        public string Name { get; set; }
        public GameType Type { get; }
        public string DisplayName { get; set; }

        public Game(GameType type, string displayName)
        {
            if (!type.IsGIGroup())
                throw new ArgumentOutOfRangeException(nameof(type), "仅支持原神资源。");
            Name = type.ToString();
            Type = type;
            DisplayName = displayName;
        }

        public sealed override string ToString() => Name;
        public string ToDisplayString() => DisplayName;
    }

    public record Mr0k : Game
    {
        public byte[] ExpansionKey { get; }
        public byte[] SBox { get; }
        public byte[] InitVector { get; }
        public byte[] BlockKey { get; }

        public Mr0k(GameType type, string displayName, byte[] expansionKey = null, byte[] sBox = null, byte[] initVector = null, byte[] blockKey = null) : base(type, displayName)
        {
            ExpansionKey = expansionKey ?? Array.Empty<byte>();
            SBox = sBox ?? Array.Empty<byte>();
            InitVector = initVector ?? Array.Empty<byte>();
            BlockKey = blockKey ?? Array.Empty<byte>();
        }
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
        GI_Pack = 3,
        GI_CB1 = 4,
        GI_CB2 = 5,
        GI_CB3 = 6,
        GI_CB3Pre = 7,
    }

    public static class GameTypes
    {
        public static bool IsGI(this GameType type) => type == GameType.GI;
        public static bool IsGIPack(this GameType type) => type == GameType.GI_Pack;
        public static bool IsGICB1(this GameType type) => type == GameType.GI_CB1;
        public static bool IsGICB2(this GameType type) => type == GameType.GI_CB2;
        public static bool IsGICB3(this GameType type) => type == GameType.GI_CB3;
        public static bool IsGICB3Pre(this GameType type) => type == GameType.GI_CB3Pre;
        public static bool IsGIGroup(this GameType type) => type is GameType.GI or GameType.GI_Pack or GameType.GI_CB1 or GameType.GI_CB2 or GameType.GI_CB3 or GameType.GI_CB3Pre;
        public static bool IsGISubGroup(this GameType type) => type is GameType.GI or GameType.GI_CB2 or GameType.GI_CB3 or GameType.GI_CB3Pre;
        public static bool IsBlockFile(this GameType type) => type == GameType.GI_Pack;
    }
}

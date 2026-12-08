using System;

namespace KhaozEngine.Tests.WorldData.TerrainOracle
{
    internal readonly struct BiomeWeights
    {
        internal const int Count = 6;

        readonly float _meadow, _forest, _marsh, _mountains, _desert, _snow;
        internal BiomeWeights(ReadOnlySpan<float> shares, BiomeId dominant)
        {
            _meadow = shares[(int)BiomeId.Meadow];
            _forest = shares[(int)BiomeId.Forest];
            _marsh = shares[(int)BiomeId.Marsh];
            _mountains = shares[(int)BiomeId.Mountains];
            _desert = shares[(int)BiomeId.Desert];
            _snow = shares[(int)BiomeId.Snow];
            Dominant = dominant;
        }
        public BiomeId Dominant { get; }
        public float this[BiomeId biome] => biome switch
        {
            BiomeId.Meadow => _meadow,
            BiomeId.Forest => _forest,
            BiomeId.Marsh => _marsh,
            BiomeId.Mountains => _mountains,
            BiomeId.Desert => _desert,
            BiomeId.Snow => _snow,
            _ => 0f,
        };
        public static BiomeWeights Single(BiomeId biome)
        {
            Span<float> shares = stackalloc float[Count];
            if ((uint)biome < Count) shares[(int)biome] = 1f;
            return new BiomeWeights(shares, biome);
        }
    }
}

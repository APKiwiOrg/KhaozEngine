namespace KhaozEngine.Tests.WorldData.TerrainOracle
{
    internal sealed class TerrainConfig
    {
        public int Seed = 1;
        public float WaterLevel = 0f;
        public float BiomeBlend = 24f;
        public float GentleFrequency = 0.02f;
        public float GentleAmplitude = 1.5f;
        public float DetailFrequency = 0.03f;
        public int DetailOctaves = 4;
        public BiomeBand[]? Biomes;
        public ITerrainFeature[]? Features;
    }
}

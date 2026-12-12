namespace KhaozEngine.Tests.WorldData.TerrainOracle
{
    internal interface ITerrainFeature
    {
        float Apply(float x, float z, float h);
    }
}

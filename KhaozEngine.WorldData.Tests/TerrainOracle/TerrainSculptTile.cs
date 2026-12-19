using System;

namespace KhaozEngine.Tests.WorldData.TerrainOracle;
internal readonly struct TerrainSculptTile
{
    public int TileX { get; }
    public int TileZ { get; }
    public float[] Deltas { get; }
    public TerrainSculptTile(int tileX, int tileZ, float[] deltas)
    {
        ArgumentNullException.ThrowIfNull(deltas);
        int expected = TerrainSculpt.TileSize * TerrainSculpt.TileSize;
        if (deltas.Length != expected)
            throw new ArgumentException($"a sculpt tile needs exactly {expected} deltas, got {deltas.Length}.", nameof(deltas));
        TileX = tileX;
        TileZ = tileZ;
        Deltas = deltas;
    }
}

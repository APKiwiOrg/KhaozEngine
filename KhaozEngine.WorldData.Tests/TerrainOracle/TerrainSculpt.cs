using System;
using System.Collections.Generic;

namespace KhaozEngine.Tests.WorldData.TerrainOracle;
internal sealed class TerrainSculpt
{
    public const int TileSize = 32;

    readonly float _cellSize;
    readonly Dictionary<long, float[]> _tiles;
    public TerrainSculpt(float cellSize, IEnumerable<TerrainSculptTile> tiles)
    {
        if (!(cellSize > 0f) || float.IsInfinity(cellSize))
            throw new ArgumentOutOfRangeException(nameof(cellSize), cellSize, "sculpt cell size must be positive and finite.");
        ArgumentNullException.ThrowIfNull(tiles);
        _cellSize = cellSize;
        _tiles = new Dictionary<long, float[]>();
        foreach (TerrainSculptTile t in tiles)
            _tiles[Key(t.TileX, t.TileZ)] = t.Deltas;
    }

    TerrainSculpt(float cellSize, Dictionary<long, float[]> tiles)
    {
        _cellSize = cellSize;
        _tiles = tiles;
    }
    public TerrainSculpt With(IEnumerable<TerrainSculptTile>? add, IEnumerable<(int TileX, int TileZ)>? remove)
    {
        var tiles = new Dictionary<long, float[]>(_tiles);
        if (remove is not null)
            foreach ((int tileX, int tileZ) in remove) tiles.Remove(Key(tileX, tileZ));
        if (add is not null)
            foreach (TerrainSculptTile t in add) tiles[Key(t.TileX, t.TileZ)] = t.Deltas;
        return new TerrainSculpt(_cellSize, tiles);
    }
    public float CellSize => _cellSize;
    public bool IsEmpty => _tiles.Count == 0;
    public int TileCount => _tiles.Count;
    public float SampleDelta(float x, float z)
    {
        if (_tiles.Count == 0) return 0f;
        float gx = x / _cellSize, gz = z / _cellSize;
        int i0 = (int)MathF.Floor(gx), j0 = (int)MathF.Floor(gz);
        float fx = gx - i0, fz = gz - j0;
        int tileX = FloorDivTile(i0), tileZ = FloorDivTile(j0);
        int localX = i0 - tileX * TileSize, localZ = j0 - tileZ * TileSize;
        float d00, d10, d01, d11;
        if ((uint)localX < TileSize - 1 && (uint)localZ < TileSize - 1)
        {
            if (_tiles.TryGetValue(Key(tileX, tileZ), out float[]? deltas))
            {
                int index = localZ * TileSize + localX;
                d00 = deltas[index];
                d10 = deltas[index + 1];
                d01 = deltas[index + TileSize];
                d11 = deltas[index + TileSize + 1];
            }
            else d00 = d10 = d01 = d11 = 0f;
        }
        else
        {
            d00 = CellDelta(i0, j0);
            d10 = CellDelta(i0 + 1, j0);
            d01 = CellDelta(i0, j0 + 1);
            d11 = CellDelta(i0 + 1, j0 + 1);
        }
        float top = d00 + (d10 - d00) * fx;
        float bottom = d01 + (d11 - d01) * fx;
        return top + (bottom - top) * fz;
    }

    float CellDelta(int cellX, int cellZ)
    {
        int tileX = FloorDivTile(cellX), tileZ = FloorDivTile(cellZ);
        if (!_tiles.TryGetValue(Key(tileX, tileZ), out float[]? deltas)) return 0f;
        int localX = cellX - tileX * TileSize, localZ = cellZ - tileZ * TileSize;
        return deltas[localZ * TileSize + localX];
    }
    static int FloorDivTile(int cell) => cell >= 0 ? cell / TileSize : (cell - (TileSize - 1)) / TileSize;

    static long Key(int tileX, int tileZ) => ((long)tileX << 32) | (uint)tileZ;
}

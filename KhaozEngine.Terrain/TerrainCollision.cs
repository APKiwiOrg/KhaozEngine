using System;
using System.Numerics;
using KhaozEngine.Native;
using static KhaozEngine.Native.Interop.khaoz_terrain_ground_channels;

namespace KhaozEngine.Terrain;

/// <summary>Terrain height, normals and slope walkability for ground-following simulation.</summary>
public sealed class TerrainCollision
{
    private readonly TerrainField _field;

    public TerrainCollision(TerrainField field) => _field = field ?? throw new ArgumentNullException(nameof(field));

    /// <summary>Ground height at the world point.</summary>
    public float GroundHeight(float x, float z)
    {
        using var read = _field.View.Read();
        return read.RequiresManaged
            ? TerrainManagedExtensions.SampleHeight(in read, read.Sculpt, x, z)
            : read.Ground(x, z, 0, KHAOZ_TERRAIN_GROUND_HEIGHT).height;
    }

    /// <summary>Surface normal at the world point.</summary>
    public Vector3 GroundNormal(float x, float z)
    {
        using var read = _field.View.Read();
        return read.RequiresManaged
            ? TerrainManagedExtensions.SampleNormal(_field.View, in read, x, z)
            : TerrainNativeView.ToManaged(read.Ground(x, z, 0, KHAOZ_TERRAIN_GROUND_NORMAL).normal);
    }

    /// <summary>Tests the surface slope against an inclusive cutoff in radians.</summary>
    public bool IsWalkable(float x, float z, float maxSlopeRadians)
    {
        using var read = _field.View.Read();
        if (read.RequiresManaged)
        {
            float ny = Math.Clamp(TerrainManagedExtensions.SampleNormal(_field.View, in read, x, z).Y, 0f, 1f);
            return PortableMath.Acos(ny) <= maxSlopeRadians;
        }
        return read.Ground(x, z, maxSlopeRadians, KHAOZ_TERRAIN_GROUND_WALKABLE).walkable != 0;
    }
}

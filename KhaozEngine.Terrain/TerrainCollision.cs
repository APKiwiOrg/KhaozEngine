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
        using var document = _field.View.Handle.Borrow();
        return _field.View.Prepare(document.Token, out TerrainSculpt? sculpt)
            ? _field.SampleExtensionHeight(sculpt, x, z)
            : TerrainNativeView.Ground(document.Token, x, z, 0, KHAOZ_TERRAIN_GROUND_HEIGHT).height;
    }

    /// <summary>Surface normal at the world point.</summary>
    public Vector3 GroundNormal(float x, float z)
    {
        using var document = _field.View.Handle.Borrow();
        return _field.View.Prepare(document.Token, out TerrainSculpt? sculpt)
            ? _field.SampleExtensionNormal(sculpt, x, z)
            : TerrainNativeView.ToManaged(TerrainNativeView.Ground(document.Token, x, z, 0, KHAOZ_TERRAIN_GROUND_NORMAL).normal);
    }

    /// <summary>Tests the surface slope against an inclusive cutoff in radians.</summary>
    public bool IsWalkable(float x, float z, float maxSlopeRadians)
    {
        using var document = _field.View.Handle.Borrow();
        if (_field.View.Prepare(document.Token, out TerrainSculpt? sculpt))
        {
            float ny = Math.Clamp(_field.SampleExtensionNormal(sculpt, x, z).Y, 0f, 1f);
            return PortableMath.Acos(ny) <= maxSlopeRadians;
        }
        return TerrainNativeView.Ground(document.Token, x, z, maxSlopeRadians, KHAOZ_TERRAIN_GROUND_WALKABLE).walkable != 0;
    }
}

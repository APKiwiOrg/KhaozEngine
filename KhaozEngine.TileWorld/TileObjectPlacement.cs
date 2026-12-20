using System;
using System.Numerics;
using KhaozEngine.Native;

namespace KhaozEngine.TileWorld;

/// <summary>Shares tile object anchors and yaw across rendering, model picking and walk-surface queries.</summary>
public static class TileObjectPlacement
{
    /// <summary>Degrees of yaw one quarter turn of <see cref="TileObject.Rotation"/> adds.</summary>
    public const float DegreesPerRotation = 90f;

    /// <summary>The yaw in radians for an instance rotation, NEGATIVE per quarter turn. That sign is what makes
    /// <c>Matrix4x4.CreateRotationY</c> turn clockwise seen from above with north up: north is -z in world space
    /// (<see cref="TileWorldSpace"/>), and a row-vector rotation by t sends the west point (-0.5, 0, 0) to
    /// (-0.5 cos t, 0, +0.5 sin t), which only reaches the north point (0, 0, -0.5) at t of -90 degrees. Under
    /// rotation 1 a mesh point on the WEST side of the tile centre therefore lands on the NORTH side, which is
    /// the tile-world convention (0 west, 1 north, 2 east, 3 south). The archetype's yaw offset is folded in
    /// under the same sign, for a mesh authored off-axis.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="archetype"/> is null.</exception>
    public static float YawRadians(TileObjectArchetype archetype, int rotation)
    {
        ArgumentNullException.ThrowIfNull(archetype);
        return -(rotation * DegreesPerRotation + archetype.YawOffsetDegrees) * (MathF.PI / 180f);
    }

    /// <summary>Where an instance's mesh origin sits in world metres: the centre of the footprint it covers after
    /// rotation, at the document's ground height for that spot. A mesh is therefore authored centred on its own
    /// footprint, with its base at y 0.</summary>
    /// <exception cref="ArgumentNullException">Any argument is null.</exception>
    public static Vector3 AnchorPosition(TileWorldDocument doc, TileObjectArchetype archetype, TileObject o)
    {
        ArgumentNullException.ThrowIfNull(doc);
        ArgumentNullException.ThrowIfNull(archetype);
        ArgumentNullException.ThrowIfNull(o);

        AnchorPlanar(doc.TileSize, archetype, o, out float cx, out float cz);
        return new Vector3(cx, doc.HeightAt(cx, cz, o.Plane), cz);
    }

    /// <summary>Rotates by <see cref="YawRadians"/> and translates to <see cref="AnchorPosition"/> at unit scale.</summary>
    public static Matrix4x4 LocalToWorld(TileWorldDocument doc, TileObjectArchetype archetype, TileObject o) =>
        RotationY(YawRadians(archetype, (o ?? throw new ArgumentNullException(nameof(o))).Rotation))
        * Matrix4x4.CreateTranslation(AnchorPosition(doc, archetype, o));

    private static Matrix4x4 RotationY(float yawRadians)
    {
        float sin = PortableMath.Sin(yawRadians);
        float cos = PortableMath.Cos(yawRadians);
        return new Matrix4x4(
            cos, 0f, -sin, 0f,
            0f,  1f, 0f,   0f,
            sin, 0f, cos,  0f,
            0f,  0f, 0f,   1f);
    }

    // The planar half of AnchorPosition, with no height read. A caller that culls by position first (the walk
    // surface query) pays the four-corner lattice sample only for the objects that survive the cull.
    internal static void AnchorPlanar(float tileSize, TileObjectArchetype archetype, TileObject o,
                                      out float worldX, out float worldZ)
    {
        (int sizeX, int sizeZ) = TileFootprint.Rotated(archetype, o.Rotation);
        worldX = TileWorldSpace.WorldX(o.X + sizeX / 2f, tileSize);
        worldZ = TileWorldSpace.WorldZ(o.Z + sizeZ / 2f, tileSize);
    }

    // Exact quarter-turn axes keep points on an inclusive deck edge when the radian approximation would move them.
    internal static void PlanarBasis(TileObjectArchetype archetype, int rotation, out float cos, out float sin) =>
        PlanarBasis(rotation * (double)DegreesPerRotation + archetype.YawOffsetDegrees, YawRadians(archetype, rotation),
            out cos, out sin);

    // The same basis for any whole turn in degrees, which decides the exact quarter-turn case, with the yaw in radians
    // the trigonometry takes otherwise. A collision box turns by the instance rotation, the archetype's yaw offset and
    // its own yaw together, so it shares this one rule with the object it belongs to.
    internal static void PlanarBasis(double turnDegrees, float yawRadians, out float cos, out float sin)
    {
        double quarters = turnDegrees / DegreesPerRotation;
        if (quarters == Math.Floor(quarters) && Math.Abs(quarters) < 1e15)
        {
            // The yaw is minus the turn, so quarter k is an angle of -k * 90 degrees.
            switch ((int)(((long)quarters % 4 + 4) % 4))
            {
                case 0: cos = 1f; sin = 0f; return;
                case 1: cos = 0f; sin = -1f; return;
                case 2: cos = -1f; sin = 0f; return;
                default: cos = 0f; sin = 1f; return;
            }
        }
        cos = PortableMath.Cos(yawRadians);
        sin = PortableMath.Sin(yawRadians);
    }

    internal static Quaternion YawOrientation(float yawRadians)
    {
        float halfYaw = yawRadians * 0.5f;
        float sin = PortableMath.Sin(halfYaw);
        float cos = PortableMath.Cos(halfYaw);
        // Multiplying the unused axis components preserves the signed zeros of CreateFromAxisAngle.
        return new Quaternion(Vector3.UnitY * sin, cos);
    }
}

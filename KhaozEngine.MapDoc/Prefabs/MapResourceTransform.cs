using System;
using System.Numerics;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Primitives;

namespace KhaozEngine.MapDoc.Prefabs;

/// <summary>One semantic point freeze after binary64 pose composition with correctly rounded yaw.</summary>
public sealed record MapResourceTransform(MapEffectiveTransform Transform)
{
    internal const long Quantum = 1048576;
    internal const double MaxCoordinateMetres = 1_000_000;
    public MapExactPoint Point(MapExactPoint local)
    {
        var xz = Xz(new(local.X, local.Z));
        return new(xz.X, Height(local.Y), xz.Z);
    }
    internal MapExactXz Xz(MapExactXz local)
    {
        MapEffectiveTransform.Valid(Transform);
        var (s, c) = MapYawMath.SinCos(Transform.YawRadians);
        double x = local.X.ToDouble() * Transform.Scale, z = local.Z.ToDouble() * Transform.Scale;
        return new(Freeze(Transform.X + c * x + s * z), Freeze(Transform.Z - s * x + c * z));
    }

    public MapExactValue Height(MapExactValue local)
    {
        MapEffectiveTransform.Valid(Transform);
        return MapExactValue.FromSingle(Freeze(Transform.Y + local.ToDouble() * Transform.Scale).ToSingle());
    }

    /// <summary>The binary32 water placement used by the bounded placement API.</summary>
    internal MapExactXz ReleasedWaterXz(MapExactXz local)
    {
        var (s, c) = MapYawMath.SinCos((float)Transform.YawRadians * 0.5f);
        float x = local.X.ToSingle() * (float)Transform.Scale;
        float z = local.Z.ToSingle() * (float)Transform.Scale;

        // Preserve the two quaternion products in the released rotation, with each product rounded separately.
        float firstX = x * c + z * s;
        float firstZ = z * c - x * s;
        float rotatedX = c * firstX + s * firstZ;
        float rotatedZ = c * firstZ - s * firstX;
        float worldX = rotatedX + (float)Transform.X;
        float worldZ = rotatedZ + (float)Transform.Z;
        if (!float.IsFinite(worldX) || !float.IsFinite(worldZ)) throw new MapExactOverflowException();
        return new(MapExactValue.FromSingle(worldX), MapExactValue.FromSingle(worldZ));
    }
    internal float ReleasedWaterHeight(float local) => (float)Transform.Y + (float)Transform.Scale * local;

    internal static MapExactValue Freeze(double value)
    {
        if (!double.IsFinite(value) || Math.Abs(value) > MaxCoordinateMetres)
            throw new MapDocumentException(!double.IsFinite(value) ? MapDocumentRefusal.ValueNonfinite : MapDocumentRefusal.ValueOutsideRange,
                "Effective coordinate is not representable within the installed metre limit.")
            {
                Operation = nameof(Freeze),
                ActualNumber = value,
                MinimumNumber = double.IsFinite(value) ? -MaxCoordinateMetres : null,
                MaximumNumber = double.IsFinite(value) ? MaxCoordinateMetres : null,
            };
        try { return new(checked((long)Math.Round(value * Quantum, MidpointRounding.ToEven)), Quantum); }
        catch (OverflowException) { throw new MapExactOverflowException(); }
    }

    internal static void RequireWithinWorld(string owner, double x, double y, double z)
    {
        if (Math.Abs(x) > MaxCoordinateMetres || Math.Abs(y) > MaxCoordinateMetres || Math.Abs(z) > MaxCoordinateMetres)
            throw new MapDocumentException(MapDocumentRefusal.PrefabWorldCoordinateLimitExceeded, FormattableString.Invariant(
                $"Static '{owner}' at ({x}, {y}, {z}) lies beyond {MaxCoordinateMetres:N0} m from the world origin on an axis."))
            { OwnerId = owner, PositionX = x, PositionY = y, PositionZ = z, Limit = (long)MaxCoordinateMetres };
    }

    public Vector3 ToFrame(MapExactPoint world, WorldFrame frame)
    {
        float x = world.X.Subtract(new((long)frame.X * (long)WorldFrame.Grid, 1)).ToSingle();
        float z = world.Z.Subtract(new((long)frame.Z * (long)WorldFrame.Grid, 1)).ToSingle();
        float y = world.Y.ToSingle();
        if (!float.IsFinite(y) || (double)x * x + (double)z * z > (double)WorldFrame.MaxLocalRadius * WorldFrame.MaxLocalRadius)
            throw new MapDocumentException(!float.IsFinite(y) ? MapDocumentRefusal.ValueNonfinite : MapDocumentRefusal.FrameRadiusExceeded,
                "Effective coordinate exceeds frame radius.")
            {
                Operation = nameof(ToFrame),
                PositionX = x,
                PositionY = y,
                PositionZ = z,
                FieldPath = !float.IsFinite(y) ? "$.position.y" : null,
                ActualNumber = !float.IsFinite(y) ? y : null,
                Limit = float.IsFinite(y) ? (long)WorldFrame.MaxLocalRadius : null,
            };
        return new(x, y, z);
    }

    public Vector3 Normal(Vector3 local)
    {
        MapEffectiveTransform.Valid(Transform);
        var (s, c) = MapYawMath.SinCos(Transform.YawRadians);
        return Vector3.Normalize(new((float)(c * local.X + s * local.Z), local.Y, (float)(-s * local.X + c * local.Z)));
    }
}

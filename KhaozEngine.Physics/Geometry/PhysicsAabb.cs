using System.Numerics;

namespace KhaozEngine.Physics.Geometry;

/// <summary>The lower and upper corners of an axis-aligned physics query volume.</summary>
internal readonly record struct PhysicsAabb(Vector3 Lower, Vector3 Upper)
{
    internal static PhysicsAabb AllFinite => new(new(-float.MaxValue), new(float.MaxValue));

    internal bool IsUnbounded => Lower == AllFinite.Lower && Upper == AllFinite.Upper;

    internal bool IsValid => Finite(Lower) && Finite(Upper) &&
        Lower.X <= Upper.X && Lower.Y <= Upper.Y && Lower.Z <= Upper.Z;

    internal bool Intersects(in PhysicsAabb other) =>
        Lower.X <= other.Upper.X && Upper.X >= other.Lower.X &&
        Lower.Y <= other.Upper.Y && Upper.Y >= other.Lower.Y &&
        Lower.Z <= other.Upper.Z && Upper.Z >= other.Lower.Z;

    internal static bool Finite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
}

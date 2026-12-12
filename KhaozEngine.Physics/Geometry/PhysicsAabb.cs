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

    internal PhysicsAabb ExpandOutward(float amount) => amount == 0 ? this : new(
        new(-ExpandUpper(-Lower.X, amount), -ExpandUpper(-Lower.Y, amount), -ExpandUpper(-Lower.Z, amount)),
        new(ExpandUpper(Upper.X, amount), ExpandUpper(Upper.Y, amount), ExpandUpper(Upper.Z, amount)));

    internal static PhysicsAabb Around(Vector3 centre, Vector3 halfExtents) => new(
        new(-ExpandUpper(-centre.X, halfExtents.X), -ExpandUpper(-centre.Y, halfExtents.Y),
            -ExpandUpper(-centre.Z, halfExtents.Z)),
        new(ExpandUpper(centre.X, halfExtents.X), ExpandUpper(centre.Y, halfExtents.Y),
            ExpandUpper(centre.Z, halfExtents.Z)));

    private static float ExpandUpper(float coordinate, float amount)
    {
        double sum = (double)coordinate + amount;
        if (sum >= float.MaxValue) return float.MaxValue;
        float rounded = (float)sum;
        if (rounded != sum) return rounded < sum ? FloatUlp.Up(rounded) : rounded;

        // Recover a positive residual when the double sum falls exactly on a float boundary.
        ExactExpansion.TwoSum(coordinate, amount, out _, out double residual);
        return residual > 0 ? FloatUlp.Up(rounded) : rounded;
    }

    internal static bool Finite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
}

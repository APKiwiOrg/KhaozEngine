using System.Numerics;

namespace KhaozEngine.Native;

/// <summary>The one turn about +Y that places a prop, with the same bits on every system.</summary>
internal static class PortableTurn
{
    // A prop that is not turned stays placeable when the native library is missing or outdated.
    internal static (float Sin, float Cos) SinCos(float yawRadians) =>
        yawRadians == 0f ? (yawRadians, 1f) : (PortableMath.Sin(yawRadians), PortableMath.Cos(yawRadians));

    /// <summary>The turn in the layout and direction of <see cref="Matrix4x4.CreateRotationY(float)"/>.</summary>
    internal static Matrix4x4 Matrix(float yawRadians)
    {
        (float sin, float cos) = SinCos(yawRadians);
        return new Matrix4x4(
            cos, 0f, -sin, 0f,
            0f,  1f, 0f,   0f,
            sin, 0f, cos,  0f,
            0f,  0f, 0f,   1f);
    }

    /// <summary>The same turn as an orientation, for a collider.</summary>
    internal static Quaternion Orientation(float yawRadians)
    {
        (float sin, float cos) = SinCos(yawRadians * 0.5f);
        // Multiplying the unused axis components preserves the signed zeros of CreateFromAxisAngle.
        return new Quaternion(Vector3.UnitY * sin, cos);
    }
}

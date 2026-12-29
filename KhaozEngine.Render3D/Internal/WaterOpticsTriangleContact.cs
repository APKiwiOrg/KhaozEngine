
using System.Numerics;

namespace KhaozEngine.Render3D.Internal;

/// <summary>Exact edge tests that can rule out a jump without clipping both triangles.</summary>
internal static class WaterOpticsTriangleContact
{
    internal static bool HasNoJump(WaterOpticsExactTriangle a, WaterOpticsExactTriangle b)
    {
        WaterOpticsTriangle first = a.Source, second = b.Source;
        int firstInward = a.Determinant.Sign, secondInward = b.Determinant.Sign;
        return CutsOff(first.A, first.B, firstInward, second) || CutsOff(first.B, first.C, firstInward, second)
            || CutsOff(first.C, first.A, firstInward, second) || CutsOff(second.A, second.B, secondInward, first)
            || CutsOff(second.B, second.C, secondInward, first) || CutsOff(second.C, second.A, secondInward, first);
    }

    private static bool CutsOff(Vector3 a, Vector3 b, int inward, WaterOpticsTriangle other) =>
        OutsideOrShared(a, b, inward, other.A)
        && OutsideOrShared(a, b, inward, other.B)
        && OutsideOrShared(a, b, inward, other.C);

    private static bool OutsideOrShared(Vector3 a, Vector3 b, int inward, Vector3 p)
    {
        // The other triangle's face on this line is the convex hull of its vertices on the line.
        // The two affine heights agree on that hull if each such vertex is a shared endpoint.
        if (p == a || p == b) return true;
        return WaterOpticsTriangleMath.Orient(a.X, a.Z, b.X, b.Z, p.X, p.Z) * inward < 0;
    }
}

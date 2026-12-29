
using P = KhaozEngine.Render3D.Internal.WaterOpticsExactPoint;
using R = KhaozEngine.Render3D.Internal.WaterOpticsExact;
using Edge = KhaozEngine.Render3D.Internal.WaterOpticsTriangleClipper.Edge;

namespace KhaozEngine.Render3D.Internal;

/// <summary>Exact edge tests that can rule out a jump without clipping both triangles.</summary>
internal static class WaterOpticsTriangleContact
{
    internal static bool HasNoJump(WaterOpticsExactTriangle a, WaterOpticsExactTriangle b) =>
        CutsOff(a, b) || CutsOff(b, a);

    private static bool CutsOff(WaterOpticsExactTriangle triangle, WaterOpticsExactTriangle other) =>
        CutsOff(triangle.AB, triangle.A, triangle.B, triangle.DepthA, triangle.DepthB, other)
        || CutsOff(triangle.BC, triangle.B, triangle.C, triangle.DepthB, triangle.DepthC, other)
        || CutsOff(triangle.CA, triangle.C, triangle.A, triangle.DepthC, triangle.DepthA, other);

    private static bool CutsOff(in Edge edge, in P start, in P end, in R startDepth, in R endDepth,
        WaterOpticsExactTriangle other) =>
        OutsideOrShared(edge, start, end, startDepth, endDepth, other.A, other.DepthA)
        && OutsideOrShared(edge, start, end, startDepth, endDepth, other.B, other.DepthB)
        && OutsideOrShared(edge, start, end, startDepth, endDepth, other.C, other.DepthC);

    private static bool OutsideOrShared(in Edge edge, in P start, in P end, in R startDepth, in R endDepth,
        in P point, in R depth)
    {
        int side = edge.Evaluate(point).Sign;
        if (side != 0) return side < 0;
        // Affine heights agree on the hull of the vertices on this line if all are shared endpoints at equal depths.
        return (point == start && depth.Equals(startDepth)) || (point == end && depth.Equals(endDepth));
    }
}

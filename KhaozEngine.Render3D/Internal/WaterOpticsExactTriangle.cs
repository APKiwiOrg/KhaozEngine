using System;
using System.Numerics;

namespace KhaozEngine.Render3D.Internal;

internal readonly record struct WaterOpticsExactPoint(WaterOpticsExact X, WaterOpticsExact Z)
{
    internal static WaterOpticsExactPoint From(Vector3 vertex) => new(WaterOpticsExact.From(vertex.X), WaterOpticsExact.From(vertex.Z));
    internal static WaterOpticsExact Cross(WaterOpticsExactPoint a, WaterOpticsExactPoint b, WaterOpticsExactPoint c) =>
        (b.X - a.X) * (c.Z - a.Z) - (b.Z - a.Z) * (c.X - a.X);
}

/// <summary>Temporary exact geometry and height plane used by both coverage and error certification.</summary>
internal sealed class WaterOpticsExactTriangle
{
    internal readonly WaterOpticsTriangle Source;
    internal readonly WaterOpticsExactPoint A, B, C;
    internal readonly WaterOpticsExact DepthA, DepthB, DepthC;
    internal readonly WaterOpticsExact Determinant, SlopeX, SlopeZ, Intercept;
    internal readonly WaterOpticsTriangleClipper.Edge AB, BC, CA;

    internal WaterOpticsExactTriangle(WaterOpticsTriangle triangle)
    {
        Source = triangle;
        A = WaterOpticsExactPoint.From(triangle.A);
        B = WaterOpticsExactPoint.From(triangle.B);
        C = WaterOpticsExactPoint.From(triangle.C);
        Determinant = WaterOpticsExactPoint.Cross(A, B, C);
        if (Determinant.Sign == 0) throw new ArgumentException("Projected triangles must have nonzero area.", nameof(triangle));
        int inward = Determinant.Sign;
        AB = WaterOpticsTriangleClipper.Edge.Through(A, B, inward);
        BC = WaterOpticsTriangleClipper.Edge.Through(B, C, inward);
        CA = WaterOpticsTriangleClipper.Edge.Through(C, A, inward);
        DepthA = WaterOpticsExact.From(triangle.A.Y);
        DepthB = WaterOpticsExact.From(triangle.B.Y);
        DepthC = WaterOpticsExact.From(triangle.C.Y);
        WaterOpticsExact db = DepthB - DepthA, dc = DepthC - DepthA;
        SlopeX = (db * (C.Z - A.Z) - dc * (B.Z - A.Z)) / Determinant;
        SlopeZ = ((B.X - A.X) * dc - (C.X - A.X) * db) / Determinant;
        Intercept = DepthA - SlopeX * A.X - SlopeZ * A.Z;
    }

    internal WaterOpticsExact Height(WaterOpticsExactPoint p) => SlopeX * p.X + SlopeZ * p.Z + Intercept;
    internal bool SamePlane(WaterOpticsExactTriangle other) =>
        SlopeX.Equals(other.SlopeX) && SlopeZ.Equals(other.SlopeZ) && Intercept.Equals(other.Intercept);
}

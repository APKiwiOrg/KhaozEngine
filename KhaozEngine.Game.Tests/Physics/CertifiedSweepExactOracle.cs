using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Physics;
using Xunit;
using static KhaozEngine.Tests.Physics.InstalledPoseOracle;

namespace KhaozEngine.Tests.Physics;

// Independent configuration-space oracle. The moving axis is absorbed into a finite convex hull.
// Hull facets are discovered by exhaustive rational sidedness, rather than the production regimes.
// All allocation and exact rational root isolation belong outside allocation measurement windows.
internal static partial class CertifiedSweepExactOracle
{
    internal static bool WithinArrivalBall(Vector3 actual, Vector3 target, float radius)
    {
        if (!float.IsFinite(radius) || radius < 0 ||
            !float.IsFinite(actual.X) || !float.IsFinite(actual.Y) || !float.IsFinite(actual.Z) ||
            !float.IsFinite(target.X) || !float.IsFinite(target.Y) || !float.IsFinite(target.Z)) return false;
        V difference = V.From(actual) - V.From(target);
        return difference.LengthSquared <= R.From(radius).Square();
    }

    // Independent rational predicates for point probes. The entry fixtures use a signed
    // permutation and a path whose midpoint is inside the solid. Convexity then makes
    // bisection on the initial half-path an independent first-event oracle.
    internal static (double Lower, double Upper) CurvedEntry(PhysicsShape leaf, Pose pose, Vector3 centre,
        float radius, Vector3 delta) => leaf switch
    {
        SphereShape sphere => CurvedEntry(pose, R.From(sphere.Radius), R.Zero, false, centre, radius, delta),
        CapsuleShape capsule => CurvedEntry(pose, R.From(capsule.Radius), R.From(capsule.Length / 2), false, centre, radius, delta),
        CylinderShape cylinder => CurvedEntry(pose, R.From(cylinder.Radius), R.From(cylinder.Length / 2), true, centre, radius, delta),
        _ => throw new ArgumentException("Expected a curved leaf.", nameof(leaf)),
    };

    static (double Lower, double Upper) CurvedEntry(Pose pose, R leafRadius, R half, bool cylinder,
        Vector3 centre, float radius, Vector3 delta)
    {
        M map = Real(pose.Orientation);
        Assert.Equal(R.One, V.Dot(map.X, map.X));
        Assert.Equal(R.One, V.Dot(map.Y, map.Y));
        Assert.Equal(R.One, V.Dot(map.Z, map.Z));
        Assert.Equal(R.Zero, V.Dot(map.X, map.Y));
        Assert.Equal(R.Zero, V.Dot(map.X, map.Z));
        Assert.Equal(R.Zero, V.Dot(map.Y, map.Z));
        V start = map.Transpose.Apply(V.From(centre) - V.From(pose.Position));
        V motion = map.Transpose.Apply(V.From(delta));
        bool Contact(R t)
        {
            V p = start + motion * t;
            R axial = Abs(p.Y) > half ? Abs(p.Y) - half : R.Zero;
            R radial = p.X.Square() + p.Z.Square(), r = R.From(radius);
            if (!cylinder) return radial + axial.Square() <= (r + leafRadius).Square();
            if (radial <= leafRadius.Square()) return axial.Square() <= r.Square();
            R difference = radial + leafRadius.Square() + axial.Square() - r.Square();
            return difference <= R.Zero || difference.Square() <= new R(4, 1) * leafRadius.Square() * radial;
        }
        R lo = R.Zero, hi = new(1, 2);
        Assert.False(Contact(lo));
        Assert.True(Contact(hi));
        for (int depth = 0; depth < 52; depth++)
        {
            R middle = (lo + hi) / new R(2, 1);
            if (Contact(middle)) hi = middle;
            else lo = middle;
        }
        I length = Root(V.From(delta).LengthSquared);
        return (Down(lo * length.Lower), Up(hi * length.Upper));
    }

    internal static (double Lower, double Upper) BoxEntry(Vector3 halfExtents, Pose pose,
        Vector3 centre, float radius, float halfCylinderLength, Vector3 delta)
    {
        var local = new V[8];
        for (int i = 0; i < local.Length; i++)
            local[i] = V.From(new Vector3((i & 1) == 0 ? -halfExtents.X : halfExtents.X,
                (i & 2) == 0 ? -halfExtents.Y : halfExtents.Y, (i & 4) == 0 ? -halfExtents.Z : halfExtents.Z));
        return PolyhedralEntry(local, pose, centre, radius, halfCylinderLength, delta);
    }

    internal static (double Lower, double Upper) HullEntry(ConvexHullShape hull, Pose pose,
        Vector3 centre, float radius, float halfCylinderLength, Vector3 delta) =>
        PolyhedralEntry(Array.ConvertAll(hull.Points, V.From), pose, centre, radius, halfCylinderLength, delta);

    internal static (double Lower, double Upper) TriangleEntry(Vector3 a, Vector3 b, Vector3 c, Pose pose,
        Vector3 centre, float radius, float halfCylinderLength, Vector3 delta) =>
        PolyhedralEntry([V.From(a), V.From(b), V.From(c)], pose, centre, radius, halfCylinderLength, delta);

    static (double Lower, double Upper) PolyhedralEntry(IReadOnlyCollection<V> points, Pose pose, Vector3 centre,
        float radius, float halfCylinderLength, Vector3 delta)
    {
        (double Lower, double Upper) Evaluate(M map)
        {
            var vertices = new V[points.Count * 2];
            int i = 0;
            foreach (V point in points)
            {
                V worldPoint = map.Apply(point) + V.From(pose.Position);
                V shift = V.UnitY * R.From(halfCylinderLength);
                vertices[i++] = worldPoint - shift;
                vertices[i++] = worldPoint + shift;
            }
            return Entry(vertices, centre, radius, delta);
        }
        var exact = Evaluate(Real(pose.Orientation));
        var represented = Evaluate(Represented(pose.Orientation));
        return (Math.Min(exact.Lower, represented.Lower), Math.Max(exact.Upper, represented.Upper));
    }

    static (double Lower, double Upper) Entry(V[] vertices, Vector3 centre, float radius, Vector3 delta)
    {
        V start = V.From(centre), motion = V.From(delta);
        R radiusSquared = R.From(radius).Square();
        R? bestLower = null, bestUpper = null;
        var planes = new List<(V Normal, V Anchor)>();
        bool fullDimensional = false;
        for (int i = 0; i < vertices.Length; i++)
            for (int j = i + 1; j < vertices.Length; j++)
                for (int k = j + 1; k < vertices.Length; k++)
                {
                    V a = vertices[i], u = vertices[j] - a, v = vertices[k] - a;
                    V normal = V.Cross(u, v);
                    if (normal.LengthSquared == R.Zero) continue;
                    bool positive = false, negative = false;
                    foreach (V point in vertices)
                    {
                        R side = V.Dot(point - a, normal);
                        positive |= side > R.Zero;
                        negative |= side < R.Zero;
                    }
                    fullDimensional |= positive || negative;
                    if (positive && negative) continue;
                    planes.Add((positive ? normal * new R(-1, 1) : normal, a));
                    R uu = u.LengthSquared, uv = V.Dot(u, v), vv = v.LengthSquared;
                    R denominator = uu * vv - uv.Square();
                    V w = start - a;
                    R x0 = V.Dot(w, u) * vv - V.Dot(w, v) * uv;
                    R x1 = V.Dot(motion, u) * vv - V.Dot(motion, v) * uv;
                    R y0 = V.Dot(w, v) * uu - V.Dot(w, u) * uv;
                    R y1 = V.Dot(motion, v) * uu - V.Dot(motion, u) * uv;
                    R n0 = V.Dot(w, normal), n1 = V.Dot(motion, normal);
                    Offer(n1.Square(), new R(2, 1) * n0 * n1,
                        n0.Square() - radiusSquared * normal.LengthSquared,
                        [(x0, x1), (y0, y1), (denominator - x0 - y0, -x1 - y1)]);
                }
        // Every chord lies in the solid. Extra interior chords cannot create a false event.
        for (int i = 0; i < vertices.Length; i++)
        {
            V w = start - vertices[i];
            Offer(motion.LengthSquared, new R(2, 1) * V.Dot(w, motion), w.LengthSquared - radiusSquared, []);
            for (int j = i + 1; j < vertices.Length; j++)
            {
                V edge = vertices[j] - vertices[i];
                R denominator = edge.LengthSquared;
                if (denominator == R.Zero) continue;
                R p0 = V.Dot(w, edge), p1 = V.Dot(motion, edge);
                V r0 = w * denominator - edge * p0, r1 = motion * denominator - edge * p1;
                Offer(r1.LengthSquared, new R(2, 1) * V.Dot(r0, r1),
                    r0.LengthSquared - radiusSquared * denominator.Square(),
                    [(p0, p1), (denominator - p0, -p1)]);
            }
        }
        bool inside = fullDimensional;
        foreach (var plane in planes)
            inside &= V.Dot(start - plane.Anchor, plane.Normal) <= R.Zero;
        if (inside) bestLower = bestUpper = R.Zero;
        Assert.NotNull(bestLower);
        Assert.NotNull(bestUpper);
        I norm = Root(motion.LengthSquared);
        return (Down(bestLower.Value * norm.Lower), Up(bestUpper.Value * norm.Upper));

        void Offer(R a, R b, R c, (R Constant, R Slope)[] constraints)
        {
            R lo = R.Zero, hi = R.One;
            foreach (var condition in constraints)
            {
                if (condition.Slope == R.Zero)
                {
                    if (condition.Constant < R.Zero) return;
                    continue;
                }
                R boundary = -condition.Constant / condition.Slope;
                if (condition.Slope > R.Zero) { if (boundary > lo) lo = boundary; }
                else if (boundary < hi) hi = boundary;
            }
            if (lo > hi) return;
            R Evaluate(R t) => (a * t + b) * t + c;
            if (Evaluate(lo) > R.Zero)
            {
                R minimum = a == R.Zero ? hi : -b / (new R(2, 1) * a);
                if (minimum < lo) minimum = lo;
                if (minimum > hi) minimum = hi;
                if (Evaluate(minimum) > R.Zero) return;
                hi = minimum;
                // Exact convexity and the attained nonpositive minimum prove a root exists.
                for (int depth = 0; depth < 52; depth++)
                {
                    R middle = (lo + hi) / new R(2, 1);
                    if (Evaluate(middle) > R.Zero) lo = middle;
                    else hi = middle;
                }
                // A rational zero attained on the decreasing branch is the exact first
                // event. Do not turn that exact answer into a wider oracle-only bracket.
                if (Evaluate(hi) == R.Zero) lo = hi;
            }
            else hi = lo;
            if (bestLower is not R lower || lo < lower) bestLower = lo;
            if (bestUpper is not R upper || hi < upper) bestUpper = hi;
        }
    }

    static double Down(R value)
    {
        double rounded = (double)value.Numerator / (double)value.Denominator;
        while (R.From(rounded) > value) rounded = Math.BitDecrement(rounded);
        return rounded;
    }

    static double Up(R value)
    {
        double rounded = (double)value.Numerator / (double)value.Denominator;
        while (R.From(rounded) < value) rounded = Math.BitIncrement(rounded);
        return rounded;
    }
}

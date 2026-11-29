using System;
using System.Numerics;

namespace KhaozEngine.Physics.Jolt;

internal static class ClothSweptGeometry
{
    internal const float Roundoff = .000001f;

    internal readonly record struct Triangle(Vector3 A, Vector3 B, Vector3 C)
    {
        internal Vector3 this[int i] => i == 0 ? A : i == 1 ? B : C;
        internal Vector3 Min => Vector3.Min(A, Vector3.Min(B, C));
        internal Vector3 Max => Vector3.Max(A, Vector3.Max(B, C));
        internal Vector3 Normal => Vector3.Cross(B - A, C - A);
        internal Vector3 Edge(int i) => this[(i + 1) % 3] - this[i];
        internal Triangle At(in Triangle close, float t) =>
            new(Vector3.Lerp(A, close.A, t), Vector3.Lerp(B, close.B, t), Vector3.Lerp(C, close.C, t));
    }

    internal readonly record struct Bounds(Vector3 Min, Vector3 Max)
    {
        internal bool Overlaps(in Bounds other) =>
            Min.X <= other.Max.X && Max.X >= other.Min.X &&
            Min.Y <= other.Max.Y && Max.Y >= other.Min.Y &&
            Min.Z <= other.Max.Z && Max.Z >= other.Min.Z;
    }

    internal static Triangle Read(ReadOnlySpan<Vector3> positions, WearableClothTriangle face) =>
        new(positions[face.A], positions[face.B], positions[face.C]);

    internal static Bounds Sweep(in Triangle start, in Triangle end) =>
        new(Vector3.Min(start.Min, end.Min) - new Vector3(Roundoff),
            Vector3.Max(start.Max, end.Max) + new Vector3(Roundoff));

    internal static Bounds Sweep(in WearableClothSupport start, in WearableClothSupport end)
    {
        float margin = Rotation(start, end);
        Bounds a = At(start), b = At(end);
        return new(Vector3.Min(a.Min, b.Min) - new Vector3(margin + Roundoff),
            Vector3.Max(a.Max, b.Max) + new Vector3(margin + Roundoff));

        static Bounds At(in WearableClothSupport shape)
        {
            if (shape.Radius > 0)
            {
                Vector3 axis = Vector3.Transform(shape.Extents, shape.Pose.Orientation);
                Vector3 size = Vector3.Abs(axis) + new Vector3(shape.Radius);
                return new(shape.Pose.Position - size, shape.Pose.Position + size);
            }

            Vector3 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);
            for (int i = 0; i < VertexCount(shape); i++)
            {
                Vector3 point = Vector3.Transform(Vertex(shape, i), shape.Pose.Orientation) + shape.Pose.Position;
                min = Vector3.Min(min, point);
                max = Vector3.Max(max, point);
            }
            return new(min, max);
        }
    }

    internal static bool SupportClear(in Triangle prior, in Triangle next, in WearableClothSupport opening,
        in WearableClothSupport closing, ref int work, out float distance, out float fraction)
    {
        var probe = new SweepProbe(prior, next, opening, closing);
        return Clear(probe, 0, 1, probe.Distance(0), probe.Distance(1), Motion(prior, next,
            closing.Pose.Position - opening.Pose.Position) + Rotation(opening, closing), -Roundoff, 0,
            ref work, out distance, out fraction);
    }

    internal static bool FoldClear(in Triangle a, in Triangle b, in Triangle c, in Triangle d, ref int work,
        out float distance, out float fraction)
    {
        var probe = new SweepProbe(a, b, c, d);
        Vector3 shared = d.A - c.A;
        return Clear(probe, 0, 1, probe.Distance(0), probe.Distance(1),
            Motion(a, b, shared) + Motion(c, d, shared), Roundoff, 0, ref work, out distance, out fraction);
    }

    private readonly struct SweepProbe
    {
        private readonly Triangle _a, _b, _c, _d;
        private readonly WearableClothSupport _open, _close;
        private readonly bool _support;

        internal SweepProbe(Triangle a, Triangle b, Triangle c, Triangle d) =>
            (_a, _b, _c, _d) = (a, b, c, d);

        internal SweepProbe(Triangle a, Triangle b, WearableClothSupport open, WearableClothSupport close) =>
            (_a, _b, _open, _close, _support) = (a, b, open, close, true);

        internal float Distance(float t)
        {
            Triangle visible = _a.At(_b, t);
            return _support ? SignedDistance(visible, _open with
            {
                Pose = new Pose(Vector3.Lerp(_open.Pose.Position, _close.Pose.Position, t),
                    Quaternion.Slerp(_open.Pose.Orientation, _close.Pose.Orientation, t)),
            }) : TriangleDistance(visible, _c.At(_d, t));
        }
    }

    private static bool Clear(in SweepProbe probe, float lo, float hi, float first, float last, float speed,
        float limit, int depth, ref int work, out float distance, out float fraction)
    {
        bool firstNearer = first <= last;
        distance = firstNearer ? first : last;
        fraction = firstNearer ? lo : hi;
        if (!float.IsFinite(distance) || distance < limit)
            return false;
        if (distance - limit >= (hi - lo) * speed * .5f)
            return true;
        if (depth == 16)
        {
            work = 0;
            return false;
        }
        if (--work <= 0)
            return false;

        float mid = (lo + hi) * .5f;
        float middle = probe.Distance(mid);
        if (middle < limit)
        {
            distance = middle;
            fraction = mid;
            return false;
        }
        return Clear(probe, lo, mid, first, middle, speed, limit, depth + 1, ref work, out distance, out fraction) &&
            Clear(probe, mid, hi, middle, last, speed, limit, depth + 1, ref work, out distance, out fraction);
    }

    private static float Motion(in Triangle a, in Triangle b, Vector3 reference) =>
        MathF.Max((b.A - a.A - reference).Length(), MathF.Max((b.B - a.B - reference).Length(),
            (b.C - a.C - reference).Length()));

    private static float Rotation(in WearableClothSupport a, in WearableClothSupport b)
    {
        float reach = a.Extents.Length();
        foreach (Vector3 vertex in a.HullVertices.Span)
            reach = MathF.Max(reach, vertex.Length());
        Quaternion delta = Quaternion.Conjugate(a.Pose.Orientation) * b.Pose.Orientation;
        return 2 * reach * MathF.Atan2(new Vector3(delta.X, delta.Y, delta.Z).Length(), MathF.Abs(delta.W));
    }

    private static float SignedDistance(in Triangle world, WearableClothSupport shape)
    {
        Quaternion inverse = Quaternion.Conjugate(shape.Pose.Orientation);
        var triangle = new Triangle(Local(world.A), Local(world.B), Local(world.C));
        if (shape.Radius > 0)
            return MathF.Sqrt(SegmentTriangle(-shape.Extents, shape.Extents, triangle)) - shape.Radius;

        float gap = float.NegativeInfinity;
        Axis(triangle.Normal);
        if (shape.HullVertices.IsEmpty)
        {
            BoxAxis(Vector3.UnitX);
            BoxAxis(Vector3.UnitY);
            BoxAxis(Vector3.UnitZ);
        }
        else
        {
            foreach (var face in shape.HullFaces.Span)
            {
                Triangle facet = Read(shape.HullVertices.Span, face);
                Axis(facet.Normal);
                for (int i = 0; i < 3; i++)
                    CrossEdges(facet.Edge(i));
            }
        }
        return gap;

        Vector3 Local(Vector3 point) => Vector3.Transform(point - shape.Pose.Position, inverse);

        void BoxAxis(Vector3 axis)
        {
            Axis(axis);
            CrossEdges(axis);
        }

        void CrossEdges(Vector3 edge)
        {
            for (int i = 0; i < 3; i++)
                Axis(Vector3.Cross(edge, triangle.Edge(i)));
        }

        void Axis(Vector3 axis)
        {
            float length = axis.Length();
            if (!(length > 0) || !float.IsFinite(length))
                return;
            axis /= length;
            float a = Vector3.Dot(triangle.A, axis), b = Vector3.Dot(triangle.B, axis), c = Vector3.Dot(triangle.C, axis);
            float low = MathF.Min(a, MathF.Min(b, c)), high = MathF.Max(a, MathF.Max(b, c));
            float min, max;
            if (shape.HullVertices.IsEmpty)
            {
                max = Vector3.Dot(Vector3.Abs(axis), shape.Extents);
                min = -max;
            }
            else
            {
                min = float.PositiveInfinity;
                max = float.NegativeInfinity;
                foreach (Vector3 vertex in shape.HullVertices.Span)
                {
                    float projection = Vector3.Dot(vertex, axis);
                    min = MathF.Min(min, projection);
                    max = MathF.Max(max, projection);
                }
            }
            gap = MathF.Max(gap, MathF.Max(low - max, min - high));
        }
    }

    private static int VertexCount(in WearableClothSupport shape) => shape.HullVertices.IsEmpty ? 8 : shape.HullVertices.Length;

    private static Vector3 Vertex(in WearableClothSupport shape, int index) => shape.HullVertices.IsEmpty
        ? new((index & 1) == 0 ? shape.Extents.X : -shape.Extents.X, (index & 2) == 0 ? shape.Extents.Y : -shape.Extents.Y,
            (index & 4) == 0 ? shape.Extents.Z : -shape.Extents.Z)
        : shape.HullVertices.Span[index];

    private static float TriangleDistance(in Triangle a, in Triangle b)
    {
        float distance = float.PositiveInfinity;
        for (int i = 0; i < 3; i++)
        {
            distance = MathF.Min(distance, SegmentTriangle(a[i], a[(i + 1) % 3], b));
            distance = MathF.Min(distance, SegmentTriangle(b[i], b[(i + 1) % 3], a));
        }
        return MathF.Sqrt(distance);
    }

    private static float SegmentTriangle(Vector3 start, Vector3 end, in Triangle triangle)
    {
        Vector3 normal = triangle.Normal;
        float a = Vector3.Dot(start - triangle.A, normal), b = Vector3.Dot(end - triangle.A, normal);
        if ((a <= 0 && b >= 0 || a >= 0 && b <= 0) && a != b &&
            Inside(Vector3.Lerp(start, end, a / (a - b)), triangle, normal))
            return 0;

        float distance = MathF.Min(PointTriangle(start, triangle, normal), PointTriangle(end, triangle, normal));
        for (int i = 0; i < 3; i++)
            distance = MathF.Min(distance, SegmentDistance(start, end, triangle[i], triangle[(i + 1) % 3]));
        return distance;
    }

    private static float PointTriangle(Vector3 point, in Triangle triangle, Vector3 normal)
    {
        float area = normal.LengthSquared();
        float height = area > 0 ? Vector3.Dot(point - triangle.A, normal) / area : 0;
        if (area > 0 && Inside(point - height * normal, triangle, normal))
            return height * height * area;

        return MathF.Min(PointSegment(point, triangle.A, triangle.B),
            MathF.Min(PointSegment(point, triangle.B, triangle.C), PointSegment(point, triangle.C, triangle.A)));
    }

    private static bool Inside(Vector3 point, in Triangle triangle, Vector3 normal)
    {
        for (int i = 0; i < 3; i++)
            if (Vector3.Dot(Vector3.Cross(triangle.Edge(i), point - triangle[i]), normal) < 0)
                return false;
        return true;
    }

    private static float PointSegment(Vector3 point, Vector3 a, Vector3 b)
    {
        Vector3 edge = b - a;
        float square = edge.LengthSquared();
        return Vector3.DistanceSquared(point, square == 0 ? a : a + Math.Clamp(Vector3.Dot(point - a, edge) / square, 0, 1) * edge);
    }

    private static float SegmentDistance(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
    {
        Vector3 u = b - a, v = d - c, delta = a - c;
        float uu = u.LengthSquared(), uv = Vector3.Dot(u, v), vv = v.LengthSquared();
        float ud = Vector3.Dot(u, delta), vd = Vector3.Dot(v, delta);
        float divisor = Vector3.Cross(u, v).LengthSquared();
        if (divisor > 0)
        {
            float s = (uv * vd - vv * ud) / divisor, t = (uu * vd - uv * ud) / divisor;
            if (s >= 0 && s <= 1 && t >= 0 && t <= 1)
                return (delta + s * u - t * v).LengthSquared();
        }

        return MathF.Min(MathF.Min(PointSegment(a, c, d), PointSegment(b, c, d)),
            MathF.Min(PointSegment(c, a, b), PointSegment(d, a, b)));
    }
}

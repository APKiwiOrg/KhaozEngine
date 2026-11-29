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

    internal static Bounds SceneBounds(in WearableClothBind bind, ReadOnlySpan<Vector3> opening,
        ReadOnlySpan<Vector3> closing, ReadOnlySpan<Vector3> fallback, ReadOnlySpan<Vector3> visibleOpening = default)
    {
        Vector3 minimum = new(float.PositiveInfinity), maximum = new(float.NegativeInfinity);
        Include(visibleOpening, ref minimum, ref maximum);
        Include(opening, ref minimum, ref maximum);
        Include(closing, ref minimum, ref maximum);
        Include(fallback, ref minimum, ref maximum);
        float offset = bind.HalfThickness;
        foreach (var detail in bind.Detail)
        {
            var face = bind.Faces[detail.Face];
            Vector3 center = detail.Weights.X * closing[face.A] + detail.Weights.Y * closing[face.B] +
                detail.Weights.Z * closing[face.C];
            minimum = Vector3.Min(minimum, center);
            maximum = Vector3.Max(maximum, center);
            offset = MathF.Max(offset, MathF.Abs(detail.SignedOffset));
        }
        var margin = new Vector3(offset + ClothContactFit.MaxCorrection + Roundoff);
        return new(minimum - margin, maximum + margin);

        static void Include(ReadOnlySpan<Vector3> positions, ref Vector3 minimum, ref Vector3 maximum)
        {
            foreach (Vector3 point in positions)
            {
                minimum = Vector3.Min(minimum, point);
                maximum = Vector3.Max(maximum, point);
            }
        }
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

            if (!shape.Mesh.IsDefaultOrEmpty)
            {
                Vector3 extent = new(shape.Extents.Length());
                return new(shape.Pose.Position - extent, shape.Pose.Position + extent);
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

    internal static bool MayReach(in Bounds face, in WearableClothSupport opening, in WearableClothSupport closing,
        float clearance = Roundoff)
    {
        if (opening.Radius <= 0)
            return true;

        Vector3 a = Vector3.Transform(opening.Extents, opening.Pose.Orientation);
        Vector3 b = Vector3.Transform(closing.Extents, closing.Pose.Orientation);
        Vector3 expansion = new(Rotation(opening, closing));
        Vector3 min = Vector3.Min(opening.Pose.Position - Vector3.Abs(a), closing.Pose.Position - Vector3.Abs(b)) - expansion;
        Vector3 max = Vector3.Max(opening.Pose.Position + Vector3.Abs(a), closing.Pose.Position + Vector3.Abs(b)) + expansion;
        Vector3 gap = Vector3.Max(Vector3.Zero, Vector3.Max(min - face.Max, face.Min - max));
        float radius = opening.Radius + clearance;
        return gap.LengthSquared() <= radius * radius;
    }

    internal static bool SupportClear(in Triangle prior, in Triangle next, in WearableClothSupport opening,
        in WearableClothSupport closing, ref int work, out float distance, out float fraction)
    {
        var probe = new SweepProbe(prior, next, opening, closing);
        return Clear(probe, 0, 1, probe.Distance(0), probe.Distance(1), Motion(prior, next,
            closing.Pose.Position - opening.Pose.Position) + Rotation(opening, closing), -Roundoff, 0,
            ref work, out distance, out fraction);
    }

    internal static bool MeshTriangleClear(in Triangle prior, in Triangle next, in WearableClothSupport opening,
        in WearableClothSupport closing, in Triangle facet, ref int work, out float distance, out float fraction)
    {
        var probe = new SweepProbe(prior, next, opening, closing, facet);
        return Clear(probe, 0, 1, probe.Distance(0), probe.Distance(1), Motion(prior, next,
            closing.Pose.Position - opening.Pose.Position) + Rotation(opening, closing),
            Roundoff, 0, ref work, out distance, out fraction);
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
        private readonly bool _support, _mesh;

        internal SweepProbe(Triangle a, Triangle b, Triangle c, Triangle d) =>
            (_a, _b, _c, _d) = (a, b, c, d);

        internal SweepProbe(Triangle a, Triangle b, WearableClothSupport open, WearableClothSupport close) =>
            (_a, _b, _open, _close, _support) = (a, b, open, close, true);

        internal SweepProbe(Triangle a, Triangle b, WearableClothSupport open, WearableClothSupport close, Triangle facet) =>
            (_a, _b, _open, _close, _c, _mesh) = (a, b, open, close, facet, true);

        internal float Distance(float t)
        {
            Triangle visible = _a.At(_b, t);
            if (!_support && !_mesh)
                return TriangleDistance(visible, _c.At(_d, t));

            Pose pose = new(Vector3.Lerp(_open.Pose.Position, _close.Pose.Position, t),
                Quaternion.Slerp(_open.Pose.Orientation, _close.Pose.Orientation, t));
            return _mesh
                ? TriangleDistance(visible, new(Transform(_c.A, pose), Transform(_c.B, pose), Transform(_c.C, pose)))
                : SignedDistance(visible, _open with { Pose = pose });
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
        foreach (Vector3 vertex in a.HullVertices.AsSpan())
            reach = MathF.Max(reach, vertex.Length());
        Quaternion delta = Quaternion.Conjugate(a.Pose.Orientation) * b.Pose.Orientation;
        return 2 * reach * MathF.Atan2(new Vector3(delta.X, delta.Y, delta.Z).Length(), MathF.Abs(delta.W));
    }

    internal static float CapsuleSeparation(in Triangle triangle, in WearableClothSupport shape,
        out Vector3 normal, out Vector3 weights, out Vector3 point)
    {
        Vector3 axis = Vector3.Transform(shape.Extents, shape.Pose.Orientation);
        Vector3 a = shape.Pose.Position - axis, b = shape.Pose.Position + axis;
        float squared = SegmentTriangle(a, b, triangle, out Vector3 axisPoint, out Vector3 facePoint);
        normal = squared > 0 ? (facePoint - axisPoint) / MathF.Sqrt(squared) : Vector3.Zero;
        weights = Barycentric(triangle, facePoint);
        point = axisPoint + normal * shape.Radius;
        return MathF.Sqrt(squared) - shape.Radius;
    }

    internal static Vector3 Barycentric(in Triangle triangle, Vector3 point)
    {
        Vector3 u = triangle.B - triangle.A, v = triangle.C - triangle.A, w = point - triangle.A;
        double uu = WearableClothMaterialTriangle.Dot(u, u), uv = WearableClothMaterialTriangle.Dot(u, v);
        double vv = WearableClothMaterialTriangle.Dot(v, v), uw = WearableClothMaterialTriangle.Dot(u, w);
        double vw = WearableClothMaterialTriangle.Dot(v, w);
        double determinant = uu * vv - uv * uv;
        if (!(determinant > 0))
            return Vector3.Zero;

        float b = (float)((vv * uw - uv * vw) / determinant);
        float c = (float)((uu * vw - uv * uw) / determinant);
        Vector3 weights = Vector3.Clamp(new(1 - b - c, b, c), Vector3.Zero, Vector3.One);
        return weights / (weights.X + weights.Y + weights.Z);
    }

    private static float SignedDistance(in Triangle world, WearableClothSupport shape)
    {
        Quaternion inverse = Quaternion.Conjugate(shape.Pose.Orientation);
        var triangle = new Triangle(Local(world.A), Local(world.B), Local(world.C));
        if (shape.Radius > 0)
            return MathF.Sqrt(SegmentTriangle(-shape.Extents, shape.Extents, triangle)) - shape.Radius;

        float gap = float.NegativeInfinity;
        Axis(triangle.Normal);
        if (shape.HullVertices.IsDefaultOrEmpty)
        {
            BoxAxis(Vector3.UnitX);
            BoxAxis(Vector3.UnitY);
            BoxAxis(Vector3.UnitZ);
        }
        else
        {
            foreach (var face in shape.HullFaces.AsSpan())
            {
                Triangle facet = Read(shape.HullVertices.AsSpan(), face);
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
            if (shape.HullVertices.IsDefaultOrEmpty)
            {
                max = Vector3.Dot(Vector3.Abs(axis), shape.Extents);
                min = -max;
            }
            else
            {
                min = float.PositiveInfinity;
                max = float.NegativeInfinity;
                foreach (Vector3 vertex in shape.HullVertices.AsSpan())
                {
                    float projection = Vector3.Dot(vertex, axis);
                    min = MathF.Min(min, projection);
                    max = MathF.Max(max, projection);
                }
            }
            gap = MathF.Max(gap, MathF.Max(low - max, min - high));
        }
    }

    internal static Vector3 Transform(Vector3 local, in Pose pose) =>
        Vector3.Transform(local, pose.Orientation) + pose.Position;

    private static int VertexCount(in WearableClothSupport shape) => shape.HullVertices.IsDefaultOrEmpty ? 8 : shape.HullVertices.Length;

    internal static Vector3 Vertex(in WearableClothSupport shape, int index) => shape.HullVertices.IsDefaultOrEmpty
        ? new((index & 1) == 0 ? shape.Extents.X : -shape.Extents.X, (index & 2) == 0 ? shape.Extents.Y : -shape.Extents.Y,
            (index & 4) == 0 ? shape.Extents.Z : -shape.Extents.Z)
        : shape.HullVertices.AsSpan()[index];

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

    private static float SegmentTriangle(Vector3 start, Vector3 end, in Triangle triangle) =>
        SegmentTriangle(start, end, triangle, out _, out _);

    internal static float SegmentTriangle(Vector3 start, Vector3 end, in Triangle triangle,
        out Vector3 onSegment, out Vector3 onTriangle)
    {
        Vector3 normal = triangle.Normal;
        float a = Vector3.Dot(start - triangle.A, normal), b = Vector3.Dot(end - triangle.A, normal);
        if ((a <= 0 && b >= 0 || a >= 0 && b <= 0) && a != b)
        {
            Vector3 intersection = Vector3.Lerp(start, end, a / (a - b));
            if (Inside(intersection, triangle, normal))
            {
                onSegment = onTriangle = intersection;
                return 0;
            }
        }

        onSegment = start;
        float distance = PointTriangle(start, triangle, normal, out onTriangle);
        float last = PointTriangle(end, triangle, normal, out Vector3 endFace);
        if (last < distance)
        {
            distance = last;
            onSegment = end;
            onTriangle = endFace;
        }
        for (int i = 0; i < 3; i++)
        {
            float edge = SegmentDistance(start, end, triangle[i], triangle[(i + 1) % 3], out var line, out var face);
            if (edge < distance)
            {
                distance = edge;
                onSegment = line;
                onTriangle = face;
            }
        }
        return distance;
    }

    private static float PointTriangle(Vector3 point, in Triangle triangle, Vector3 normal, out Vector3 closest)
    {
        float area = normal.LengthSquared();
        float height = area > 0 ? Vector3.Dot(point - triangle.A, normal) / area : 0;
        closest = point - height * normal;
        if (area > 0 && Inside(closest, triangle, normal))
            return height * height * area;

        float distance = float.PositiveInfinity;
        for (int i = 0; i < 3; i++)
        {
            Vector3 candidate = ClosestOnSegment(point, triangle[i], triangle[(i + 1) % 3]);
            float square = Vector3.DistanceSquared(point, candidate);
            if (square < distance)
            {
                closest = candidate;
                distance = square;
            }
        }
        return distance;
    }

    private static bool Inside(Vector3 point, in Triangle triangle, Vector3 normal)
    {
        for (int i = 0; i < 3; i++)
            if (Vector3.Dot(Vector3.Cross(triangle.Edge(i), point - triangle[i]), normal) < 0)
                return false;
        return true;
    }

    private static Vector3 ClosestOnSegment(Vector3 point, Vector3 a, Vector3 b)
    {
        Vector3 edge = b - a;
        float square = edge.LengthSquared();
        return square == 0 ? a : a + Math.Clamp(Vector3.Dot(point - a, edge) / square, 0, 1) * edge;
    }

    private static float SegmentDistance(Vector3 a, Vector3 b, Vector3 c, Vector3 d,
        out Vector3 onFirst, out Vector3 onSecond)
    {
        Vector3 u = b - a, v = d - c, delta = a - c;
        float uu = u.LengthSquared(), uv = Vector3.Dot(u, v), vv = v.LengthSquared();
        float ud = Vector3.Dot(u, delta), vd = Vector3.Dot(v, delta);
        float divisor = Vector3.Cross(u, v).LengthSquared();
        if (divisor > 0)
        {
            float s = (uv * vd - vv * ud) / divisor, t = (uu * vd - uv * ud) / divisor;
            if (s >= 0 && s <= 1 && t >= 0 && t <= 1)
            {
                onFirst = a + s * u;
                onSecond = c + t * v;
                return Vector3.DistanceSquared(onFirst, onSecond);
            }
        }

        onFirst = a;
        onSecond = ClosestOnSegment(a, c, d);
        float nearest = Vector3.DistanceSquared(onFirst, onSecond);
        Check(b, ClosestOnSegment(b, c, d), ref nearest, ref onFirst, ref onSecond);
        Check(ClosestOnSegment(c, a, b), c, ref nearest, ref onFirst, ref onSecond);
        Check(ClosestOnSegment(d, a, b), d, ref nearest, ref onFirst, ref onSecond);
        return nearest;

        static void Check(Vector3 first, Vector3 second, ref float best, ref Vector3 bestFirst, ref Vector3 bestSecond)
        {
            float distance = Vector3.DistanceSquared(first, second);
            if (distance < best)
            {
                best = distance;
                bestFirst = first;
                bestSecond = second;
            }
        }
    }
}

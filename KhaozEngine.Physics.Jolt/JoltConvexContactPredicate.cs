using System.Numerics;
using KhaozEngine.Physics.Geometry;

namespace KhaozEngine.Physics.Jolt;

internal sealed class JoltConvexContactPredicate
{
    private readonly SweepExactWorkspace _exact = new(capacity: 192);

    internal bool TrySupports(in CapsuleFeaturePolyhedronCandidate pair, in InstalledPoseOperator probe,
        double halfLength, out bool supports)
    {
        supports = false;
        var solid = pair.Leaf;
        var source = solid.SourceMap;
        if (!source.X.IsExact || !source.Y.IsExact || !source.Z.IsExact || !source.Translation.IsExact ||
            !probe.Y.IsExact || !probe.Translation.IsExact)
            return false;

        _exact.Reset();
        var map = new Affine(Source(source.X), Source(source.Y), Source(source.Z), Source(source.Translation));
        var probeY = Source(probe.Y);
        double end = pair.AxisWitness == CapsuleFeatureAxisWitness.Upper ? halfLength : -halfLength;
        var axis = Add(Source(probe.Translation), Scale(probeY, _exact.Constant(end)));
        int feature = pair.FeatureId;
        if (feature < solid.Faces.Length)
        {
            int[] face = solid.Faces[feature];
            Vector3 a = solid.LocalVertices[face[0]], b = solid.LocalVertices[face[1]], c = solid.LocalVertices[face[2]];
            var normal = Cross(Edge(map, a, b), Edge(map, a, c));
            // The face projection is parallel to its outward normal and the admitted solid lies behind the face.
            var side = _exact.Sign(Dot(normal, Subtract(axis, At(map, Literal(a)))));
            supports = side == GeometrySign.Positive;
            return side is GeometrySign.Positive or GeometrySign.Negative;
        }

        feature -= solid.Faces.Length;
        bool interior = pair.AxisWitness == CapsuleFeatureAxisWitness.Interior;
        var axisDirection = interior ? Scale(probeY, _exact.Constant(2d * halfLength)) : default;
        Point origin;
        Point delta;
        if (feature < solid.Edges.Length)
        {
            var edge = solid.Edges[feature];
            Vector3 a = solid.LocalVertices[edge.A], b = solid.LocalVertices[edge.B];
            origin = At(map, Literal(a));
            var fromEdge = Subtract(axis, origin);
            var direction = Edge(map, a, b);
            if (interior)
            {
                // Interior witnesses are orthogonal to both directions. Their scalar triple product fixes the side.
                var perpendicular = Cross(axisDirection, direction);
                delta = Scale(perpendicular, Dot(fromEdge, perpendicular));
            }
            else delta = RejectAlong(fromEdge, direction);
        }
        else
        {
            origin = At(map, Literal(solid.LocalVertices[feature - solid.Edges.Length]));
            delta = Subtract(axis, origin);
            if (interior) delta = RejectAlong(delta, axisDirection);
        }

        int checkpoint = _exact.Checkpoint;
        foreach (var local in solid.LocalVertices)
        {
            // The projection shift along the edge vanishes in this dot product.
            var side = _exact.Sign(Dot(delta, Subtract(At(map, Literal(local)), origin)));
            if (side == GeometrySign.Unresolved) return false;
            if (side == GeometrySign.Positive) return true;
            _exact.Restore(checkpoint);
        }
        supports = true;
        return true;
    }

    // The squared direction length is positive for the admitted projection, so it can scale the residual.
    private Point RejectAlong(Point value, Point direction) =>
        Subtract(Scale(value, Dot(direction, direction)), Scale(direction, Dot(value, direction)));

    private readonly record struct Point(int X, int Y, int Z);
    private readonly record struct Affine(Point X, Point Y, Point Z, Point Translation);

    private Point Source(FeaturePoint point) => new(_exact.Source(point.X), _exact.Source(point.Y), _exact.Source(point.Z));
    private Point Literal(Vector3 point) => new(_exact.Constant(point.X), _exact.Constant(point.Y), _exact.Constant(point.Z));
    private Point Direction(Affine map, Point local) =>
        Add(Add(Scale(map.X, local.X), Scale(map.Y, local.Y)), Scale(map.Z, local.Z));
    private Point At(Affine map, Point local) => Add(map.Translation, Direction(map, local));
    private Point Edge(Affine map, Vector3 a, Vector3 b) => Direction(map, Subtract(Literal(b), Literal(a)));
    private Point Add(Point a, Point b) => new(_exact.Add(a.X, b.X), _exact.Add(a.Y, b.Y), _exact.Add(a.Z, b.Z));
    private Point Subtract(Point a, Point b) =>
        new(_exact.Subtract(a.X, b.X), _exact.Subtract(a.Y, b.Y), _exact.Subtract(a.Z, b.Z));
    private Point Scale(Point value, int coefficient) =>
        new(_exact.Multiply(value.X, coefficient), _exact.Multiply(value.Y, coefficient), _exact.Multiply(value.Z, coefficient));
    private int Dot(Point a, Point b) =>
        _exact.Add(_exact.Add(_exact.Multiply(a.X, b.X), _exact.Multiply(a.Y, b.Y)), _exact.Multiply(a.Z, b.Z));
    private Point Cross(Point a, Point b) => new(
        _exact.Subtract(_exact.Multiply(a.Y, b.Z), _exact.Multiply(a.Z, b.Y)),
        _exact.Subtract(_exact.Multiply(a.Z, b.X), _exact.Multiply(a.X, b.Z)),
        _exact.Subtract(_exact.Multiply(a.X, b.Y), _exact.Multiply(a.Y, b.X)));
}

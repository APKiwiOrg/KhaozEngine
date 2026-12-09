using System;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace KhaozEngine.Physics.Geometry;

internal readonly record struct RepresentedMeshQueryWork(int Nodes, int TriangleBounds);

internal sealed class RepresentedMeshBoundsIndex
{
    private static readonly ConditionalWeakTable<SnapshotMeshShape, RepresentedMeshBoundsIndex> Cache = new();
    private readonly Node[] _nodes;
    private readonly Lazy<bool> _stationaryAdmission;
    private readonly SnapshotMeshShape _mesh;

    private readonly record struct Node(PhysicsAabb Bounds, int Right, int Triangle);

    private readonly ref struct QueryVolume(PhysicsAabb box, InstalledPoseOperator placement,
        ReadOnlySpan<double> probeLow = default, ReadOnlySpan<double> probeHigh = default, double reach = 0)
    {
        private readonly ReadOnlySpan<double> _probeLow = probeLow;
        private readonly ReadOnlySpan<double> _probeHigh = probeHigh;

        internal bool IsValid => _probeLow.IsEmpty ? box.IsValid : placement.IsResolved;

        internal bool CanExclude(in PhysicsAabb local)
        {
            if (_probeLow.IsEmpty)
                return placement.IsResolved
                    ? !PhysicsRepresentedBounds.MayIntersect(local, placement, box)
                    : !local.Intersects(box);

            // Pruned triangles also need a proof that their vertices satisfy the capture domain.
            const float limit = RepresentedGeometryTransforms.MaximumLocalMagnitude;
            if (!InstalledPoseOperator.Within(local.Lower, limit) || !InstalledPoseOperator.Within(local.Upper, limit))
                return false;
            var world = PhysicsRepresentedBounds.MapBounds(local, placement);
            return WithinCaptureDomain(world.X) && WithinCaptureDomain(world.Y) && WithinCaptureDomain(world.Z) &&
                SupportGeometry.BoxGap(_probeLow, _probeHigh, [world.X.Lower, world.Y.Lower, world.Z.Lower],
                    [world.X.Upper, world.Y.Upper, world.Z.Upper]) > reach;
        }

        private static bool WithinCaptureDomain(GeometryInterval axis) =>
            axis.IsResolved && axis.Lower >= -RepresentedGeometryTransforms.MaximumPositionMagnitude &&
            axis.Upper <= RepresentedGeometryTransforms.MaximumPositionMagnitude;
    }

    private RepresentedMeshBoundsIndex(SnapshotMeshShape mesh)
    {
        _mesh = mesh;
        _stationaryAdmission = new(ValidateStationaryTriangles);
        int triangles = mesh.Indices.Length / 3;
        _nodes = triangles is 0 || triangles > (Array.MaxLength + 1) / 2 || mesh.Indices.Length % 3 != 0
            ? [] : new Node[2 * triangles - 1];
        int next = 0;
        if (_nodes.Length != 0 && !TryBuild(0, triangles, ref next))
            _nodes = [];
    }

    internal static RepresentedMeshBoundsIndex For(SnapshotMeshShape mesh) => Cache.GetValue(mesh, static shape => new(shape));

    internal bool CertifiesStationaryTriangleAdmission => _nodes.Length != 0 && _stationaryAdmission.Value;

    internal bool TryCollect(in PhysicsAabb localBounds, Span<int> triangles, out int count,
        out RepresentedMeshQueryWork work) =>
        TryCollect(new(localBounds, default), int.MaxValue, triangles, out count, out work);

    internal bool TryCollectEvidence(in PhysicsAabb aperture, in InstalledPoseOperator placement,
        Span<int> triangles, ref int remaining, out int count) =>
        TryCollectWithinWork(new(aperture, placement), triangles, ref remaining, out count);

    internal bool TryCollectNeighborhood(in InstalledPoseOperator placement, ReadOnlySpan<double> probeLow,
        ReadOnlySpan<double> probeHigh, double reach, Span<int> triangles, ref int remaining, out int count) =>
        TryCollectWithinWork(new(default, placement, probeLow, probeHigh, reach), triangles, ref remaining, out count);

    private bool TryCollectWithinWork(in QueryVolume volume, Span<int> triangles, ref int remaining, out int count)
    {
        bool complete = TryCollect(volume, remaining, triangles, out count, out var work);
        remaining -= work.Nodes;
        return complete;
    }

    private bool TryCollect(in QueryVolume volume, int maximumNodes,
        Span<int> triangles, out int count, out RepresentedMeshQueryWork work)
    {
        count = 0;
        int nodes = 0, tested = 0;
        bool complete = _nodes.Length != 0 && volume.IsValid &&
            Collect(0, volume, maximumNodes, triangles, ref count, ref nodes, ref tested);
        work = new(nodes, tested);
        if (!complete) count = 0;
        return complete;
    }

    private bool TryBuild(int first, int count, ref int next)
    {
        int current = next++;
        if (count == 1)
        {
            ReadOnlySpan<int> ids = _mesh.Indices.Slice(first * 3, 3);
            Vector3 a = _mesh.Vertices[ids[0]], b = _mesh.Vertices[ids[1]], c = _mesh.Vertices[ids[2]];
            if (!PhysicsAabb.Finite(a) || !PhysicsAabb.Finite(b) || !PhysicsAabb.Finite(c)) return false;
            var bounds = new PhysicsAabb(Vector3.Min(a, Vector3.Min(b, c)), Vector3.Max(a, Vector3.Max(b, c)));
            _nodes[current] = new(bounds, -1, first);
            return true;
        }

        int leftCount = count / 2;
        if (!TryBuild(first, leftCount, ref next)) return false;
        int right = next;
        if (!TryBuild(first + leftCount, count - leftCount, ref next)) return false;
        var leftBounds = _nodes[current + 1].Bounds;
        var rightBounds = _nodes[right].Bounds;
        _nodes[current] = new(new(Vector3.Min(leftBounds.Lower, rightBounds.Lower),
            Vector3.Max(leftBounds.Upper, rightBounds.Upper)), right, -1);
        return true;
    }

    private bool Collect(int current, in QueryVolume volume,
        int maximumNodes, Span<int> triangles, ref int count,
        ref int nodes, ref int tested)
    {
        if (nodes == maximumNodes) return false;
        ref readonly var node = ref _nodes[current];
        nodes++;
        if (node.Triangle >= 0) tested++;
        if (volume.CanExclude(node.Bounds)) return true;
        if (node.Triangle >= 0)
        {
            if (count == triangles.Length) return false;
            triangles[count++] = node.Triangle;
            return true;
        }
        return Collect(current + 1, volume, maximumNodes, triangles, ref count, ref nodes, ref tested) &&
            Collect(node.Right, volume, maximumNodes, triangles, ref count, ref nodes, ref tested);
    }

    private bool ValidateStationaryTriangles()
    {
        ReadOnlySpan<int> indices = _mesh.Indices;
        ReadOnlySpan<Vector3> vertices = _mesh.Vertices;
        for (int i = 0; i < indices.Length; i += 3)
            if (!CanExcludeTriangle(vertices[indices[i]], vertices[indices[i + 1]], vertices[indices[i + 2]]))
                return false;
        return true;
    }

    private static bool CanExcludeTriangle(Vector3 a, Vector3 b, Vector3 c)
    {
        const float limit = RepresentedGeometryTransforms.MaximumLocalMagnitude;
        if (!InstalledPoseOperator.Within(a, limit) || !InstalledPoseOperator.Within(b, limit) ||
            !InstalledPoseOperator.Within(c, limit)) return false;

        // The outward raw-vertex graph also encloses the exact cross product. A strict positive
        // length above the zero-epsilon graph proves both forms of triangle admission.
        var start = FeaturePoint.Exact(a).Bounds;
        var ab = InstalledPoseOperations.Subtract(FeaturePoint.Exact(b).Bounds, start);
        var ac = InstalledPoseOperations.Subtract(FeaturePoint.Exact(c).Bounds, start);
        var normal = InstalledPoseOperations.Cross(ac, ab);
        var length = InstalledPoseOperations.Dot(normal, normal).Sqrt().EncloseSingleRounding();
        var abSquared = InstalledPoseOperations.Dot(ab, ab);
        var acSquared = InstalledPoseOperations.Dot(ac, ac);
        if (!length.IsResolved || !abSquared.IsResolved || !acSquared.IsResolved) return false;
        var scale = GeometryInterval.Enclose(Math.Max(abSquared.Lower, acSquared.Lower),
            Math.Max(abSquared.Upper, acSquared.Upper)).Sqrt().EncloseSingleRounding();
        var epsilon = InstalledPoseOperations.Multiply(GeometryInterval.Exact(0), scale);
        return epsilon.IsResolved && length.Lower > epsilon.Upper;
    }

    internal static bool TryTranslateBoundsToLocal(Vector3 min, Vector3 max, Vector3 origin, out PhysicsAabb local)
    {
        var x = Shift(min.X, max.X, origin.X);
        var y = Shift(min.Y, max.Y, origin.Y);
        var z = Shift(min.Z, max.Z, origin.Z);
        local = default;
        if (!x.IsResolved || !y.IsResolved || !z.IsResolved) return false;
        local = new(new((float)x.Lower, (float)y.Lower, (float)z.Lower),
            new((float)x.Upper, (float)y.Upper, (float)z.Upper));
        return local.IsValid;

        static GeometryInterval Shift(float lower, float upper, float position) =>
            GeometryInterval.Enclose(lower, upper).Subtract(GeometryInterval.Exact(position)).EncloseSingleRounding();
    }
}

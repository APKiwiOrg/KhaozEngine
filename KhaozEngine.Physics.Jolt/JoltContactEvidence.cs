using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Physics.Geometry;
using FloatUlp = KhaozEngine.Physics.FloatSteps.FloatUlp;

namespace KhaozEngine.Physics.Jolt;

internal static class JoltContactEvidence
{
    internal static CapsuleContactResult Query(scoped in PhysicsProofInput input,
        in CapsuleQueryDimensions capsule, Pose pose, float separation, Span<CapsuleContact> destination,
        JoltContactWorkspace workspace)
    {
        var refused = CapsuleContactProof.Uncertified();
        if (!input.IsAvailable || !PhysicsProofQueries.TryContactBounds(capsule, pose, separation, out var bounds) ||
            !InstalledPoseOperator.TryCreateRepresented(pose, JoltRepresentedBasis.From(pose.Orientation), out var probeMap))
            return refused;
        Span<int> candidates = stackalloc int[Math.Min(input.Leaves.Length, PhysicsCandidateIndex.MaximumWork)];
        if (input.Collect(bounds, candidates, out int count) != PhysicsEvidenceStatus.Complete) return refused;

        double halfLength = capsule.Length * 0.5;
        var halfAxis = FeaturePoint.Scale(probeMap.Y, FeatureNumber.Exact(halfLength), exactZeroProducts: true);
        var lower = FeaturePoint.Subtract(probeMap.Translation, halfAxis);
        var upper = FeaturePoint.Add(probeMap.Translation, halfAxis);
        var reach = FeatureNumber.Exact(capsule.Radius).Add(FeatureNumber.Exact(separation))
            .Add(FeatureNumber.Exact(CapsuleContactProof.MaximumErrorMetres));
        if (!lower.IsResolved || !upper.IsResolved || !reach.IsResolved) return refused;

        var collected = workspace.Accumulator;
        collected.Reset(separation);
        int work = PhysicsCandidateIndex.MaximumWork;
        float error = 0;
        for (int i = 0; i < count; i++)
        {
            ref readonly var leaf = ref input.Leaves[candidates[i]];
            work -= LeafWork(leaf.Represented);
            if (work < 0) return refused;
            var samples = workspace.Samples(i);
            if (!PhysicsLeafGeometry.TryMap(leaf, out var map) ||
                !Collect(leaf, map, probeMap, lower, upper, halfLength, capsule.Radius, reach, workspace, samples, ref error) ||
                !collected.TryAddLeaf(leaf.LogicalBodyId, leaf.Dynamic, leaf.LeafId, samples, leaf.ErrorMetres))
                return refused;
        }
        return collected.Publish(destination, error);
    }

    private static int LeafWork(PhysicsShape shape) => shape switch
    {
        SnapshotMeshShape mesh => mesh.Indices.Length / 3,
        SnapshotHullShape hull => hull.FaceCount + hull.Points.Length,
        BoxShape => 6,
        _ => 1,
    };

    private static bool Collect(in AdmittedColliderLeaf leaf, in InstalledPoseOperator map,
        in InstalledPoseOperator probeMap, FeaturePoint lower, FeaturePoint upper, double halfLength, float radius,
        FeatureNumber reach, JoltContactWorkspace workspace, List<PhysicsContactSample> samples, ref float error)
    {
        FeatureNumber queryRadius = FeatureNumber.Exact(radius);
        if (leaf.Represented is SnapshotMeshShape mesh)
        {
            if (leaf.ContactMesh!.Get(leaf, mesh, map, out var installed) != CapsuleFeatureStatus.Complete)
                return false;
            var closest = workspace.Mesh;
            closest.Reset(installed!, lower, upper, reach);
            if (closest.Enumerate() != CapsuleFeatureStatus.Complete) return false;
            foreach (var candidate in closest.Candidates)
            {
                int id = candidate.FeatureId;
                var seam = InteriorSeamTangent(installed!, candidate, map, probeMap.Y, workspace);
                if (seam == GeometrySign.Unresolved) return false;
                if (seam == GeometrySign.Positive) continue;
                if (id < installed!.Faces.Length && !leaf.AuthoredFeatureIds.IsEmpty) id = leaf.AuthoredFeatureIds[id];
                if (!Sample(candidate.Axis, candidate.Geometry, candidate.SquaredDistance, queryRadius,
                    id, samples, ref error)) return false;
            }
            return true;
        }

        if (PhysicsLeafGeometry.TryCurved(leaf.Represented, out var kind, out float r, out float half))
        {
            if (kind == SupportCurvedShape.Cylinder)
                return Cylinder(map, lower, upper, queryRadius, r, half, samples, ref error);
            return Round(map, lower, upper, queryRadius.Add(FeatureNumber.Exact(r)), r, half, reach,
                samples, ref error);
        }

        if (leaf.Represented is BoxShape box && leaf.Basis is null &&
            TryVerticalCoordinates(map.Translation, lower, upper, out var x, out var y, out var z, out var extent) &&
            InsideExpandedBox(x, y, z, extent, box.HalfExtents, queryRadius, samples, ref error) is bool inside)
            return inside;

        workspace.Geometry.Reset();
        if (PhysicsLeafGeometry.Polyhedron(leaf, map, workspace.Geometry, out var solid, publishEdges: true) !=
            CapsuleFeatureStatus.Complete)
            return false;
        var pairs = workspace.Polyhedra;
        pairs.Reset(lower, upper, reach);
        if (pairs.Enumerate(solid!) != CapsuleFeatureStatus.Complete) return false;
        foreach (var pair in pairs.Candidates)
        {
            FeaturePoint delta = FeaturePoint.Subtract(pair.Axis, pair.Geometry);
            bool supports = true;
            foreach (var vertex in solid!.Vertices)
            {
                var side = FeaturePoint.Dot(delta, FeaturePoint.Subtract(vertex, pair.Geometry)).Sign;
                if (side == GeometrySign.Positive) { supports = false; break; }
                if (side != GeometrySign.Unresolved) continue;
                if (!workspace.ConvexPredicate.TrySupports(pair, probeMap, halfLength, out supports)) return false;
                break;
            }
            int id = pair.FeatureId;
            if (id < solid!.Faces.Length && !leaf.AuthoredFeatureIds.IsEmpty) id = leaf.AuthoredFeatureIds[id];
            if (supports && !Sample(pair.Axis, pair.Geometry, pair.SquaredDistance, queryRadius,
                id, samples, ref error)) return false;
        }
        return true;
    }

    private static GeometrySign InteriorSeamTangent(CapsuleFeatureMesh mesh, in CapsuleFeatureMeshCandidate candidate,
        in InstalledPoseOperator map, in FeaturePoint axisDirection, JoltContactWorkspace workspace)
    {
        int stratum = candidate.FeatureId - mesh.Faces.Length;
        if (stratum < 0 || candidate.Kind != CapsuleFeatureKind.FaceInterior) return GeometrySign.Zero;
        bool isEdge = stratum < mesh.Edges.Length;
        int face = isEdge ? mesh.Edges[stratum].FirstFace
            : mesh.VertexFaces[stratum - mesh.Edges.Length][0];
        // An interior seam has a full planar neighborhood, so a lateral witness cannot be a minimum.
        var normal = mesh.Normals[face];
        if (candidate.IsSegmentInteriorPair)
        {
            // The admitted edge lies in the face. At a strict interior minimum its independent
            // direction and the axis span that plane exactly when the axis is tangent too.
            var side = FeaturePoint.Dot(axisDirection, normal).Sign;
            if (side == GeometrySign.Unresolved)
                side = workspace.SeamPredicate.AxisAgainstFace(mesh, face, map, axisDirection);
            return side == GeometrySign.Negative ? GeometrySign.Positive : side;
        }

        var offset = FeaturePoint.Subtract(candidate.Axis, candidate.Geometry);
        var tangent = FeaturePoint.Cross(offset, normal);
        GeometrySign sign = FeaturePoint.Dot(tangent, tangent).Sign;
        if (sign != GeometrySign.Unresolved || !isEdge) return sign;

        var edge = mesh.Edges[stratum];
        var direction = mesh.EdgeDirection(edge.A, edge.B);
        // Cross-multiply the edge projection so a non-dyadic parameter cannot obscure exact perpendicularity.
        var fromStart = FeaturePoint.Subtract(candidate.Axis, mesh.Vertices[edge.A]);
        FeatureNumber denominator = FeaturePoint.Dot(direction, direction);
        if (denominator.Sign != GeometrySign.Positive) return GeometrySign.Unresolved;
        FeatureNumber numerator = FeaturePoint.Dot(fromStart, direction);
        var scaledOffset = FeaturePoint.Subtract(FeaturePoint.Scale(fromStart, denominator, exactZeroProducts: true),
            FeaturePoint.Scale(direction, numerator, exactZeroProducts: true));
        tangent = FeaturePoint.Cross(scaledOffset, normal, exactZeroProducts: true);
        return FeaturePoint.Dot(tangent, tangent).Sign;
    }

    private static bool? InsideExpandedBox(FeatureNumber x, FeatureNumber y, FeatureNumber z, FeatureNumber extent,
        Vector3 half, FeatureNumber radius, List<PhysicsContactSample> samples, ref float error)
    {
        FeatureNumber hx = FeatureNumber.Exact(half.X), hy = FeatureNumber.Exact(half.Y).Add(extent);
        FeatureNumber hz = FeatureNumber.Exact(half.Z);
        ReadOnlySpan<FeatureNumber> gaps =
        [
            hx.Add(x), hx.Subtract(x), hy.Add(y), hy.Subtract(y), hz.Add(z), hz.Subtract(z),
        ];
        FeatureNumber nearest = gaps[0];
        foreach (var gap in gaps)
        {
            if (gap.Sign == GeometrySign.Negative) return null;
            var order = gap.Compare(nearest);
            if (order == GeometrySign.Unresolved) return false;
            if (order == GeometrySign.Negative) nearest = gap;
        }
        ReadOnlySpan<Vector3> normals =
            [-Vector3.UnitX, Vector3.UnitX, -Vector3.UnitY, Vector3.UnitY, -Vector3.UnitZ, Vector3.UnitZ];
        for (int i = 0; i < gaps.Length; i++)
            if (gaps[i].Compare(nearest) == GeometrySign.Zero &&
                !SampleDepth(radius.Bounds.Add(nearest.Bounds), normals[i], i, samples, ref error)) return false;
        return true;
    }

    private static bool Cylinder(in InstalledPoseOperator map, FeaturePoint lower, FeaturePoint upper,
        FeatureNumber radius, float cylinderRadius, float half, List<PhysicsContactSample> samples, ref float error)
    {
        if (!map.IsExactlyRigid || !map.Y.SameExact(FeaturePoint.Exact(Vector3.UnitY)) ||
            !TryVerticalCoordinates(map.Translation, lower, upper, out var x, out var y, out var z, out var extent))
            return false;
        FeatureNumber radial = Root(x.Multiply(x).Add(z.Multiply(z)));
        FeatureNumber vertical = y.Sign == GeometrySign.Negative ? y.Negate() : y;
        FeatureNumber side = radial.Subtract(FeatureNumber.Exact(cylinderRadius));
        FeatureNumber cap = vertical.Subtract(FeatureNumber.Exact(half).Add(extent));
        var sideSign = side.Sign;
        var capSign = cap.Sign;
        if (sideSign == GeometrySign.Unresolved || capSign == GeometrySign.Unresolved || y.Sign == GeometrySign.Unresolved)
            return false;

        var facing = y.Sign == GeometrySign.Negative ? -Vector3.UnitY : Vector3.UnitY;
        int capId = y.Sign == GeometrySign.Negative ? 1 : 2;
        if (sideSign == GeometrySign.Positive && capSign == GeometrySign.Positive)
        {
            FeatureNumber ratio = side.Divide(radial);
            var point = new FeaturePoint(x.Multiply(ratio), y.Sign == GeometrySign.Negative ? cap.Negate() : cap,
                z.Multiply(ratio));
            return Sample(point, FeaturePoint.Exact(Vector3.Zero),
                side.Multiply(side).Add(cap.Multiply(cap)), radius, capId, samples, ref error);
        }
        var order = side.Compare(cap);
        if (order == GeometrySign.Unresolved) return false;
        if (order is GeometrySign.Positive or GeometrySign.Zero)
        {
            if (radial.Sign != GeometrySign.Positive) return false;
            Vector3 normal = Vector3.Normalize(new((float)Middle(x.Divide(radial).Bounds), 0,
                (float)Middle(z.Divide(radial).Bounds)));
            if (!SampleDepth(radius.Bounds.Subtract(side.Bounds), normal, 0, samples, ref error)) return false;
        }
        if (order is GeometrySign.Negative or GeometrySign.Zero)
        {
            var depth = radius.Bounds.Subtract(cap.Bounds);
            if (!SampleDepth(depth, facing, capId, samples, ref error)) return false;
            if (y.Sign == GeometrySign.Zero && !SampleDepth(depth, -facing, 1, samples, ref error)) return false;
        }
        return true;
    }

    private static FeatureNumber Root(FeatureNumber squared)
    {
        if (squared.IsExact)
        {
            double root = Math.Sqrt(squared.Value);
            if (BoundedGeometryArithmetic.CompareProducts(root, root, squared.Value, 1) == GeometrySign.Zero)
                return FeatureNumber.Exact(root);
        }
        return FeatureNumber.Enclosed(squared.Bounds.Sqrt());
    }

    private static bool TryVerticalCoordinates(FeaturePoint center, FeaturePoint lower, FeaturePoint upper,
        out FeatureNumber x, out FeatureNumber y, out FeatureNumber z, out FeatureNumber extent)
    {
        x = lower.X.Subtract(center.X);
        y = lower.Y.Add(upper.Y).Multiply(FeatureNumber.Exact(0.5)).Subtract(center.Y);
        z = lower.Z.Subtract(center.Z);
        extent = upper.Y.Subtract(lower.Y).Multiply(FeatureNumber.Exact(0.5));
        return lower.X.Compare(upper.X) == GeometrySign.Zero && lower.Z.Compare(upper.Z) == GeometrySign.Zero &&
            extent.Sign is GeometrySign.Positive or GeometrySign.Zero && x.IsResolved && y.IsResolved && z.IsResolved;
    }

    private static bool Round(in InstalledPoseOperator map, FeaturePoint lower, FeaturePoint upper,
        FeatureNumber radius, float mapRadius, float half, FeatureNumber reach, List<PhysicsContactSample> samples, ref float error)
    {
        var a = map.Point(new(0, -half, 0), exactZeroProducts: true);
        var b = map.Point(new(0, half, 0), exactZeroProducts: true);
        if (!a.IsResolved || !b.IsResolved || lower.X.Compare(upper.X) != GeometrySign.Zero || lower.Z.Compare(upper.Z) != GeometrySign.Zero ||
            a.X.Compare(b.X) != GeometrySign.Zero || a.Z.Compare(b.Z) != GeometrySign.Zero ||
            lower.Y.Compare(upper.Y) is GeometrySign.Positive or GeometrySign.Unresolved ||
            a.Y.Compare(b.Y) is GeometrySign.Positive or GeometrySign.Unresolved) return false;

        var left = lower.Y.Compare(b.Y);
        var right = upper.Y.Compare(a.Y);
        if (left == GeometrySign.Unresolved || right == GeometrySign.Unresolved) return false;
        FeaturePoint query = left == GeometrySign.Positive ? lower :
            right == GeometrySign.Negative ? upper : new(lower.X, OverlapHeight(), lower.Z);
        FeaturePoint target = left == GeometrySign.Positive ? b :
            right == GeometrySign.Negative ? a : new(a.X, query.Y, a.Z);
        FeaturePoint delta = FeaturePoint.Subtract(query, target);
        FeatureNumber squared = FeaturePoint.Dot(delta, delta);
        FeatureNumber cutoff = reach.Add(FeatureNumber.Exact(mapRadius));
        if (!squared.IsResolved || !cutoff.IsResolved) return false;
        if (squared.Compare(cutoff.Multiply(cutoff)) == GeometrySign.Positive) return true;
        return Sample(query, target, squared, radius, 0, samples, ref error);

        FeatureNumber OverlapHeight() => lower.Y.Compare(a.Y) == GeometrySign.Positive ? lower.Y : a.Y;
    }

    private static double Middle(GeometryInterval interval) => (interval.Lower + interval.Upper) * 0.5;

    private static bool Sample(FeaturePoint axis, FeaturePoint point, FeatureNumber squared, FeatureNumber radius,
        int id, List<PhysicsContactSample> samples, ref float error)
    {
        var distance = squared.Bounds.Sqrt();
        if (!distance.IsResolved || distance.Lower <= 0) return false;
        GeometryVector delta = FeaturePoint.Subtract(axis, point).Bounds;
        GeometryInterval x = delta.X.Divide(distance), y = delta.Y.Divide(distance), z = delta.Z.Divide(distance);
        if (!x.IsResolved || !y.IsResolved || !z.IsResolved ||
            x.Upper - x.Lower > 0.00001 || y.Upper - y.Lower > 0.00001 || z.Upper - z.Lower > 0.00001)
            return false;
        Vector3 normal = Vector3.Normalize(new Vector3((float)Middle(x), (float)Middle(y), (float)Middle(z)));
        return SampleDepth(radius.Bounds.Subtract(distance), normal, id, samples, ref error);
    }

    private static bool SampleDepth(GeometryInterval depth, Vector3 normal, int id,
        List<PhysicsContactSample> samples, ref float error)
    {
        if (!depth.IsResolved) return false;
        float signedDepth = (float)Middle(depth);
        double depthError = Math.Max(signedDepth - depth.Lower, depth.Upper - signedDepth);
        if (!double.IsFinite(depthError) || depthError > CapsuleContactProof.MaximumErrorMetres) return false;
        float bound = (float)depthError;
        if (bound < depthError) bound = FloatUlp.Up(bound);
        error = MathF.Max(error, bound);
        samples.Add(new(normal, signedDepth, id));
        return true;
    }
}

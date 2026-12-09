using System;
using KhaozEngine.Physics;

namespace KhaozEngine.Physics.Geometry;

/// <summary>Selected finite minimum and atomic publication. All geometry, ordering, band and rounding
/// gates finish in private scratch before the caller's incident-face destination is touched.</summary>
internal static class CapsuleFeatureGeometryQuery
{
    internal static CapsuleFeatureResult Query(CapsuleFeaturePolyhedron[] leaves, IPhysicsWorld receiver,
        IPhysicsQueryLease lease, StaticHandle target, CapsuleShape capsule, Pose pose,
        float maximumSeparationMetres, Span<CapsuleIncidentFace> destination, out int authoredFeature,
        AuthoredSupportOutput authored)
    {
        var evaluation = Evaluate(leaves, target, capsule, pose, maximumSeparationMetres, destination.Length, authored);
        return Publish(evaluation, receiver, lease, destination, out authoredFeature, authored);
    }

    internal static CapsuleFeatureEvaluation Evaluate(ReadOnlySpan<CapsuleFeaturePolyhedron> leaves, StaticHandle target,
        CapsuleShape capsule, Pose pose, float maximumSeparationMetres, int faceCapacity, AuthoredSupportOutput authored,
        CapsuleFeatureWorkspace? workspace = null)
    {
        FeaturePoint center = FeaturePoint.Exact(pose.Position);
        FeatureNumber half = FeatureNumber.Exact(capsule.Length).Multiply(FeatureNumber.Exact(0.5));
        var lower = new FeaturePoint(center.X, center.Y.Subtract(half), center.Z);
        var upper = new FeaturePoint(center.X, center.Y.Add(half), center.Z);
        if (!lower.Within(2048) || !upper.Within(2048))
            return CapsuleFeatureEvaluation.Refused(CapsuleFeatureStatus.Unresolved);
        FeatureNumber radius = FeatureNumber.Exact(capsule.Radius);
        FeatureNumber band = FeatureNumber.Exact(maximumSeparationMetres);
        var closest = workspace?.Polyhedra ?? new CapsuleFeaturePolyhedraClosest(retainIncidence: true);
        closest.Reset(lower, upper, radius.Add(band));
        foreach (CapsuleFeaturePolyhedron leaf in leaves)
        {
            CapsuleFeatureStatus status = closest.Enumerate(leaf);
            if (status != CapsuleFeatureStatus.Complete) return CapsuleFeatureEvaluation.Refused(status);
        }
        if (closest.Candidates.Count == 0) return CapsuleFeatureEvaluation.Refused(CapsuleFeatureStatus.NoFeature);
        CapsuleFeaturePolyhedronCandidate selected = closest.Candidates[0];
        bool ambiguous = false;
        for (int i = 1; i < closest.Candidates.Count; i++)
        {
            CapsuleFeaturePolyhedronCandidate candidate = closest.Candidates[i];
            GeometrySign order = FeaturePoint.CompareDistances(candidate.Axis, candidate.Geometry,
                selected.Axis, selected.Geometry);
            if (order == GeometrySign.Unresolved) order = candidate.SquaredDistance.Compare(selected.SquaredDistance);
            if (order == GeometrySign.Unresolved) return CapsuleFeatureEvaluation.Refused(CapsuleFeatureStatus.Unresolved);
            if (order == GeometrySign.Negative)
            {
                selected = candidate;
                ambiguous = false;
            }
            else if (order == GeometrySign.Zero)
            {
                bool same = ReferenceEquals(selected.Leaf, candidate.Leaf) && selected.FeatureId == candidate.FeatureId &&
                    selected.Axis.SameExact(candidate.Axis) && selected.Geometry.SameExact(candidate.Geometry);
                if (!same) ambiguous = true;
            }
        }
        if (ambiguous) return CapsuleFeatureEvaluation.Refused(CapsuleFeatureStatus.Ambiguous);

        // Certify the entire closed contact band. In particular a zero band needs exact equality,
        // not an interval overlapping zero. A deeper overlap is deliberately unresolved here.
        FeatureNumber minimumRadius = radius.Subtract(band);
        GeometrySign lowerBand = minimumRadius.IsExact
            ? FeaturePoint.CompareDistanceToRadius(selected.Axis, selected.Geometry, minimumRadius.Value)
            : GeometrySign.Unresolved;
        if (lowerBand == GeometrySign.Unresolved)
            lowerBand = selected.SquaredDistance.Compare(minimumRadius.Multiply(minimumRadius));
        if (lowerBand is not (GeometrySign.Zero or GeometrySign.Positive))
            return CapsuleFeatureEvaluation.Refused(CapsuleFeatureStatus.Unresolved);
        return Evaluate(selected.Leaf.LeafId, selected.FeatureId < selected.Leaf.Faces.Length
            ? selected.Leaf.FaceId(selected.FeatureId) : selected.FeatureId, selected.Kind, selected.Axis, selected.Geometry,
            selected.SquaredDistance, selected.IncidentFaces, selected.Leaf.Normals,
            CapsuleFeatureTopology.MaximumFaces, target, radius, faceCapacity, authored,
            selected.Leaf.AuthoredFaces.Span, selected.Leaf.AuthoredTopology, selected.Leaf.AuthoredId(selected.FeatureId),
            selected.Leaf.AuthoredHullUnresolved, workspace);
    }

    internal static CapsuleFeatureResult Publish(int leafId, int featureId, CapsuleFeatureKind kind,
        FeaturePoint axisPoint, FeaturePoint geometryPoint, FeatureNumber squaredDistance, int[] incidentFaces,
        FeaturePoint[] normals, int faceIdStride, IPhysicsWorld receiver, IPhysicsQueryLease lease,
        StaticHandle target, FeatureNumber radius, Span<CapsuleIncidentFace> destination, out int authoredFeature,
        AuthoredSupportOutput authored, ReadOnlySpan<int> authoredFaces = default,
        AuthoredHullAddresses? authoredTopology = null, int? selectedAddress = null, bool incidentUnproved = false)
    {
        var evaluation = Evaluate(leafId, featureId, kind, axisPoint, geometryPoint, squaredDistance, incidentFaces,
            normals, faceIdStride, target, radius, destination.Length, authored, authoredFaces, authoredTopology,
            selectedAddress, incidentUnproved);
        return Publish(evaluation, receiver, lease, destination, out authoredFeature, authored);
    }

    private static CapsuleFeatureResult Publish(in CapsuleFeatureEvaluation evaluation, IPhysicsWorld receiver,
        IPhysicsQueryLease lease, Span<CapsuleIncidentFace> destination, out int authoredFeature, AuthoredSupportOutput authored)
    {
        authoredFeature = -1;
        var payload = evaluation.Result;
        if (payload.Status != CapsuleFeatureStatus.Complete) return payload;
        var result = CapsuleFeatureResult.Completed(receiver, lease, payload.Target, payload.LeafId, payload.FeatureId,
            payload.Kind, payload.AxisPoint, payload.GeometryPoint, payload.SeparationNormal, payload.SeparationLower,
            payload.SeparationUpper, payload.PositionErrorMetres, payload.NormalError, evaluation.Faces);
        evaluation.CopyTo(destination, out authoredFeature, authored);
        return result;
    }

    internal static CapsuleFeatureEvaluation Evaluate(int leafId, int featureId, CapsuleFeatureKind kind,
        FeaturePoint axisPoint, FeaturePoint geometryPoint, FeatureNumber squaredDistance, int[] incidentFaces,
        FeaturePoint[] normals, int faceIdStride, StaticHandle target, FeatureNumber radius, int faceCapacity,
        AuthoredSupportOutput authored, ReadOnlySpan<int> authoredFaces = default,
        AuthoredHullAddresses? authoredTopology = null, int? selectedAddress = null, bool incidentUnproved = false,
        CapsuleFeatureWorkspace? workspace = null)
    {
        if (!axisPoint.Within(2048) || !geometryPoint.Within(2048))
            return CapsuleFeatureEvaluation.Refused(CapsuleFeatureStatus.Unsupported);
        GeometryVectorOutput axis = GeometryVectorOperations.Publish(axisPoint.Bounds);
        GeometryVectorOutput geometry = GeometryVectorOperations.Publish(geometryPoint.Bounds);
        GeometryVector direction = GeometryVectorOperations.Normalize(FeaturePoint.Subtract(axisPoint, geometryPoint).Bounds);
        GeometryVectorOutput normal = GeometryVectorOperations.Publish(direction);
        if (!axis.IsResolved || !geometry.IsResolved || !normal.IsResolved || !WithinCeiling(axis.Error, 4000) ||
            !WithinCeiling(geometry.Error, 4000) || !WithinCeiling(normal.Error, 100000))
            return CapsuleFeatureEvaluation.Refused(CapsuleFeatureStatus.Unresolved);
        GeometryInterval squared = squaredDistance.Bounds;
        if (!squared.IsResolved || squared.Lower <= 0)
            return CapsuleFeatureEvaluation.Refused(CapsuleFeatureStatus.Unresolved);
        GeometryInterval separation = squared.Sqrt().Subtract(radius.Bounds);
        GeometrySign exactContact = FeaturePoint.CompareDistanceToRadius(axisPoint, geometryPoint, radius.Value);
        if (exactContact == GeometrySign.Zero) separation = GeometryInterval.Exact(0);
        GeometryInterval width = GeometryInterval.Exact(separation.Upper).Subtract(GeometryInterval.Exact(separation.Lower));
        if (!separation.IsResolved || !width.IsResolved || !WithinCeiling(width.Upper, 10000))
            return CapsuleFeatureEvaluation.Refused(CapsuleFeatureStatus.Unresolved);
        int required = incidentFaces.Length;
        if (required is < 1 or > CapsuleFeatureMesh.MaximumIncidentFaces)
            return CapsuleFeatureEvaluation.Refused(CapsuleFeatureStatus.CapacityExceeded, required);
        var scratch = workspace?.Faces ?? new CapsuleIncidentFace[required];
        Span<int> addresses = workspace is null ? stackalloc int[required] : workspace.Addresses.AsSpan(0, required);
        for (int i = 0; i < required; i++)
        {
            int id = incidentFaces[i];
            GeometryVector faceNormal = GeometryVectorOperations.Normalize(normals[id].Bounds);
            GeometryVectorOutput face = GeometryVectorOperations.Publish(faceNormal);
            if (!face.IsResolved || !WithinCeiling(face.Error, 100000))
                return CapsuleFeatureEvaluation.Refused(CapsuleFeatureStatus.Unresolved);
            int slot = leafId * faceIdStride + (authoredFaces.IsEmpty ? id : authoredFaces[id]);
            scratch[i] = new(slot, face.Value, face.Error, kind);
            addresses[i] = authoredTopology is not null ? SupportPolygons.ElementId(leafId, authoredTopology.Feature(id)) :
                incidentUnproved ? -1 : slot;
        }
        if (!authoredFaces.IsEmpty) scratch.AsSpan(0, required).Sort(addresses, FaceOrder.Instance);
        if (faceCapacity < required || !authored.Fits(required))
            return CapsuleFeatureEvaluation.Refused(CapsuleFeatureStatus.CapacityExceeded, required);
        var payload = CapsuleFeatureResult.Unstamped(target, leafId, featureId, kind, axis.Value, geometry.Value,
            normal.Value, separation.Lower, separation.Upper, Math.Max(axis.Error, geometry.Error), normal.Error, required);
        return new(payload, scratch, authored.Requested ? workspace?.Addresses ?? addresses.ToArray() : null, selectedAddress ?? featureId);
    }

    sealed class FaceOrder : System.Collections.Generic.IComparer<CapsuleIncidentFace>
    {
        internal static readonly FaceOrder Instance = new();
        public int Compare(CapsuleIncidentFace x, CapsuleIncidentFace y) => x.FaceId.CompareTo(y.FaceId);
    }

    static bool WithinCeiling(double value, double denominator) =>
        BoundedGeometryArithmetic.CompareProducts(value, denominator, 1, 1)
            is GeometrySign.Negative or GeometrySign.Zero;
}

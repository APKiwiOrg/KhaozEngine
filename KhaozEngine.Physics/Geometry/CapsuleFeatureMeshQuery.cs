using System;
using System.Runtime.InteropServices;
using KhaozEngine.Physics;

namespace KhaozEngine.Physics.Geometry;

/// <summary>One proved closest finite mesh relation, followed by complete witness-incidence and
/// the shared atomic output gates. No scratch prefix is observable on a refusal or exception.</summary>
internal static class CapsuleFeatureMeshQuery
{
    internal static CapsuleFeatureResult Query(CapsuleFeatureMesh mesh, IPhysicsWorld receiver,
        IPhysicsQueryLease lease, StaticHandle target, CapsuleShape capsule, Pose pose,
        float maximumSeparationMetres, Span<CapsuleIncidentFace> destination, out int authoredFeature,
        AuthoredSupportOutput authored)
    {
        var evaluation = Evaluate(mesh, target, capsule, pose, maximumSeparationMetres, destination.Length, authored,
            pruneDominated: false);
        authoredFeature = -1;
        var payload = evaluation.Result;
        if (payload.Status != CapsuleFeatureStatus.Complete) return payload;
        var result = CapsuleFeatureResult.Completed(receiver, lease, payload.Target, payload.LeafId, payload.FeatureId,
            payload.Kind, payload.AxisPoint, payload.GeometryPoint, payload.SeparationNormal, payload.SeparationLower,
            payload.SeparationUpper, payload.PositionErrorMetres, payload.NormalError, evaluation.Faces);
        evaluation.CopyTo(destination, out authoredFeature, authored);
        return result;
    }

    internal static CapsuleFeatureEvaluation Evaluate(CapsuleFeatureMesh mesh, StaticHandle target,
        CapsuleShape capsule, Pose pose, float maximumSeparationMetres, int faceCapacity, AuthoredSupportOutput authored,
        CapsuleFeatureWorkspace? workspace = null, bool pruneDominated = true)
    {
        FeaturePoint center = FeaturePoint.Exact(pose.Position);
        FeatureNumber half = FeatureNumber.Exact(capsule.Length).Multiply(FeatureNumber.Exact(0.5));
        var lower = new FeaturePoint(center.X, center.Y.Subtract(half), center.Z);
        var upper = new FeaturePoint(center.X, center.Y.Add(half), center.Z);
        if (!lower.Within(2048) || !upper.Within(2048))
            return CapsuleFeatureEvaluation.Refused(CapsuleFeatureStatus.Unresolved);
        FeatureNumber radius = FeatureNumber.Exact(capsule.Radius);
        FeatureNumber band = FeatureNumber.Exact(maximumSeparationMetres);
        var closest = workspace?.Mesh ?? new CapsuleFeatureMeshClosest(retainIncidence: true);
        closest.Reset(mesh, lower, upper, radius.Add(band));
        CapsuleFeatureStatus enumerated = closest.Enumerate();
        if (enumerated != CapsuleFeatureStatus.Complete) return CapsuleFeatureEvaluation.Refused(enumerated);
        var candidates = CollectionsMarshal.AsSpan(closest.Candidates);
        CapsuleFeatureStatus reduced = pruneDominated ? SelectClosest(candidates, out var selected)
            : SelectClosestInSourceOrder(candidates, out selected);
        if (reduced != CapsuleFeatureStatus.Complete) return CapsuleFeatureEvaluation.Refused(reduced);
        // A larger vertex fan needs another embedding/cone proof unless its flat interior cycle
        // was proved. Its complete source link alone cannot certify the geometric neighborhood.
        if (selected.FeatureId >= mesh.Faces.Length + mesh.Edges.Length &&
            selected.IncidentFaces.Length > 2 && selected.Kind == CapsuleFeatureKind.Vertex)
            return CapsuleFeatureEvaluation.Refused(CapsuleFeatureStatus.Unresolved);
        CapsuleFeatureStatus incidence = mesh.ProveIncidence(selected.Geometry, selected.IncidentFaces, workspace?.MeshIncidence);
        if (incidence != CapsuleFeatureStatus.Complete) return CapsuleFeatureEvaluation.Refused(incidence);
        FeatureNumber minimumRadius = radius.Subtract(band);
        GeometrySign lowerBand = minimumRadius.IsExact
            ? FeaturePoint.CompareDistanceToRadius(selected.Axis, selected.Geometry, minimumRadius.Value)
            : GeometrySign.Unresolved;
        if (lowerBand == GeometrySign.Unresolved)
            lowerBand = selected.SquaredDistance.Compare(minimumRadius.Multiply(minimumRadius));
        if (lowerBand is not (GeometrySign.Zero or GeometrySign.Positive))
            return CapsuleFeatureEvaluation.Refused(CapsuleFeatureStatus.Unresolved);
        return CapsuleFeatureGeometryQuery.Evaluate(mesh.LeafId, selected.FeatureId < mesh.Faces.Length
            ? mesh.FaceId(selected.FeatureId) : selected.FeatureId, selected.Kind, selected.Axis,
            selected.Geometry, selected.SquaredDistance, selected.IncidentFaces, mesh.Normals,
            CapsuleFeatureMesh.MaximumTriangles, target, radius, faceCapacity, authored,
            mesh.AuthoredFaces.Span, selectedAddress: mesh.AuthoredFeatureId(selected.FeatureId), workspace: workspace);
    }

    internal static CapsuleFeatureStatus SelectClosest(ReadOnlySpan<CapsuleFeatureMeshCandidate> candidates,
        out CapsuleFeatureMeshCandidate selected)
    {
        selected = default;
        if (candidates.IsEmpty) return CapsuleFeatureStatus.NoFeature;
        int best = 0;
        for (int i = 1; i < candidates.Length; i++)
            if (candidates[i].SquaredDistance.Bounds.Upper < candidates[best].SquaredDistance.Bounds.Upper)
                best = i;
        double upper = candidates[best].SquaredDistance.Bounds.Upper;
        for (int i = 0; i < candidates.Length; i++)
        {
            ref readonly var candidate = ref candidates[i];
            if (i != best && candidate.SquaredDistance.Bounds.Lower <= upper &&
                Compare(candidate, candidates[best]) == GeometrySign.Negative)
                best = i;
        }

        selected = candidates[best];
        bool ambiguous = false;
        for (int i = 0; i < candidates.Length; i++)
        {
            ref readonly var candidate = ref candidates[i];
            if (i == best || candidate.SquaredDistance.Bounds.Lower > upper) continue;
            GeometrySign order = Compare(candidate, selected);
            if (order is GeometrySign.Unresolved or GeometrySign.Negative)
                return CapsuleFeatureStatus.Unresolved;
            if (order == GeometrySign.Zero && !SameWitness(candidate, selected)) ambiguous = true;
        }
        return ambiguous ? CapsuleFeatureStatus.Ambiguous : CapsuleFeatureStatus.Complete;
    }

    private static CapsuleFeatureStatus SelectClosestInSourceOrder(ReadOnlySpan<CapsuleFeatureMeshCandidate> candidates,
        out CapsuleFeatureMeshCandidate selected)
    {
        selected = default;
        if (candidates.IsEmpty) return CapsuleFeatureStatus.NoFeature;
        selected = candidates[0];
        bool ambiguous = false;
        foreach (ref readonly var candidate in candidates[1..])
        {
            GeometrySign order = Compare(candidate, selected);
            if (order == GeometrySign.Unresolved) return CapsuleFeatureStatus.Unresolved;
            if (order == GeometrySign.Negative)
            {
                selected = candidate;
                ambiguous = false;
            }
            else if (order == GeometrySign.Zero && !SameWitness(candidate, selected))
                ambiguous = true;
        }
        return ambiguous ? CapsuleFeatureStatus.Ambiguous : CapsuleFeatureStatus.Complete;
    }

    private static bool SameWitness(in CapsuleFeatureMeshCandidate candidate, in CapsuleFeatureMeshCandidate selected) =>
        candidate.FeatureId == selected.FeatureId && candidate.Axis.SameExact(selected.Axis) &&
        candidate.Geometry.SameExact(selected.Geometry);

    private static GeometrySign Compare(in CapsuleFeatureMeshCandidate candidate, in CapsuleFeatureMeshCandidate best)
    {
        GeometrySign exact = FeaturePoint.CompareDistances(candidate.Axis, candidate.Geometry, best.Axis, best.Geometry);
        return exact == GeometrySign.Unresolved ? candidate.SquaredDistance.Compare(best.SquaredDistance) : exact;
    }
}

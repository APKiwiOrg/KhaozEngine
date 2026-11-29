using System;
using System.Numerics;

namespace KhaozEngine.Physics.Geometry;

internal readonly record struct ProofPublication(IPhysicsWorld Receiver, IPhysicsQueryLease Lease)
{
    internal bool Matches(long generation) => Lease.GeometryGeneration == generation;
}

internal static partial class PhysicsProofQueries
{
    internal static CapsuleSweepResult SweepCapsuleCertified(PhysicsEvidenceSnapshot? snapshot,
        in PhysicsSelection selection, in CapsuleQueryDimensions capsule, Pose pose, Vector3 displacement,
        Span<int> candidates, CapsuleSweepProofScratch scratch)
    {
        if (snapshot is null || !float.IsFinite(capsule.Radius) || capsule.Radius <= 0 ||
            !float.IsFinite(capsule.Length) || capsule.Length < 0 || pose.Orientation != Quaternion.Identity ||
            !CapsuleSweepAperture.TryCreate(pose.Position, capsule.Radius, capsule.Length * 0.5f, displacement,
                out Vector3 min, out Vector3 max)) return default;
        var aperture = new PhysicsAabb(min, max);
        var result = new CapsuleSweepProofResult(CapsuleSweepProofResult.Length(displacement));
        if (!result.IsResolved ||
            snapshot.Index.Collect(aperture, selection, candidates, out int count) != PhysicsEvidenceStatus.Complete)
            return default;
        foreach (ref readonly var leaf in snapshot.Leaves)
            if (selection.Allows(leaf) && !SupportsSweep(leaf, capsule, pose.Position, displacement))
                return default;
        var work = new CapsuleSweepWork();
        foreach (int index in candidates[..count])
        {
            ref readonly AdmittedColliderLeaf leaf = ref snapshot.Leaves[index];
            if (!result.Add(SweepLeaf(leaf, capsule, pose.Position, displacement, selection.Filter, ref work, scratch)))
                return default;
        }
        return result.Publish();
    }

    static bool SupportsSweep(in AdmittedColliderLeaf leaf, in CapsuleQueryDimensions capsule, Vector3 centre, Vector3 delta)
    {
        if (leaf.ErrorMetres != 0 && (leaf.SweepError is null || leaf.Represented is SnapshotMeshShape)) return false;
        if (IdentityBox(leaf)) return true;
        if (!CapsuleGeneralSweepPolicy.ContainsQuery(centre, capsule.Radius, capsule.Length * 0.5f, delta) ||
            !PhysicsLeafGeometry.TryMap(leaf, out _)) return false;
        return leaf.Represented is not SnapshotHullShape { FaceCount: 0 };
    }

    static bool IdentityBox(in AdmittedColliderLeaf leaf) =>
        leaf.Represented is BoxShape && leaf.Pose.Orientation == Quaternion.Identity &&
        leaf.Basis is null && leaf.ExactMap is null && leaf.ErrorMetres == 0;

    static CapsuleSweepResult SweepLeaf(in AdmittedColliderLeaf leaf, in CapsuleQueryDimensions capsule,
        Vector3 centre, Vector3 delta, QueryFilter filter, ref CapsuleSweepWork work, CapsuleSweepProofScratch scratch)
    {
        float half = capsule.Length * 0.5f;
        const float maximum = CapsuleGeneralSweepPolicy.MaximumErrorMetres;
        if (leaf.Represented is BoxShape box && IdentityBox(leaf))
            return work.Primitive() ? CapsuleBoxSweepProof.Sweep(leaf.Pose.Position, box.HalfExtents, centre,
                capsule.Radius, half, delta, maximum, CapsuleBoxFractionSweepProof.MaximumCells) : default;
        if (!PhysicsLeafGeometry.TryMap(leaf, out var map)) return default;
        if (leaf.Represented is SnapshotMeshShape mesh)
        {
            var result = new CapsuleSweepProofResult(CapsuleSweepProofResult.Length(delta));
            for (int i = 0; i < mesh.Indices.Length; i += 3)
            {
                var topology = scratch.Triangle;
                topology.SetTriangle(mesh.Vertices[mesh.Indices[i]], mesh.Vertices[mesh.Indices[i + 1]], mesh.Vertices[mesh.Indices[i + 2]]);
                var triangle = new InstalledSweepLeaf(topology, leaf.Pose, map);
                if (!result.Add(CapsuleTriangleProof.Sweep(triangle, null, 0, centre,
                    capsule.Radius, half, delta, filter, maximum, ref work, scratch))) return default;
            }
            return result.Publish();
        }
        if (!PhysicsLeafGeometry.TryTopology(leaf, map, out var solid)) return default;
        var represented = new InstalledSweepLeaf(solid, leaf.Pose, map, leaf.Pose, Pose.Identity, leaf.SweepSample, leaf.SweepError, leaf.ErrorMetres);
        return CapsuleLeafSweepProof.SweepLeaf(represented, capsule, centre, delta, ref work, scratch);
    }

    internal static CapsuleContactResult QueryCapsuleContacts(PhysicsEvidenceSnapshot? snapshot,
        in PhysicsSelection selection, in CapsuleQueryDimensions capsule, Pose pose, float maximumSeparationMetres,
        ReadOnlySpan<PhysicsLeafContacts> source, float certifiedErrorMetres, Span<CapsuleContact> destination,
        Span<int> candidates, CapsuleContactProof scratch)
    {
        if (snapshot is null || !float.IsFinite(maximumSeparationMetres) || maximumSeparationMetres < 0 ||
            !float.IsFinite(certifiedErrorMetres) || certifiedErrorMetres < 0 ||
            certifiedErrorMetres > CapsuleContactProof.MaximumErrorMetres ||
            !TryContactBounds(capsule, pose, maximumSeparationMetres, out var bounds) ||
            snapshot.Index.Collect(bounds, selection, candidates, out int count) != PhysicsEvidenceStatus.Complete ||
            source.Length != count) return CapsuleContactProof.Uncertified();

        scratch.Reset();
        float margin = maximumSeparationMetres + certifiedErrorMetres;
        int remainingSamples = CapsuleContactProof.MaximumSourceSamples;
        for (int i = 0; i < count; i++)
        {
            ref readonly var leaf = ref snapshot.Leaves[candidates[i]];
            var samples = source[i];
            var contacts = samples.Samples.Span;
            if (samples.Generation != selection.Generation || samples.Leaf != leaf.Key ||
                certifiedErrorMetres < leaf.ErrorMetres || contacts.Length > remainingSamples)
                return CapsuleContactProof.Uncertified();
            remainingSamples -= contacts.Length;
            foreach (ref readonly var sample in contacts)
                if (!scratch.Add(leaf.LogicalBodyId, leaf.Dynamic, leaf.LeafId, sample, margin))
                    return CapsuleContactProof.Uncertified();
        }
        return scratch.Publish(destination, count == 0 ? 0 : certifiedErrorMetres);
    }

    internal static bool TryContactBounds(in CapsuleQueryDimensions capsule, Pose pose, float separation,
        out PhysicsAabb bounds)
    {
        bounds = default;
        if (!float.IsFinite(capsule.Radius) || capsule.Radius <= 0 ||
            !float.IsFinite(capsule.Length) || capsule.Length < 0 || !float.IsFinite(separation) || separation < 0 ||
            !RepresentedGeometryTransforms.QuaternionNormWithinBand(pose.Orientation)) return false;
        RepresentedGeometryTransforms.QuaternionCoefficients(pose.Orientation, out _, out var axis, out _);
        GeometryInterval half = GeometryInterval.Exact(capsule.Length * 0.5);
        GeometryInterval padding = GeometryInterval.Exact(capsule.Radius).Add(GeometryInterval.Exact(separation))
            .Add(GeometryInterval.Exact(CapsuleContactProof.MaximumErrorMetres));
        GeometryInterval x = Component(pose.Position.X, axis.X), y = Component(pose.Position.Y, axis.Y);
        GeometryInterval z = Component(pose.Position.Z, axis.Z);
        if (!x.IsResolved || !y.IsResolved || !z.IsResolved) return false;
        bounds = new(new(FloatUlp.Down((float)x.Lower), FloatUlp.Down((float)y.Lower), FloatUlp.Down((float)z.Lower)),
            new(FloatUlp.Up((float)x.Upper), FloatUlp.Up((float)y.Upper), FloatUlp.Up((float)z.Upper)));
        return bounds.IsValid;

        GeometryInterval Component(float center, GeometryInterval direction)
        {
            GeometryInterval scaled = direction.Multiply(half);
            double extent = Math.Max(Math.Abs(scaled.Lower), Math.Abs(scaled.Upper));
            return scaled.IsResolved
                ? GeometryInterval.Exact(center).Add(GeometryInterval.Enclose(-extent, extent))
                    .Add(GeometryInterval.Enclose(-padding.Upper, padding.Upper))
                : default;
        }
    }
}

internal struct CapsuleSweepProofResult(double length)
{
    internal static double Length(Vector3 displacement) => Math.Sqrt((double)displacement.X * displacement.X +
        (double)displacement.Y * displacement.Y + (double)displacement.Z * displacement.Z);
    bool _hit;
    float _lower = float.PositiveInfinity, _upper = float.PositiveInfinity, _error;
    internal bool IsResolved => float.IsFinite((float)length);

    internal bool Add(in CapsuleSweepResult leaf)
    {
        if (!leaf.IsComplete || leaf.CertifiedErrorMetres > CapsuleGeneralSweepPolicy.MaximumErrorMetres) return false;
        _error = MathF.Max(_error, leaf.CertifiedErrorMetres);
        if (leaf.Status == CapsuleSweepStatus.Clear) return leaf.ClearThroughDistance == (float)length;
        if (leaf.ImpactDistance is not float impact || impact > length || leaf.ClearThroughDistance > length) return false;
        _hit = true;
        _lower = MathF.Min(_lower, leaf.ClearThroughDistance);
        _upper = MathF.Min(_upper, impact);
        return true;
    }

    internal CapsuleSweepResult Publish() => _hit ? new(CapsuleSweepStatus.Hit, _lower, _upper, _error)
        : new(CapsuleSweepStatus.Clear, (float)length, null, _error);
}

using System;
using System.Numerics;

namespace KhaozEngine.Physics.Geometry;

internal static partial class PhysicsProofQueries
{
    internal static CapsuleSweepResult SweepCapsuleCertified(scoped in PhysicsProofInput input,
        in CapsuleQueryDimensions capsule, Pose pose, Vector3 displacement,
        Span<int> candidates, CapsuleSweepProofScratch scratch)
    {
        var work = new CapsuleSweepWork();
        return SweepCapsuleCertified(input, capsule, pose, displacement, candidates, scratch, ref work);
    }

    internal static CapsuleSweepResult SweepCapsuleCertified(scoped in PhysicsProofInput input,
        in CapsuleQueryDimensions capsule, Pose pose, Vector3 displacement,
        Span<int> candidates, CapsuleSweepProofScratch scratch, ref CapsuleSweepWork work)
    {
        if (!input.IsAvailable || !float.IsFinite(capsule.Radius) || capsule.Radius <= 0 ||
            !float.IsFinite(capsule.Length) || capsule.Length < 0 || pose.Orientation != Quaternion.Identity ||
            !CapsuleSweepAperture.TryCreate(pose.Position, capsule.Radius, capsule.Length * 0.5f, displacement,
                out Vector3 min, out Vector3 max)) return default;
        var aperture = new PhysicsAabb(min, max);
        var result = new CapsuleSweepProofResult(CapsuleSweepProofResult.Length(displacement));
        if (!result.IsResolved ||
            input.Collect(aperture, candidates, out int count) != PhysicsEvidenceStatus.Complete)
            return default;
        foreach (ref readonly var leaf in input.Leaves)
            if (input.Allows(leaf) && !SupportsSweep(leaf, capsule, pose.Position, displacement))
                return default;
        foreach (int index in candidates[..count])
        {
            ref readonly AdmittedColliderLeaf leaf = ref input.Leaves[index];
            if (!result.Add(SweepLeaf(leaf, capsule, pose.Position, displacement, input.Filter, ref work, scratch)))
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
        if (!PhysicsLeafGeometry.TryTopology(leaf, map, scratch, out var solid)) return default;
        var represented = new InstalledSweepLeaf(solid, leaf.Pose, map, leaf.Pose, Pose.Identity, leaf.SweepSample, leaf.SweepError, leaf.ErrorMetres);
        return CapsuleLeafSweepProof.SweepLeaf(represented, capsule, centre, delta, ref work, scratch);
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

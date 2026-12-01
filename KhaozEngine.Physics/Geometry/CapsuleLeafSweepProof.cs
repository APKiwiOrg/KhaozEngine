using System.Numerics;

namespace KhaozEngine.Physics.Geometry;

internal static class CapsuleLeafSweepProof
{
    internal static CapsuleSweepResult SweepLeaf(in InstalledSweepLeaf leaf, in CapsuleQueryDimensions capsule,
        Vector3 centre, Vector3 displacement, ref CapsuleSweepWork work, CapsuleSweepProofScratch scratch)
    {
        if (leaf.Geometry.IsRound) return CapsuleRoundSweep.Sweep(leaf, centre, capsule, displacement, ref work, scratch);
        if (leaf.Geometry.Curved == SupportCurvedShape.Cylinder)
            return CapsuleCylinderSweep.Sweep(leaf, centre, capsule, displacement, ref work, scratch);
        return CapsuleConvexSweep.Sweep(leaf, centre, capsule.Radius, capsule.Length * 0.5f, displacement,
            CapsuleGeneralSweepPolicy.MaximumErrorMetres, ref work, scratch);
    }
}

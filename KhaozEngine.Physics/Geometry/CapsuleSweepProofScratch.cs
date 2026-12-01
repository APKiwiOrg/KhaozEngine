namespace KhaozEngine.Physics.Geometry;

/// <summary>One inactive-or-loaned query workspace. No topology is copied into it.</summary>
internal class CapsuleSweepProofScratch
{
    internal RepresentedSweepTopology Triangle { get; } = new(System.Numerics.Vector3.Zero, System.Numerics.Vector3.Zero, System.Numerics.Vector3.Zero);
    internal SweepExactWorkspace Exact { get; } = new();
    internal SweepLinear[] Eligibility { get; } = new SweepLinear[CapsuleGeneralSweepPolicy.MaximumFaces];
}

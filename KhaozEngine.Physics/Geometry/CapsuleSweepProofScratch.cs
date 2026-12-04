using System.Numerics;

namespace KhaozEngine.Physics.Geometry;

/// <summary>One sweep workspace with reusable primitive topology and exact predicate storage.</summary>
internal class CapsuleSweepProofScratch
{
    private RepresentedSweepTopology? _box;

    internal RepresentedSweepTopology Triangle { get; } = new(System.Numerics.Vector3.Zero, System.Numerics.Vector3.Zero, System.Numerics.Vector3.Zero);
    internal SweepExactWorkspace Exact { get; } = new();
    internal SweepLinear[] Eligibility { get; } = new SweepLinear[CapsuleGeneralSweepPolicy.MaximumFaces];

    internal RepresentedSweepTopology PrepareBox(Vector3 half)
    {
        if (_box is null) return _box = new(half);
        _box.SetBox(half);
        return _box;
    }
}

namespace KhaozEngine.Physics.Bepu;

internal sealed class CapsuleSweepScratch : CapsuleSweepProofScratch
{
    internal int[] MeshPending { get; } = new int[CapsuleGeneralSweepPolicy.MaximumPending];
    internal InstalledMeshSweepTriangle MeshTriangle { get; } = new();
    internal InstalledSweepLeaf[] Pending { get; } = new InstalledSweepLeaf[CapsuleGeneralSweepPolicy.MaximumChildren];
}

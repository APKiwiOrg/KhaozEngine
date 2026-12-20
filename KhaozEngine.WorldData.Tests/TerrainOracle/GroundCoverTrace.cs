namespace KhaozEngine.Tests.WorldData.TerrainOracle;
internal readonly record struct GroundCoverCandidate
{
    readonly int _seed;

    internal GroundCoverCandidate(int x, int z, int seed, float spacing)
    {
        X = x;
        Z = z;
        _seed = seed;
        JitterX = GroundCoverCandidateEvaluator.Channel(x, z, seed, GroundCoverCandidateEvaluator.JitterXChannel);
        JitterZ = GroundCoverCandidateEvaluator.Channel(x, z, seed, GroundCoverCandidateEvaluator.JitterZChannel);
        WorldX = (x + JitterX - 0.5f) * spacing;
        WorldZ = (z + JitterZ - 0.5f) * spacing;
    }
    public int X { get; }
    public int Z { get; }
    public float WorldX { get; }
    public float WorldZ { get; }
    public float JitterX { get; }
    public float JitterZ { get; }
    public float DensityPick => Read(GroundCoverCandidateEvaluator.DensityChannel);
    public float ModelPick => Read(GroundCoverCandidateEvaluator.ModelChannel);
    public float ScalePick => Read(GroundCoverCandidateEvaluator.ScaleChannel);
    public float YawPick => Read(GroundCoverCandidateEvaluator.YawChannel);
    public float Rank => Read(GroundCoverCandidateEvaluator.RankChannel);

    float Read(int channel) => GroundCoverCandidateEvaluator.Channel(X, Z, _seed, channel);
}
internal readonly record struct GroundCoverSurfaceInput(GroundCoverSample? Sample);
internal enum GroundCoverDecisionKind
{
    OutsideArea,
    OutsideSurface,
    ZeroDensity,
    DensityRejected,
    Accepted,
}
internal readonly record struct GroundCoverDecision(
    GroundCoverCandidate Candidate,
    GroundCoverDecisionKind Kind,
    GroundCoverSample? Sample,
    GroundCoverInstance? Instance,
    float Scale,
    float YawRadians);

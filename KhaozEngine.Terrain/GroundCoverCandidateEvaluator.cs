using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Native;

namespace KhaozEngine.Terrain;

/// <summary>Evaluates single ground-cover lattice addresses with settings copied and validated once by
/// <see cref="GroundCoverDistribution.Prepare"/>. It applies no area clipping, so a caller can own a lattice
/// address wherever its jittered point lands. <see cref="GroundCoverDistribution.Generate"/> and
/// <see cref="GroundCoverDistribution.GenerateTraced"/> share this arithmetic kernel.</summary>
public sealed class GroundCoverCandidateEvaluator
{
    internal const int DensityChannel = 2;
    internal const int ModelChannel = 3;
    internal const int ScaleChannel = 4;
    internal const int YawChannel = 5;
    internal const int RankChannel = 6;

    /// <summary>Per-thread hash counts indexed by channel, a test hook. Null, the default, counts nothing.</summary>
    [ThreadStatic] internal static long[]? HashCounts;

    readonly GroundCoverModel[] _models;
    readonly float _totalWeight;
    readonly float[] _modelWeights;

    internal GroundCoverCandidateEvaluator(GroundCoverSettings settings, float totalWeight)
    {
        Seed = settings.Seed;
        Spacing = settings.Spacing;
        ScaleMin = settings.ScaleMin;
        ScaleMax = settings.ScaleMax;
        RootOffset = settings.RootOffset;
        _models = (GroundCoverModel[])settings.Models.Clone();
        _modelWeights = Array.ConvertAll(_models, static model => model.Weight);
        Models = Array.AsReadOnly(_models);
        _totalWeight = totalWeight;
    }

    /// <summary>Content seed mixed into every channel.</summary>
    internal int Seed { get; }
    /// <summary>World-space distance between lattice addresses.</summary>
    internal float Spacing { get; }
    /// <summary>Smallest uniform instance scale.</summary>
    internal float ScaleMin { get; }
    /// <summary>Largest uniform instance scale.</summary>
    internal float ScaleMax { get; }
    /// <summary>Distance along the sampled normal from the surface to the model root.</summary>
    internal float RootOffset { get; }
    /// <summary>Weighted models in their pick order.</summary>
    internal IReadOnlyList<GroundCoverModel> Models { get; }

    /// <summary>The candidate at one lattice address. Channels beyond the jitter pair are hashed when read.</summary>
    public GroundCoverCandidate Candidate(int x, int z) => new(x, z, Seed, Spacing);

    /// <summary>Decides one lattice address over the caller's surface, calling it exactly once. A surface that
    /// cannot answer throws to the caller rather than reporting a sample.</summary>
    public GroundCoverDecision Evaluate(int x, int z, Func<GroundCoverCandidate, GroundCoverSurfaceInput> surface)
    {
        ArgumentNullException.ThrowIfNull(surface);
        GroundCoverCandidate candidate = Candidate(x, z);
        return Decide(candidate, surface(candidate));
    }

    internal static GroundCoverDecision OutsideArea(in GroundCoverCandidate candidate) => new(candidate,
        GroundCoverDecisionKind.OutsideArea, null, null, 0f, 0f);

    internal GroundCoverDecision Decide(in GroundCoverCandidate candidate, GroundCoverSurfaceInput input)
    {
        var decision = TerrainNativeCover.Decide(this, _modelWeights, _totalWeight, candidate, input.Sample);
        var kind = (GroundCoverDecisionKind)decision.kind;
        if (kind != GroundCoverDecisionKind.Accepted)
            return new(candidate, kind, input.Sample, null, 0f, 0f);

        Vector3 position = TerrainNativeView.ToManaged(decision.position);
        Vector3 normal = TerrainNativeView.ToManaged(decision.normal);
        Matrix4x4 transform = SurfaceTransform(position, normal, decision.scale, decision.yaw);
        var instance = new GroundCoverInstance(_models[(int)decision.model_index].Id, position, transform, decision.rank);
        return new(candidate, kind, input.Sample, instance, decision.scale, decision.yaw);
    }

    static Matrix4x4 SurfaceTransform(Vector3 position, Vector3 normal, float scale, float yaw)
    {
        Vector3 reference = MathF.Abs(normal.Y) > 0.999f ? Vector3.UnitZ : Vector3.UnitY;
        Vector3 right = Vector3.Normalize(Vector3.Cross(reference, normal));
        Vector3 forward = Vector3.Normalize(Vector3.Cross(right, normal));
        var alignment = new Matrix4x4(
            right.X, right.Y, right.Z, 0f,
            normal.X, normal.Y, normal.Z, 0f,
            forward.X, forward.Y, forward.Z, 0f,
            0f, 0f, 0f, 1f);
        // Matrix4x4.CreateRotationY with portable sine and cosine, so every system draws the same plant.
        float sin = PortableMath.Sin(yaw), cos = PortableMath.Cos(yaw);
        var turn = new Matrix4x4(
            cos, 0f, -sin, 0f,
            0f, 1f, 0f, 0f,
            sin, 0f, cos, 0f,
            0f, 0f, 0f, 1f);
        return FusedProduct(FusedProduct(FusedProduct(Matrix4x4.CreateScale(scale), turn), alignment), Matrix4x4.CreateTranslation(position));
    }

    // Operator * fuses these sums only where the processor can, cover_transform.cpp does it everywhere.
    static Matrix4x4 FusedProduct(in Matrix4x4 left, in Matrix4x4 right) => Matrix4x4.Create(
        FusedRow(left.X, right), FusedRow(left.Y, right), FusedRow(left.Z, right), FusedRow(left.W, right));

    static Vector4 FusedRow(Vector4 row, in Matrix4x4 right)
    {
        Vector4 sum = right.X * row.X;
        sum = Vector4.FusedMultiplyAdd(right.Y, new Vector4(row.Y), sum);
        sum = Vector4.FusedMultiplyAdd(right.Z, new Vector4(row.Z), sum);
        return Vector4.FusedMultiplyAdd(right.W, new Vector4(row.W), sum);
    }

    internal static void CountChannels(uint mask)
    {
        if (HashCounts is not { } counts)
            return;

        while (mask != 0)
        {
            counts[BitOperations.TrailingZeroCount(mask)]++;
            mask &= mask - 1;
        }
    }
}

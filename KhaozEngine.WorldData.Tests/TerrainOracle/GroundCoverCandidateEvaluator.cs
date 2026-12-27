using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Native;

namespace KhaozEngine.Tests.WorldData.TerrainOracle;
internal sealed class GroundCoverCandidateEvaluator
{
    const ulong JitterXSalt = 0x60B7A3D53B14C2A1UL;
    const ulong JitterZSalt = 0x91E10DA5C79E7B1DUL;
    const ulong DensitySalt = 0xD18A40B4F35062C7UL;
    const ulong ModelSalt = 0xA4FBCB9528163E09UL;
    const ulong ScaleSalt = 0x9C3C8D7E5F2A61B4UL;
    const ulong YawSalt = 0x3D17F0A58C6B42E9UL;
    const ulong RankSalt = 0xE2A86149B7D30C5FUL;

    internal const int JitterXChannel = 0;
    internal const int JitterZChannel = 1;
    internal const int DensityChannel = 2;
    internal const int ModelChannel = 3;
    internal const int ScaleChannel = 4;
    internal const int YawChannel = 5;
    internal const int RankChannel = 6;

    readonly GroundCoverModel[] _models;
    readonly float _totalWeight;

    internal GroundCoverCandidateEvaluator(GroundCoverSettings settings, float totalWeight)
    {
        Seed = settings.Seed;
        Spacing = settings.Spacing;
        ScaleMin = settings.ScaleMin;
        ScaleMax = settings.ScaleMax;
        RootOffset = settings.RootOffset;
        _models = (GroundCoverModel[])settings.Models.Clone();
        Models = Array.AsReadOnly(_models);
        _totalWeight = totalWeight;
    }
    internal int Seed { get; }
    internal float Spacing { get; }
    internal float ScaleMin { get; }
    internal float ScaleMax { get; }
    internal float RootOffset { get; }
    internal IReadOnlyList<GroundCoverModel> Models { get; }
    public GroundCoverCandidate Candidate(int x, int z) => new(x, z, Seed, Spacing);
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
        if (input.Sample is not { } sample)
            return new(candidate, GroundCoverDecisionKind.OutsideSurface, null, null, 0f, 0f);

        Vector3 normal = ValidateSample(sample);
        if (sample.Density == 0f)
            return new(candidate, GroundCoverDecisionKind.ZeroDensity, sample, null, 0f, 0f);
        if (candidate.DensityPick >= sample.Density)
            return new(candidate, GroundCoverDecisionKind.DensityRejected, sample, null, 0f, 0f);

        GroundCoverModel model = PickModel(candidate.ModelPick);
        float scale = ScaleMin + candidate.ScalePick * (ScaleMax - ScaleMin);
        float yaw = candidate.YawPick * MathF.Tau;
        Vector3 position = new Vector3(candidate.WorldX, sample.Height, candidate.WorldZ) + normal * RootOffset;
        Matrix4x4 transform = SurfaceTransform(position, normal, scale, yaw);
        var instance = new GroundCoverInstance(model.Id, position, transform, candidate.Rank);
        return new(candidate, GroundCoverDecisionKind.Accepted, sample, instance, scale, yaw);
    }

    static Vector3 ValidateSample(GroundCoverSample sample)
    {
        if (!Finite(sample.Height) || !Finite(sample.Density) || sample.Density < 0f || sample.Density > 1f ||
            !Finite(sample.Normal.X) || !Finite(sample.Normal.Y) || !Finite(sample.Normal.Z) ||
            sample.Normal.Y <= 0f || sample.Normal.LengthSquared() < 1e-12f)
            throw new ArgumentException("Ground cover surface samples require finite height, upward normal and density from 0 through 1.", nameof(sample));
        return Vector3.Normalize(sample.Normal);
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
        return Fused(Fused(Fused(Matrix4x4.CreateScale(scale), turn), alignment), Matrix4x4.CreateTranslation(position));
    }

    // Operator * fuses these sums only where the processor can, cover_transform.cpp does it everywhere.
    static Matrix4x4 Fused(in Matrix4x4 left, in Matrix4x4 right)
    {
        Matrix4x4 product = default;
        for (int row = 0; row < 4; row++)
            for (int column = 0; column < 4; column++)
            {
                float sum = right[0, column] * left[row, 0];
                for (int term = 1; term < 4; term++)
                    sum = MathF.FusedMultiplyAdd(right[term, column], left[row, term], sum);
                product[row, column] = sum;
            }
        return product;
    }

    GroundCoverModel PickModel(float pick)
    {
        float target = pick * _totalWeight;
        float running = 0f;
        for (int i = 0; i < _models.Length; i++)
        {
            running += _models[i].Weight;
            if (target < running) return _models[i];
        }
        return _models[^1];
    }
    internal static float Channel(int x, int z, int seed, int channel)
    {
        return Hash01(x, z, seed, channel switch
        {
            JitterXChannel => JitterXSalt,
            JitterZChannel => JitterZSalt,
            DensityChannel => DensitySalt,
            ModelChannel => ModelSalt,
            ScaleChannel => ScaleSalt,
            YawChannel => YawSalt,
            RankChannel => RankSalt,
            _ => throw new ArgumentOutOfRangeException(nameof(channel)),
        });
    }

    static float Hash01(int x, int z, int seed, ulong salt)
    {
        unchecked
        {
            ulong key = ((ulong)(uint)x << 32) | (uint)z;
            ulong value = key ^ ((ulong)(uint)seed * 0x9E3779B97F4A7C15UL) ^ salt;
            value = (value ^ (value >> 30)) * 0xBF58476D1CE4E5B9UL;
            value = (value ^ (value >> 27)) * 0x94D049BB133111EBUL;
            value ^= value >> 31;
            return (value >> 40) * (1f / 16_777_216f);
        }
    }

    static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
}

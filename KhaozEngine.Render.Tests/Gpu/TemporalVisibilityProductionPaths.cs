using System;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Tests.Gpu;

/// <summary>Decodes path and signed change from the bundled visibility exports.</summary>
internal sealed class TemporalVisibilityProductionPaths
{
    /// <summary>The path word: the shipped bits, the binade among them, the slow path's reason, the call site reached
    /// and a lock whose bits are zero there, which the call site's first test (R1) gates off.</summary>
    internal const uint Fast = 1, Slow = 2, RangeSkip = 4, Computed = 8, Binade = 16, Edge = 32, Deviation = 64,
        Border = 128, Reached = 256, LockZero = 512;

    /// <summary>The slow path's reason bits, written by the reasons export.</summary>
    internal const uint Reasons = Edge | Deviation | Border;

    /// <summary>The path word one exported pixel carries.</summary>
    internal static uint PathAt(float[] colour, int pixel) => (uint)colour[pixel * 4];

    /// <summary>The signed change one exported pixel carries.</summary>
    internal static float ChangeAt(float[] colour, int pixel) => BitConverter.UInt32BitsToSingle((uint)colour[pixel * 4 + 1]
        | ((uint)colour[pixel * 4 + 2] << 11) | ((uint)colour[pixel * 4 + 3] << 22));

    internal long Pixels, NotReached, GatedByLock, GatedOtherwise, FastPath, SlowPath, SlowEdge, SlowDeviation,
        SlowBorder, SlowBinade, RangeSkips, ChangeComputed, FastComputed, Released, FastReleased, FastNearThresholdAbove,
        FastNearThresholdBelow;

    /// <summary>Pixels the call site reached and gated off before the decision, by the lock or otherwise.</summary>
    internal long Gated => GatedByLock + GatedOtherwise;

    /// <summary>Fast-path pixels that neither skipped by range nor computed a change: no accepted texel either side.</summary>
    internal long FastWithoutChange => FastPath - RangeSkips - FastComputed;

    /// <summary>Counts one frame's display pixels from the exported colour, four floats a pixel.</summary>
    internal void Add(float[] colour)
    {
        for (int p = 0; p < colour.Length / 4; p++) AddPixel(colour, p);
    }

    /// <summary>Counts one display pixel of the exported colour.</summary>
    internal void AddPixel(float[] colour, int p)
    {
        Pixels++;
        uint path = PathAt(colour, p);
        if ((path & Reached) == 0) { NotReached++; return; }
        if ((path & (Fast | Slow)) == 0)
        {
            if ((path & LockZero) != 0) GatedByLock++;
            else GatedOtherwise++;
            return;
        }
        bool fast = (path & Fast) != 0;
        if (fast) FastPath++;
        else
        {
            SlowPath++;
            if ((path & Binade) != 0) SlowBinade++;
            else if ((path & Edge) != 0) SlowEdge++;
            else if ((path & Deviation) != 0) SlowDeviation++;
            else if ((path & Border) != 0) SlowBorder++;
        }
        if ((path & RangeSkip) != 0) RangeSkips++;
        if ((path & Computed) == 0) return;
        ChangeComputed++;
        float magnitude = MathF.Abs(ChangeAt(colour, p)), threshold = TemporalResolveTuning.VisibilityReleaseThreshold;
        if (magnitude > threshold) Released++;
        if (!fast) return;
        FastComputed++;
        if (magnitude > threshold) FastReleased++;
        if (MathF.Abs(magnitude - threshold) <= 2.384185791015625e-7f)
        {
            if (magnitude > threshold) FastNearThresholdAbove++;
            else FastNearThresholdBelow++;
        }
    }

    public override string ToString() => $"{Pixels} pixels: {NotReached} not reaching the call site, gated before the "
        + $"decision {GatedByLock} by a zero lock and {GatedOtherwise} otherwise, fast {FastPath} (range skip "
        + $"{RangeSkips}, change computed {FastComputed}, released {FastReleased}, within 2^-22 of 0.1 above "
        + $"{FastNearThresholdAbove} and below {FastNearThresholdBelow}), slow {SlowPath} (at an edge {SlowEdge}, on a "
        + $"base deviation {SlowDeviation}, at the border {SlowBorder}, at a binade {SlowBinade}), change computed {ChangeComputed}, released "
        + $"{Released}";
}

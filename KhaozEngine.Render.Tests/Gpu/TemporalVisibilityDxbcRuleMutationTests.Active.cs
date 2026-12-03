using System;
using System.Linq;
using Xunit;
using static KhaozEngine.Tests.Gpu.TemporalActiveDxbc;
using static KhaozEngine.Tests.Gpu.TemporalVisibilityDxbcMutations;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class TemporalVisibilityDxbcRuleMutationTests
{
    public enum ChainMutation
    {
        IndexStorage, LoseSlowAxis, AddFastToSlow, SwapSlowHead, ShareFastHead, LoseFastAxis, DuplicateFastAxis,
        WrongScale, CrossAxes, Imbalance, MarkFast, MarkSlow,
    }

    [Theory]
    [InlineData(ChainMutation.IndexStorage)]
    [InlineData(ChainMutation.LoseSlowAxis)]
    [InlineData(ChainMutation.AddFastToSlow)]
    [InlineData(ChainMutation.SwapSlowHead)]
    [InlineData(ChainMutation.ShareFastHead)]
    [InlineData(ChainMutation.LoseFastAxis)]
    [InlineData(ChainMutation.DuplicateFastAxis)]
    [InlineData(ChainMutation.WrongScale)]
    [InlineData(ChainMutation.CrossAxes)]
    [InlineData(ChainMutation.Imbalance)]
    [InlineData(ChainMutation.MarkFast)]
    [InlineData(ChainMutation.MarkSlow)]
    public void BundledDecisionChecksRejectChangedCoordinateChains(ChainMutation mutation)
    {
        string slow = TemporalDxbcCapture.LoadFragment(TemporalActiveDxbcChains.Slow, "");
        bool slowOnly = mutation is ChainMutation.LoseSlowAxis or ChainMutation.AddFastToSlow;
        string key = slowOnly ? TemporalActiveDxbcChains.Slow : TemporalActiveDxbcChains.Decision;
        string listing = TemporalDxbcCapture.LoadFragment(key, "");
        var program = TemporalDxbcCapture.Program(key, "");
        Assert.Empty(TemporalActiveDxbcChains.Inspect(program, listing, slow, certified: null));
        var fast = Ends(listing, inLoop: false);
        var loop = Ends(listing, inLoop: true);
        var (mutant, reason) = mutation switch
        {
            ChainMutation.IndexStorage => (AddIndexableTemp(listing), Failure.IndexedStorage),
            ChainMutation.LoseSlowAxis => (Remove(listing, loop[0]), Failure.ChainCount),
            ChainMutation.AddFastToSlow => (CopyOutOfLoop(listing, loop[^1]), Failure.ChainCount),
            ChainMutation.SwapSlowHead => (SwapInLoopHead(listing), Failure.ChainForm),
            ChainMutation.ShareFastHead => (ShareStraightLineHead(listing), Failure.ChainForm),
            ChainMutation.LoseFastAxis => (Remove(listing, fast[0]), Failure.ChainCount),
            ChainMutation.DuplicateFastAxis => (Duplicate(listing, fast[0]), Failure.ChainCount),
            ChainMutation.WrongScale => (RescaleFrom99(listing, fast[0]), Failure.CoordinateOperands),
            ChainMutation.CrossAxes => (SwapJitterElements(listing), Failure.CoordinateOperands),
            ChainMutation.Imbalance => (Imbalance(listing), Failure.AxisBalance),
            ChainMutation.MarkFast => (MarkHalf(listing, inLoop: false), Failure.Precision),
            ChainMutation.MarkSlow => (MarkHalf(listing, inLoop: true), Failure.Precision),
            _ => throw new ArgumentOutOfRangeException(nameof(mutation)),
        };
        Assert.NotEqual(listing, mutant);
        Assert.Contains(reason, TemporalActiveDxbcChains.Inspect(program, mutant, slow, certified: null));

        string Imbalance(string text)
        {
            End x = fast.First(end => TemporalVisibilityDxbc.Jitter(end.Signature)?.EndsWith(".x", StringComparison.Ordinal) == true);
            End y = fast.First(end => TemporalVisibilityDxbc.Jitter(end.Signature)?.EndsWith(".y", StringComparison.Ordinal) == true);
            return Duplicate(Remove(text, x), y);
        }
    }

    public enum FlowMutation
    {
        Gather, PointLoad, Loop, RangeGate, Barrier, Bypass, UnconditionalLock, WrongLockOperand,
        ReadBeforeGathers, ReadAfterGathers,
    }

    [Theory]
    [InlineData(FlowMutation.Gather)]
    [InlineData(FlowMutation.PointLoad)]
    [InlineData(FlowMutation.Loop)]
    [InlineData(FlowMutation.RangeGate)]
    [InlineData(FlowMutation.Barrier)]
    [InlineData(FlowMutation.Bypass)]
    [InlineData(FlowMutation.UnconditionalLock)]
    [InlineData(FlowMutation.WrongLockOperand)]
    [InlineData(FlowMutation.ReadBeforeGathers)]
    [InlineData(FlowMutation.ReadAfterGathers)]
    public void BundledResolveChecksRejectChangedReadOrLockFlow(FlowMutation mutation)
    {
        const string id = "temporal.resolve", variant = "checked";
        var program = TemporalDxbcCapture.Program(id, variant);
        string listing = TemporalDxbcCapture.LoadFragment(id, variant);
        Assert.Empty(Inspect(program, listing));
        string[] lines = listing.Split('\n');
        int gather = Array.FindIndex(lines, line => line.TrimStart().StartsWith("gather4", StringComparison.Ordinal));
        int lastGather = Array.FindLastIndex(lines, line => line.TrimStart().StartsWith("gather4", StringComparison.Ordinal));
        string pointLoad = lines.First(line => line.TrimStart().StartsWith("ld_indexable", StringComparison.Ordinal));
        int range = Array.FindIndex(lines, line => line.EndsWith("l(0.099878)", StringComparison.Ordinal));
        int shift = Array.FindIndex(lines, line => line.TrimStart().StartsWith("ushr ", StringComparison.Ordinal)
            && line.EndsWith("l(31)", StringComparison.Ordinal));
        var (index, replacement, reason) = mutation switch
        {
            FlowMutation.Gather => (gather, "", Failure.GatherFootprint),
            FlowMutation.PointLoad => (gather + 1, pointLoad + "\n" + lines[gather + 1], Failure.FastPointReads),
            FlowMutation.ReadBeforeGathers => (gather, pointLoad + "\n" + lines[gather], Failure.FastPointReads),
            FlowMutation.ReadAfterGathers => (lastGather, lines[lastGather] + "\n" + pointLoad, Failure.FastPointReads),
            FlowMutation.Loop => (gather, "loop\n" + lines[gather] + "\nendloop", Failure.GatherLoop),
            FlowMutation.RangeGate => (range + 1, lines[range + 1].Replace("lt ", "ge ", StringComparison.Ordinal), Failure.DepthRangeGuard),
            FlowMutation.Barrier => (shift + 1, "", Failure.BarrierCount),
            FlowMutation.Bypass => (shift - 1, lines[shift - 1].Replace("if_nz", "if_z", StringComparison.Ordinal), Failure.BarrierGuard),
            FlowMutation.UnconditionalLock => (shift - 1, "if_nz l(1)", Failure.BarrierGuard),
            FlowMutation.WrongLockOperand => (shift - 4, lines[shift - 4].Replace("r8.w", "r12.x", StringComparison.Ordinal),
                Failure.BarrierGuard),
            _ => throw new ArgumentOutOfRangeException(nameof(mutation)),
        };
        Assert.NotEqual(lines[index], replacement);
        lines[index] = replacement;
        Assert.Contains(reason, Inspect(program, string.Join('\n', lines)));
    }
}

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
        WrongScale, CrossAxes, Imbalance, MarkFast, MarkSlow, SharedPreviousUv,
        SharedPreviousUvAddress, PreparedSurfaceAddress, NearestMotionAddress, BranchMergedNeighbour,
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
    [InlineData(ChainMutation.SharedPreviousUv)]
    [InlineData(ChainMutation.SharedPreviousUvAddress)]
    [InlineData(ChainMutation.PreparedSurfaceAddress)]
    [InlineData(ChainMutation.NearestMotionAddress)]
    [InlineData(ChainMutation.BranchMergedNeighbour)]
    public void BundledDecisionChecksRejectChangedCoordinateChains(ChainMutation mutation)
    {
        string slow = TemporalDxbcCapture.LoadFragment(TemporalActiveDxbcChains.Slow, "");
        bool slowOnly = mutation is ChainMutation.LoseSlowAxis or ChainMutation.AddFastToSlow;
        var (key, variant) = mutation switch
        {
            ChainMutation.PreparedSurfaceAddress => ("temporal.accumulate", "checked"),
            ChainMutation.NearestMotionAddress => ("temporal.resolve", "checked"),
            _ => (slowOnly ? TemporalActiveDxbcChains.Slow : TemporalActiveDxbcChains.Decision, ""),
        };
        string listing = TemporalDxbcCapture.LoadFragment(key, variant);
        string? certified = variant.Length == 0 ? null : TemporalDxbcCapture.LoadFragment(key, "certified");
        var program = TemporalDxbcCapture.Program(key, variant);
        Assert.Empty(TemporalActiveDxbcChains.Inspect(program, listing, slow, certified));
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
            ChainMutation.SharedPreviousUv => (ScaleSharedPreviousUv(), Failure.CoordinateOperands),
            ChainMutation.SharedPreviousUvAddress => (ReadNeighbour(InputLoad("CasePreviousUvX")), Failure.CoordinateOperands),
            ChainMutation.PreparedSurfaceAddress => (ReadNeighbour(InputLoad("PreparedSurface")), Failure.CoordinateOperands),
            ChainMutation.NearestMotionAddress => (ReadNeighbour(InputLoad("MotionTex", "r28.xyzw")), Failure.CoordinateOperands),
            ChainMutation.BranchMergedNeighbour => (ReadNeighbourOnOneArm(), Failure.CoordinateOperands),
            _ => throw new ArgumentOutOfRangeException(nameof(mutation)),
        };
        Assert.NotEqual(listing, mutant);
        Assert.Contains(reason, TemporalActiveDxbcChains.Inspect(program, mutant, slow, certified));

        string ScaleSharedPreviousUv()
        {
            string load = InputLoad("CasePreviousUvX");
            string destination = load.Split(' ', 2)[1].Split(',')[0];
            string changed = listing.Replace(load, load + $"\nmul {destination}, {destination}, l(2.000000)", StringComparison.Ordinal);
            Assert.Equal(ChainHeads(listing), ChainHeads(changed));
            return changed;
        }

        string InputLoad(string name, string? address = null)
        {
            string resource = $"t{program.Bindings.Single(binding => binding.Name == name).HlslRegister}.";
            return listing.Split('\n').Select(line => line.TrimStart())
                .Single(line => line.StartsWith("ld_indexable", StringComparison.Ordinal)
                    && line.Split(", ")[^1].StartsWith(resource, StringComparison.Ordinal)
                    && (address == null || line.Split(", ")[1] == address));
        }

        string ReadNeighbour(string load)
        {
            var address = TemporalVisibilityDxbc.Operand.Parse(load.Split(", ")[1]);
            string x = $"{address.Name}.{"xyzw"[address.Component(0)]}";
            string changed = listing.Replace(load, $"iadd {x}, {x}, l(1)\n{load}\niadd {x}, {x}, l(-1)",
                StringComparison.Ordinal);
            Assert.Equal(ChainHeads(listing), ChainHeads(changed));
            return changed;
        }

        string ReadNeighbourOnOneArm()
        {
            int temps = TemporalVisibilityDxbc.Declarations(listing).Temps;
            string load = InputLoad("CasePreviousUvX");
            string original = load.Split(", ")[1];
            var address = TemporalVisibilityDxbc.Operand.Parse(original);
            string x = $"{address.Name}.{"xyzw"[address.Component(0)]}";
            string merged = $"r{temps}", condition = $"r{temps + 1}.x";
            string branch = $"mov {merged}.yw, {original}\nilt {condition}, l(0), {x}\nif_nz {condition}\n"
                + $"  iadd {merged}.x, {x}, l(1)\nelse\n  mov {merged}.x, {x}\nendif\n"
                + load.Replace(original, merged + ".xyww", StringComparison.Ordinal);
            string changed = listing.Replace(load, branch, StringComparison.Ordinal)
                .Replace($"dcl_temps {temps}", $"dcl_temps {temps + 2}", StringComparison.Ordinal);
            Assert.Equal(ChainHeads(listing), ChainHeads(changed));
            return changed;
        }

        static (int Depth, TemporalVisibilityDxbc.HeadForm Form, string? Axis)[] ChainHeads(string text) => TemporalVisibilityDxbc.Found(text)
            .Select(chain => (chain.LoopDepth, TemporalVisibilityDxbc.Form(chain.Signature),
                TemporalVisibilityDxbc.Jitter(chain.Signature))).ToArray();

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
        ReadBeforeGathers, ReadAfterGathers, BranchMergeLock, NonzeroBypass, BranchMergeRange,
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
    [InlineData(FlowMutation.BranchMergeLock)]
    [InlineData(FlowMutation.NonzeroBypass)]
    [InlineData(FlowMutation.BranchMergeRange)]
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
        int temps = TemporalVisibilityDxbc.Declarations(listing).Temps;
        string merged = $"r{temps}.x";
        int bypass = Array.FindIndex(lines, shift, line => line.Trim() == "else") + 1;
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
            FlowMutation.BranchMergeLock => (shift - 1,
                MergePredicate(lines[shift - 1]), Failure.BarrierGuard),
            FlowMutation.NonzeroBypass => (bypass, lines[bypass].Replace("l(0)", "l(1.000000)", StringComparison.Ordinal),
                Failure.BarrierGuard),
            FlowMutation.BranchMergeRange => (range + 2, MergePredicate(lines[range + 2]), Failure.DepthRangeGuard),
            _ => throw new ArgumentOutOfRangeException(nameof(mutation)),
        };
        Assert.NotEqual(lines[index], replacement);
        lines[index] = replacement;
        if (mutation is FlowMutation.BranchMergeLock or FlowMutation.BranchMergeRange)
            lines[Array.IndexOf(lines, $"dcl_temps {temps}")] = $"dcl_temps {temps + 1}";
        Assert.Contains(reason, Inspect(program, string.Join('\n', lines)));

        string MergePredicate(string branch) => $"if_nz l(1)\n  mov {merged}, l(1)\nelse\n"
            + $"  mov {merged}, {branch.Trim().Split(' ')[1]}\nendif\nif_nz {merged}";
    }
}

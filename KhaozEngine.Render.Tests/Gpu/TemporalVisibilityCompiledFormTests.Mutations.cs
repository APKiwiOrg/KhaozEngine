using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using KhaozEngine.Tests.Render3D;
using Xunit;
using Op = KhaozEngine.Tests.Gpu.SpirvOpcode;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class TemporalVisibilityCompiledFormTests
{
    public enum VulkanMutation
    {
        WrongResource, RangeExit, BarrierInput, LockBranch, LockPrecision, UnconditionalLock, WrongLockOperand,
        ReadBeforeGathers, ReadAfterGathers, UngatedEdge, ChangedBypassValue, MotionOutsideScreen, UnscaledReactive,
        RidgeEdgeGate, FusedRidgeEdgeGate,
    }

    [Theory]
    [InlineData(VulkanMutation.WrongResource)]
    [InlineData(VulkanMutation.RangeExit)]
    [InlineData(VulkanMutation.BarrierInput)]
    [InlineData(VulkanMutation.LockBranch)]
    [InlineData(VulkanMutation.LockPrecision)]
    [InlineData(VulkanMutation.UnconditionalLock)]
    [InlineData(VulkanMutation.WrongLockOperand)]
    [InlineData(VulkanMutation.ReadBeforeGathers)]
    [InlineData(VulkanMutation.ReadAfterGathers)]
    [InlineData(VulkanMutation.UngatedEdge)]
    [InlineData(VulkanMutation.ChangedBypassValue)]
    [InlineData(VulkanMutation.MotionOutsideScreen)]
    [InlineData(VulkanMutation.UnscaledReactive)]
    [InlineData(VulkanMutation.RidgeEdgeGate)]
    [InlineData(VulkanMutation.FusedRidgeEdgeGate)]
    public void ActiveVulkanChecksRejectChangedReadsOrRelease(VulkanMutation mutation)
    {
        string id = mutation == VulkanMutation.FusedRidgeEdgeGate ? "temporal.resolve" : "temporal.accumulate";
        var program = TemporalShippedPrograms.Program(id, "checked");
        byte[] original = program.Fragment.Spirv.ToArray();
        Assert.Empty(TemporalBundledSpirv.Inspect(program, original));
        var instructions = TemporalLockReleaseSpirv.Instructions(original).ToArray();
        var shiftAmounts = instructions.Where(i => i.Op == (int)Op.Constant && i.Words[3] == 31)
            .Select(i => i.Words[2]).ToHashSet();
        uint sign = instructions.Single(i => i.Op == (int)Op.ShiftRightLogical && shiftAmounts.Contains(i.Words[4])
            && instructions.Count(step => step.Op == (int)Op.BitwiseOr && step.Words.Skip(3).Contains(i.Words[2])) == 12).Words[2];
        var barrier = instructions.First(i => i.Op == (int)Op.BitwiseOr && i.Words.Skip(3).Contains(sign));
        var (mutant, reason) = mutation switch
        {
            VulkanMutation.WrongResource => (ReplaceGatherTexture(), TemporalBundledSpirv.Failure.GatherFootprint),
            VulkanMutation.RangeExit => (InvertRangeBranch(), TemporalBundledSpirv.Failure.RangeGuard),
            VulkanMutation.BarrierInput => (ReplaceBarrierSign(), TemporalBundledSpirv.Failure.LockBarriers),
            VulkanMutation.LockBranch => (DropDontFlatten(), TemporalBundledSpirv.Failure.LockGuard),
            VulkanMutation.LockPrecision => (DecorateLockOperation(), TemporalBundledSpirv.Failure.LockPrecision),
            VulkanMutation.UnconditionalLock => (MakeLockUnconditional(), TemporalBundledSpirv.Failure.LockGuard),
            VulkanMutation.WrongLockOperand => (RepeatReactiveInput(), TemporalBundledSpirv.Failure.LockGuard),
            VulkanMutation.ReadBeforeGathers => (InsertPointRead(before: true), TemporalBundledSpirv.Failure.FastPointReads),
            VulkanMutation.ReadAfterGathers => (InsertPointRead(before: false), TemporalBundledSpirv.Failure.FastPointReads),
            VulkanMutation.UngatedEdge => (RemoveEdgeGate(), TemporalBundledSpirv.Failure.LockGuard),
            VulkanMutation.ChangedBypassValue => (ChangeBypassValue(), TemporalBundledSpirv.Failure.LockGuard),
            VulkanMutation.MotionOutsideScreen => (ChangeMotionOutsideScreen(), TemporalBundledSpirv.Failure.LockGuard),
            VulkanMutation.UnscaledReactive => (ChangeReactiveGain(), TemporalBundledSpirv.Failure.LockGuard),
            VulkanMutation.RidgeEdgeGate or VulkanMutation.FusedRidgeEdgeGate
                => (GateEdgeOnRidge(), TemporalBundledSpirv.Failure.LockGuard),
            _ => throw new ArgumentOutOfRangeException(nameof(mutation)),
        };
        Assert.Contains(reason, TemporalBundledSpirv.Inspect(program, mutant));

        byte[] ReplaceGatherTexture()
        {
            var gather = instructions.First(i => i.Op == (int)Op.ImageGather);
            uint image = instructions.Single(i => i.Op == (int)Op.SampledImage && i.Words[2] == gather.Words[3]).Words[3];
            var load = instructions.Single(i => i.Op == (int)Op.Load && i.Words[2] == image);
            uint depthBinding = (uint)program.Bindings.Single(b => b.Name == "PrevDepth").Binding;
            uint depth = instructions.Single(i => i.Op == (int)Op.Decorate && i.Words.Length == 4
                && i.Words[2] == 33 && i.Words[3] == depthBinding).Words[1];
            return Change(load.Words, 3, depth);
        }

        byte[] InsertPointRead(bool before)
        {
            var gathers = instructions.Where(i => i.Op == (int)Op.ImageGather).ToArray();
            var reference = before ? gathers[0] : gathers[^1];
            uint image = instructions.Single(i => i.Op == (int)Op.SampledImage && i.Words[2] == reference.Words[3]).Words[3];
            uint[] fetch = (uint[])instructions.First(i => i.Op == (int)Op.ImageFetch).Words.Clone();
            uint lod = fetch[6];
            uint intType = instructions.Single(i => i.Op == (int)Op.Constant && i.Words[2] == lod).Words[1];
            uint int2Type = instructions.Single(i => i.Op == (int)Op.TypeVector && i.Words[2] == intType
                && i.Words[3] == 2).Words[1];
            uint origin = instructions.First(i => i.Op == (int)Op.ConstantComposite && i.Words[1] == int2Type
                && i.Words[3] == lod && i.Words[4] == lod).Words[2];
            uint[] words = MemoryMarshal.Cast<byte, uint>(original.AsSpan()).ToArray();
            fetch[2] = words[3]++;
            fetch[3] = image;
            fetch[4] = origin;
            int offset = Offset(reference.Words) + (before ? 0 : reference.Words.Length);
            uint[] mutated = [.. words.Take(offset), .. fetch, .. words.Skip(offset)];
            return MemoryMarshal.AsBytes(mutated.AsSpan()).ToArray();
        }

        byte[] InvertRangeBranch()
        {
            uint margin = instructions.Single(i => i.Op == (int)Op.Constant
                && i.Words[3] == BitConverter.SingleToUInt32Bits(0.1f - 1.220703125e-4f)).Words[2];
            uint limit = instructions.Single(i => i.Op == (int)Op.FMul && i.Words.Skip(3).Contains(margin)).Words[2];
            uint condition = instructions.Single(i => i.Op == (int)Op.FOrdLessThanEqual && i.Words[4] == limit).Words[2];
            var branch = instructions.Single(i => i.Op == (int)Op.BranchConditional && i.Words[1] == condition);
            return ChangeAll(branch.Words, [(2, branch.Words[3]), (3, branch.Words[2])]);
        }

        byte[] ReplaceBarrierSign()
        {
            int operand = barrier.Words[3] == sign ? 3 : 4;
            return Change(barrier.Words, operand, barrier.Words[7 - operand]);
        }

        TemporalLockReleaseSpirv.Instruction LockMerge() => instructions.Last(i => i.Op == (int)Op.SelectionMerge
            && i.Words[2] == 2 && Array.IndexOf(instructions, i) < Array.IndexOf(instructions, barrier));

        byte[] DropDontFlatten() => Change(LockMerge().Words, 2, 0);

        byte[] MakeLockUnconditional()
        {
            var merge = LockMerge();
            var branch = instructions[Array.IndexOf(instructions, merge) + 1];
            var truth = instructions.Single(i => i.Op == (int)Op.ConstantTrue);
            uint[] words = MemoryMarshal.Cast<byte, uint>(original.AsSpan()).ToArray();
            uint id = words[3]++;
            words[Offset(branch.Words) + 1] = id;
            int offset = Offset(merge.Words);
            uint[] mutated = [.. words.Take(offset), (5u << 16) | (uint)Op.LogicalOr,
                truth.Words[1], id, branch.Words[1], truth.Words[2], .. words.Skip(offset)];
            return MemoryMarshal.AsBytes(mutated.AsSpan()).ToArray();
        }

        byte[] RepeatReactiveInput()
        {
            var inputs = FiniteCasts();
            Assert.NotEqual(inputs[1].Words[3], inputs[2].Words[3]);
            return Change(inputs[2].Words, 3, inputs[1].Words[3]);
        }

        TemporalLockReleaseSpirv.Instruction[] FiniteCasts()
        {
            uint mask = instructions.Single(i => i.Op == (int)Op.Constant && i.Words[3] == 0x7f800000).Words[2];
            return instructions.Take(Array.IndexOf(instructions, LockMerge()))
                .Where(i => i.Op == (int)Op.BitwiseAnd && i.Words[4] == mask).TakeLast(3)
                .Select(test => Definition(Op.Bitcast, test.Words[3])).ToArray();
        }

        TemporalLockReleaseSpirv.Instruction Definition(Op op, uint id)
            => instructions.Single(i => i.Op == (int)op && i.Words[2] == id);

        uint FloatConstant(float value)
        {
            uint type = instructions.Single(i => i.Op == (int)Op.TypeFloat && i.Words[2] == 32).Words[1];
            return instructions.Single(i => i.Op == (int)Op.Constant && i.Words[1] == type
                && i.Words[3] == BitConverter.SingleToUInt32Bits(value)).Words[2];
        }

        byte[] RemoveEdgeGate()
        {
            uint gated = FiniteCasts()[2].Words[3];
            var edge = Definition(Op.Phi, gated);
            uint raw = edge.Words[edge.Words[3] == FloatConstant(0) ? 5 : 3];
            var uses = instructions.Where(i => i.Op == (int)Op.Bitcast && i.Words[3] == gated).ToArray();
            Assert.Contains(uses, use => Array.IndexOf(instructions, use) < Array.IndexOf(instructions, LockMerge()));
            Assert.Contains(uses, use => Array.IndexOf(instructions, use) > Array.IndexOf(instructions, LockMerge()));
            byte[] result = (byte[])original.Clone();
            var words = MemoryMarshal.Cast<byte, uint>(result.AsSpan());
            foreach (var use in uses) words[Offset(use.Words) + 3] = raw;
            return result;
        }

        byte[] ChangeBypassValue()
        {
            var merge = LockMerge();
            var branch = instructions[Array.IndexOf(instructions, merge) + 1];
            var target = instructions.Single(i => i.Op == (int)Op.Label && i.Words[1] == merge.Words[1]);
            var phi = instructions[Array.IndexOf(instructions, target) + 1];
            Assert.Equal((int)Op.Phi, phi.Op);
            return Change(phi.Words, phi.Words[4] == branch.Words[3] ? 3 : 5, FloatConstant(1));
        }

        byte[] ChangeMotionOutsideScreen()
        {
            var motion = Definition(Op.Phi, FiniteCasts()[0].Words[3]);
            return Change(motion.Words, motion.Words[3] == FloatConstant(0) ? 3 : 5, FloatConstant(1));
        }

        byte[] ChangeReactiveGain()
        {
            var clamp = Definition(Op.ExtInst, FiniteCasts()[1].Words[3]);
            var scale = Definition(Op.FMul, clamp.Words[5]);
            return Change(scale.Words, scale.Words[3] == FloatConstant(4) ? 3 : 4, FloatConstant(1));
        }

        byte[] GateEdgeOnRidge()
        {
            var finite = FiniteCasts();
            var edge = Definition(Op.Phi, finite[2].Words[3]);
            var ownAndHistory = Definition(Op.Phi, BranchForPhi(edge).Words[1]);
            var own = BranchForPhi(ownAndHistory);
            var lockCheck = instructions.Take(Array.IndexOf(instructions, finite[0]))
                .Last(i => i.Op == (int)Op.INotEqual);
            var lockBits = Definition(Op.Bitcast, lockCheck.Words[3]);
            var raisedLock = Definition(Op.Phi, lockBits.Words[3]);
            uint ridge = BranchForPhi(raisedLock).Words[1];
            Assert.NotEqual(ridge, own.Words[1]);
            return Change(own.Words, 1, ridge);
        }

        TemporalLockReleaseSpirv.Instruction BranchForPhi(TemporalLockReleaseSpirv.Instruction phi)
        {
            uint block = instructions.Take(Array.IndexOf(instructions, phi)).Last(i => i.Op == (int)Op.Label).Words[1];
            var merge = instructions.Single(i => i.Op == (int)Op.SelectionMerge && i.Words[1] == block);
            return instructions[Array.IndexOf(instructions, merge) + 1];
        }

        byte[] DecorateLockOperation()
        {
            var firstOr = Array.IndexOf(instructions, barrier);
            var second = instructions.Skip(firstOr + 1).First(i => i.Op == (int)Op.BitwiseOr && i.Words.Skip(3).Contains(sign));
            uint raw = second.Words[3] == sign ? second.Words[4] : second.Words[3];
            uint arithmetic = instructions.Single(i => i.Op == (int)Op.Bitcast && i.Words[2] == raw).Words[3];
            var marker = instructions.Last(i => i.Op is (int)Op.Decorate or (int)Op.MemberDecorate);
            int offset = Offset(marker.Words) + marker.Words.Length;
            uint[] words = MemoryMarshal.Cast<byte, uint>(original.AsSpan()).ToArray();
            uint[] decorated = [.. words.Take(offset), (3u << 16) | (uint)Op.Decorate, arithmetic, 42, .. words.Skip(offset)];
            return MemoryMarshal.AsBytes(decorated.AsSpan()).ToArray();
        }

        byte[] Change(uint[] target, int operand, uint replacement) => ChangeAll(target, [(operand, replacement)]);

        byte[] ChangeAll(uint[] target, (int Operand, uint Value)[] replacements)
        {
            byte[] result = (byte[])original.Clone();
            var words = MemoryMarshal.Cast<byte, uint>(result.AsSpan());
            int offset = Offset(target);
            foreach (var (operand, value) in replacements) words[offset + operand] = value;
            return result;
        }

        int Offset(uint[] target)
        {
            int offset = 5;
            foreach (var instruction in instructions)
            {
                if (ReferenceEquals(instruction.Words, target)) return offset;
                offset += instruction.Words.Length;
            }
            throw new InvalidOperationException("The instruction is absent from the original fragment.");
        }
    }

    [Theory]
    [InlineData("currentGather")]
    [InlineData("historyLoads")]
    public void ActiveMetalChecksRejectTheOtherPolicyForEachReadGroup(string variant)
    {
        var production = TemporalVisibilityProbePrograms.Program("decision");
        Assert.Empty(TemporalBundledMetal.Inspect(production, production.Fragment.Msl));
        var changed = TemporalVisibilityProbePrograms.Program("decision", variant);
        Assert.NotEmpty(TemporalBundledMetal.Inspect(production, changed.Fragment.Msl));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void ActiveMetalFootprintRejectsRepeatingAHistoryRead(bool atCaller, bool inlineBrace)
    {
        var program = TemporalVisibilityProbePrograms.Program("decision");
        string source = program.Fragment.Msl;
        Assert.Empty(TemporalBundledMetal.Inspect(program, source));
        var read = Regex.Match(source, atCaller
            ? @"(?m)^\s*HistoryBlock_0 (?<target>\w+) = (?<read>gatherHistory_0\([^\n]+PreviousKeyShadowVisibility[^\n]*);"
            : @"(?m)^\s*float4 (?<target>\w+) = (?<read>[^\n]*\.gather\([^\n]*);");
        Assert.True(read.Success);
        string type = atCaller ? "HistoryBlock_0" : "float4";
        string target = read.Groups["target"].Value;
        string expression = read.Groups["read"].Value;
        string repeated = atCaller ? Regex.Replace(expression, @", (\w+)\)$", ", $1 + int2(repeat, 0))")
            : Regex.Replace(expression, @"float2\((\w+)\)", "float2($1 + int2(repeat, 0))");
        Assert.NotEqual(expression, repeated);
        string separator = inlineBrace ? " " : "\n    ";
        string changed = source.Remove(read.Index, read.Length).Insert(read.Index, "\n"
            + $"    {type} {target};\n    for(int repeat = 0; repeat < 2; ++repeat){separator}"
            + $"{{\n        {type} repeated = {repeated};\n        {target} = repeated;\n    }}");
        Assert.Contains(TemporalBundledMetal.Failure.HistoryGathers, TemporalBundledMetal.Inspect(program, changed));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ActiveMetalFootprintCountsDirectReadsAndUnbracedLoops(bool directRead)
    {
        var program = TemporalVisibilityProbePrograms.Program("decision");
        string source = program.Fragment.Msl;
        Assert.Empty(TemporalBundledMetal.Inspect(program, source));
        string changed = directRead ? ReadDepthIntoGatherCoordinate() : SumTwoUnbracedGathers();
        Assert.NotEqual(source, changed);
        Assert.Contains(directRead ? TemporalBundledMetal.Failure.FastFootprint : TemporalBundledMetal.Failure.HistoryGathers,
            TemporalBundledMetal.Inspect(program, changed));

        string ReadDepthIntoGatherCoordinate()
        {
            var current = Regex.Match(source, @"(?m)^[ \t]*CurrentBlock_0 \w+ = loadCurrent_0\([^\n]+;");
            Assert.True(current.Success);
            string depth = Regex.Match(source, @"\b(PrevDepth_\d+) \[\[texture\(").Groups[1].Value;
            Assert.NotEmpty(depth);
            string read = current.Value + $"\n    float extraDepth = {depth}.read(uint2(0), 0).x;";
            string withRead = source.Replace(current.Value, read, StringComparison.Ordinal);
            return Regex.Replace(withRead, @"(gatherHistory_0\([^\n]*PreviousKeyShadowVisibility[^\n]*, )(\w+)\);",
                "$1$2 + int2(int(extraDepth)));");
        }

        string SumTwoUnbracedGathers()
        {
            var gather = Regex.Match(source, @"(?m)^[ \t]*float4 (?<target>\w+) = (?<read>[^\n]*\.gather\([^\n]*);");
            Assert.True(gather.Success);
            string target = gather.Groups["target"].Value;
            string expression = Regex.Replace(gather.Groups["read"].Value, @"float2\((\w+)\)", "float2($1 + int2(repeat, 0))");
            return source.Replace(gather.Value, $"    float4 {target} = float4(0);\n"
                + $"    for(int repeat = 0; repeat < 2; ++repeat)\n        {target} += {expression};", StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ActiveMetalFootprintReportsAMissingCurrentCall()
    {
        var program = TemporalVisibilityProbePrograms.Program("decision");
        string source = program.Fragment.Msl;
        Assert.Empty(TemporalBundledMetal.Inspect(program, source));
        string changed = Regex.Replace(source, @"(CurrentBlock_0 \w+) = (loadCurrent_0\([^\n]+\));", "$1{$2};");
        Assert.NotEqual(source, changed);
        Assert.Equal([TemporalBundledMetal.Failure.CurrentLoads], TemporalBundledMetal.Inspect(program, changed));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ActiveMetalFootprintRequiresEveryHistoryTapOnBothPaths(bool expression)
    {
        var program = TemporalVisibilityProbePrograms.Program("decision");
        string source = program.Fragment.Msl;
        Assert.Empty(TemporalBundledMetal.Inspect(program, source));
        var first = Regex.Match(source, @"(?m)^[ \t]*float4 (?<tap>gather00_\d+) = (?<call>temporalVisibilityGather_\d+\([^\n]+);");
        Assert.True(first.Success);
        string tap = first.Groups["tap"].Value;
        string call = first.Groups["call"].Value;
        string origin = Regex.Match(call, @"\b(origin_\d+)\b").Groups[1].Value;
        Assert.NotEmpty(origin);
        string both = source.Replace(first.Value, WithFallback(call), StringComparison.Ordinal);
        string skipped = source.Replace(first.Value, WithFallback("float4(0)"), StringComparison.Ordinal);
        Assert.Empty(TemporalBundledMetal.Inspect(program, both));
        Assert.Contains(TemporalBundledMetal.Failure.HistoryGathers, TemporalBundledMetal.Inspect(program, skipped));

        string WithFallback(string fallback) => expression
            ? $"    float4 {tap} = ({origin}.x > int(0)) ? {call} : {fallback};"
            : $"    float4 {tap};\n    if({origin}.x > int(0))\n"
                + $"    {{\n        {tap} = {call};\n    }}\n    else\n    {{\n        {tap} = {fallback};\n    }}";
    }
}

using System;
using System.Linq;
using System.Runtime.InteropServices;
using KhaozEngine.Tests.Render3D;
using Silk.NET.SPIRV;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class TemporalVisibilityCompiledFormTests
{
    public enum VulkanMutation { WrongResource, RangeExit, BarrierInput, LockBranch, LockPrecision, UnconditionalLock, WrongLockOperand }

    [Theory]
    [InlineData(VulkanMutation.WrongResource)]
    [InlineData(VulkanMutation.RangeExit)]
    [InlineData(VulkanMutation.BarrierInput)]
    [InlineData(VulkanMutation.LockBranch)]
    [InlineData(VulkanMutation.LockPrecision)]
    [InlineData(VulkanMutation.UnconditionalLock)]
    [InlineData(VulkanMutation.WrongLockOperand)]
    public void ActiveVulkanChecksRejectChangedReadsOrRelease(VulkanMutation mutation)
    {
        var program = TemporalDxbcCapture.Program("temporal.accumulate", "checked");
        byte[] original = program.Fragment.Spirv.ToArray();
        Assert.Empty(TemporalBundledSpirv.Inspect(program, original));
        var instructions = TemporalLockReleaseSpirv.Instructions(original).ToArray();
        uint shiftAmount = instructions.First(i => i.Op == (int)Op.Constant && i.Words[3] == 31).Words[2];
        uint sign = instructions.Single(i => i.Op == (int)Op.ShiftRightLogical && i.Words[4] == shiftAmount).Words[2];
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
            uint mask = instructions.Single(i => i.Op == (int)Op.Constant && i.Words[3] == 0x7f800000).Words[2];
            var lastTests = instructions.Take(Array.IndexOf(instructions, LockMerge()))
                .Where(i => i.Op == (int)Op.BitwiseAnd && i.Words[4] == mask).TakeLast(2).ToArray();
            var bitcasts = lastTests.Select(test => instructions.Single(i => i.Op == (int)Op.Bitcast
                && i.Words[2] == test.Words[3])).ToArray();
            Assert.NotEqual(bitcasts[0].Words[3], bitcasts[1].Words[3]);
            return Change(bitcasts[1].Words, 3, bitcasts[0].Words[3]);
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
}

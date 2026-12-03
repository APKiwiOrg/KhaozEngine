using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Tests.Render3D;
using Silk.NET.SPIRV;

namespace KhaozEngine.Tests.Gpu;

internal static class TemporalBundledSpirv
{
    internal enum Failure { GatherFootprint, GatherLoop, FastPointReads, RangeGuard, LockBarriers, LockGuard, LockPrecision }

    internal static HashSet<Failure> Inspect(GpuShaderProgram program, ReadOnlySpan<byte> spirv)
    {
        var graph = SpirvFragmentModule.Read(spirv, program.Id);
        var function = graph.Functions[graph.Entries.Single()];
        var code = ReadInstructions(spirv.ToArray());
        var failures = new HashSet<Failure>();
        var (decisions, releases) = TemporalArtifactRoles.Work(program);
        CheckGathers(program, function, code, decisions, failures);
        CheckBarriers(function, code, releases, failures);
        return failures;
    }

    readonly record struct Instruction(Op Op, uint[] Words, uint Block);

    static Instruction[] ReadInstructions(byte[] spirv)
    {
        var result = new List<Instruction>();
        uint block = 0;
        foreach (var instruction in TemporalLockReleaseSpirv.Instructions(spirv))
        {
            var op = (Op)instruction.Op;
            if (op == Op.Label) block = instruction.Words[1];
            result.Add(new Instruction(op, instruction.Words, block));
        }
        return result.ToArray();
    }

    static void CheckGathers(GpuShaderProgram program, SpirvFragmentModule.Function function,
        Instruction[] code, int decisions, HashSet<Failure> failures)
    {
        var gathers = code.Where(i => i.Op == Op.ImageGather).ToArray();
        if (gathers.Length != 12 * decisions || gathers.Any(i => i.Words.Length != 6))
            failures.Add(Failure.GatherFootprint);
        if (decisions == 0) return;
        var loads = Definitions(code, Op.Load);
        var sampled = Definitions(code, Op.SampledImage);
        var binding = Decorations(code, 33);
        var set = Decorations(code, 34);
        (uint Set, uint Binding) Resource(Instruction i)
        {
            uint handle = loads[sampled[i.Words[3]].Words[3]].Words[3];
            return (set[handle], binding[handle]);
        }
        (uint Set, uint Binding) Role(string name)
        {
            var entry = program.Bindings.Single(b => b.Name == name);
            return ((uint)entry.Set, (uint)entry.Binding);
        }
        foreach (string role in new[] { "KeyShadowVisibility", "PreviousKeyShadowVisibility", "PrevDepth" })
            if (gathers.Count(i => Resource(i) == Role(role)) != 4 * decisions)
                failures.Add(Failure.GatherFootprint);

        var loopRegions = function.Blocks.Values.Where(b => b.Merge is { Kind: Op.LoopMerge })
            .Select(b => Reach(function, b.Id, b.Merge!.Value.Target)).ToArray();
        int outerDepth = program.Id.EndsWith("probe", StringComparison.Ordinal) ? 2 : 0;
        if (gathers.Any(i => loopRegions.Count(loop => loop.Contains(i.Block)) != outerDepth))
            failures.Add(Failure.GatherLoop);
        if (gathers.Length == decisions * 12)
            foreach (var group in gathers.Chunk(12))
            {
                int start = Array.IndexOf(code, group[0]), end = Array.IndexOf(code, group[^1]);
                if (code.Skip(start).Take(end - start + 1).Any(i => i.Op == Op.ImageFetch))
                    failures.Add(Failure.FastPointReads);
            }

        uint marginBits = BitConverter.SingleToUInt32Bits(0.1f - 1.220703125e-4f);
        var margins = code.Where(i => i.Op == Op.Constant && i.Words[3] == marginBits)
            .Select(i => i.Words[2]).ToHashSet();
        var scaled = code.Where(i => i.Op == Op.FMul && i.Words.Skip(3).Any(margins.Contains))
            .Select(i => i.Words[2]).ToHashSet();
        var range = code.Where(i => i.Op == Op.FOrdLessThanEqual && scaled.Contains(i.Words[4]))
            .Select(i => i.Words[2]).ToHashSet();
        var rangeTests = function.Blocks.Values.Where(b => range.Contains(b.Condition) && b.Successors.Length == 2).ToArray();
        var depthBlocks = gathers.Where(i => Resource(i) == Role("PrevDepth")).Select(i => i.Block).ToArray();
        if (rangeTests.Length != decisions || depthBlocks.Any(depth =>
                rangeTests.Count(test => Reach(function, test.Successors[1], test.Id).Contains(depth)
                    && !Reach(function, test.Successors[0], test.Id).Contains(depth)) != 1))
            failures.Add(Failure.RangeGuard);
    }

    static Dictionary<uint, uint> Decorations(Instruction[] code, uint decoration)
        => code.Where(i => i.Op == Op.Decorate && i.Words.Length == 4 && i.Words[2] == decoration)
            .ToDictionary(i => i.Words[1], i => i.Words[3]);

    static Dictionary<uint, Instruction> Definitions(Instruction[] code, Op op)
        => code.Where(i => i.Op == op).ToDictionary(i => i.Words[2]);

    static void CheckBarriers(SpirvFragmentModule.Function function, Instruction[] code, int releases,
        HashSet<Failure> failures)
    {
        var constants31 = code.Where(i => i.Op == Op.Constant && i.Words[3] == 31).Select(i => i.Words[2]).ToHashSet();
        var shifts = code.Where(i => i.Op == Op.ShiftRightLogical && constants31.Contains(i.Words[4]))
            .Select(i => i.Words[2]).ToHashSet();
        var barriers = code.Where(i => i.Op == Op.BitwiseOr && i.Words.Skip(3).Any(shifts.Contains)).ToArray();
        if (barriers.Length != 12 * releases) failures.Add(Failure.LockBarriers);

        var bitcasts = Definitions(code, Op.Bitcast);
        var ordered = barriers.SelectMany(i => i.Words.Skip(3)).Where(bitcasts.ContainsKey)
            .Select(id => bitcasts[id].Words[3]).ToHashSet();
        if (code.Any(i => i.Op == Op.Decorate && i.Words[2] == 42 && ordered.Contains(i.Words[1])))
            failures.Add(Failure.LockPrecision);

        if (barriers.Length == 0) return;
        var finiteMasks = code.Where(i => i.Op == Op.Constant && i.Words[3] == 0x7f800000)
            .Select(i => i.Words[2]).ToHashSet();
        var bits = code.Where(i => i.Op == Op.BitwiseAnd && i.Words.Skip(3).Any(finiteMasks.Contains))
            .Select(i => i.Words[2]).ToHashSet();
        var conditions = code.Where(i => i.Op == Op.IEqual && i.Words.Skip(3).Any(bits.Contains))
            .Select(i => i.Words[2]).ToHashSet();
        foreach (var value in code)
        {
            if (value.Op == Op.LogicalOr && value.Words.Skip(3).Any(conditions.Contains)
                || value.Op == Op.Phi && value.Words.Skip(3).Where((_, index) => index % 2 == 0).Any(conditions.Contains))
                conditions.Add(value.Words[2]);
        }
        var dontFlatten = code.Where(i => i.Op == Op.SelectionMerge && (i.Words[2] & 2) != 0)
            .Select(i => i.Block).ToHashSet();
        var guardRegions = function.Blocks.Values.Where(b => conditions.Contains(b.Condition) && dontFlatten.Contains(b.Id)
                && b.Successors.Length == 2
                && b.Merge is { Kind: Op.SelectionMerge })
            .Select(b => Reach(function, b.Successors[0], b.Merge!.Value.Target)
                .Except(Reach(function, b.Successors[1], b.Merge.Value.Target)).ToHashSet()).ToArray();
        if (barriers.Any(barrier => !guardRegions.Any(guard => guard.Contains(barrier.Block))))
            failures.Add(Failure.LockGuard);
    }

    static HashSet<uint> Reach(SpirvFragmentModule.Function function, uint start, uint stop)
    {
        var reached = new HashSet<uint>();
        var pending = new Stack<uint>();
        pending.Push(start);
        while (pending.TryPop(out uint block))
        {
            if (block == stop || !reached.Add(block)) continue;
            foreach (uint child in function.Blocks[block].Successors) pending.Push(child);
        }
        return reached;
    }
}

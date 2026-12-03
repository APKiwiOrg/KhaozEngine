using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;
using static KhaozEngine.Tests.Gpu.TemporalVisibilityDxbc;

namespace KhaozEngine.Tests.Gpu;

internal static class TemporalActiveDxbc
{
    internal enum Failure
    {
        GatherFootprint, GatherLoop, FastPointReads, DepthRangeGuard, IndexedStorage, ChainCount, ChainForm,
        CoordinateOperands, AxisBalance, Precision, BarrierCount, BarrierGuard,
    }

    internal static HashSet<Failure> Inspect(GpuShaderProgram program, string listing)
    {
        List<Instruction> code = Parse(listing);
        var failures = new HashSet<Failure>();
        var branches = Branches(code);
        (int decisions, int releases) = TemporalArtifactRoles.Work(program);
        var definitions = new TemporalDxbcReachingDefinitions(code);
        CheckGathers(program, code, definitions, branches, decisions, failures);
        CheckBarriers(program, code, definitions, branches, releases, failures);
        if (code.Any(instruction => instruction.Precise.Length > 0)) failures.Add(Failure.Precision);
        return failures;
    }

    static (int Head, bool Then)[][] Branches(List<Instruction> code)
    {
        var branches = new (int, bool)[code.Count][];
        var path = new Stack<(int Head, bool Then)>();
        for (int i = 0; i < code.Count; i++)
        {
            branches[i] = path.Reverse().ToArray();
            switch (code[i].Opcode)
            {
                case "if_z" or "if_nz": path.Push((i, true)); break;
                case "else": path.Push((path.Pop().Head, false)); break;
                case "endif": path.Pop(); break;
            }
        }
        return branches;
    }

    static void CheckGathers(GpuShaderProgram program, List<Instruction> code, TemporalDxbcReachingDefinitions definitions,
        (int Head, bool Then)[][] branches, int decisions, HashSet<Failure> failures)
    {
        int[] sites = Enumerable.Range(0, code.Count)
            .Where(i => code[i].Opcode.StartsWith("gather", StringComparison.Ordinal)).ToArray();
        if (sites.Length != decisions * 12) failures.Add(Failure.GatherFootprint);
        if (decisions == 0) return;
        int outerDepth = program.Id.EndsWith("probe", StringComparison.Ordinal) ? 2 : 0;
        if (sites.Any(i => code[i].Depth != outerDepth)) failures.Add(Failure.GatherLoop);
        string[] resources = ["KeyShadowVisibility", "PreviousKeyShadowVisibility", "PrevDepth"];
        string[] slots = resources.Select(name => $"t{program.Bindings.Single(binding => binding.Name == name).HlslRegister}").ToArray();
        string[] expected = Enumerable.Range(0, decisions).SelectMany(_ => slots.SelectMany(slot => Enumerable.Repeat(slot, 4))).ToArray();
        string[] actual = sites.Select(i => code[i].Sources[1].Split('.')[0]).ToArray();
        if (!expected.SequenceEqual(actual, StringComparer.Ordinal))
        {
            failures.Add(Failure.GatherFootprint);
            return;
        }
        foreach (int[] group in sites.Chunk(12))
        {
            var entry = branches[group[0]].LastOrDefault(arm => StartsAfterSlowArm(code, definitions, branches, arm));
            if (entry.Head == 0 || group.Any(index => !branches[index].Contains(entry)))
            {
                failures.Add(Failure.GatherFootprint);
                continue;
            }
            var fast = code.Where((_, index) => branches[index].Contains(entry)).ToArray();
            if (fast.Any(instruction => instruction.Opcode == "loop")) failures.Add(Failure.GatherLoop);
            if (fast.Any(instruction => instruction.Opcode.StartsWith("ld", StringComparison.Ordinal)))
                failures.Add(Failure.FastPointReads);
            if (fast.Any(instruction => instruction.Sources.Concat(instruction.Destinations)
                    .Any(operand => operand.StartsWith("x", StringComparison.Ordinal))))
                failures.Add(Failure.IndexedStorage);
            var previous = branches[group[7]];
            var depth = branches[group[8]];
            if (depth.Length != previous.Length + 1 || !depth.Take(previous.Length).SequenceEqual(previous)
                || group.Skip(8).Any(index => !branches[index].SequenceEqual(depth))
                || !IsRangeCondition(code, definitions, depth[^1]))
                failures.Add(Failure.DepthRangeGuard);
        }
    }

    static bool StartsAfterSlowArm(List<Instruction> code, TemporalDxbcReachingDefinitions definitions,
        (int Head, bool Then)[][] branches, (int Head, bool Then) entry)
    {
        int prior = entry.Head - 1;
        if (!entry.Then || code[entry.Head].Opcode != "if_z" || prior < 0 || code[prior].Opcode != "endif") return false;
        var previous = branches[prior][^1];
        var beforeSlow = definitions.Read(previous.Head, code[previous.Head].Sources.Single(), 0);
        return previous.Then && code[previous.Head].Opcode == "if_nz" && beforeSlow.Length > 0
            && beforeSlow.SequenceEqual(definitions.Read(entry.Head, code[entry.Head].Sources.Single(), 0))
            && code.Skip(previous.Head + 1).Take(prior - previous.Head - 1)
                .Any(instruction => instruction.Opcode == "loop");
    }

    static bool IsRangeCondition(List<Instruction> code, TemporalDxbcReachingDefinitions definitions,
        (int Index, bool Then) arm)
    {
        Instruction branch = code[arm.Index];
        string expected = arm.Then == (branch.Opcode == "if_nz") ? "lt" : "ge";
        var comparisons = definitions.Read(arm.Index, branch.Sources.Single(), 0);
        return comparisons.Length > 0 && comparisons.All(comparison =>
        {
            Instruction compare = code[comparison.Index];
            if (compare.Opcode != expected) return false;
            var margins = definitions.Read(comparison.Index, compare.Sources[0], comparison.Component);
            return margins.Length > 0 && margins.All(margin => code[margin.Index].Opcode == "mul"
                && code[margin.Index].Sources.Any(source => Operand.Parse(source).Literal(margin.Component) == "0.099878"));
        });
    }

    static void CheckBarriers(GpuShaderProgram program, List<Instruction> code, TemporalDxbcReachingDefinitions definitions,
        (int Head, bool Then)[][] branches, int releases, HashSet<Failure> failures)
    {
        var resolve = program.Bindings.FirstOrDefault(binding => binding.Name == "Resolve");
        if (resolve.Name is null) return;
        var sizes = Marshal.OffsetOf<TemporalResolveUniforms>(nameof(TemporalResolveUniforms.Sizes)).ToInt32() / 16;
        string width = $"cb{resolve.HlslRegister}[{sizes}].x";
        var shifts = Enumerable.Range(0, code.Count).Where(i => code[i].Opcode == "ushr"
            && code[i].Sources.SequenceEqual([width, "l(31)"])).ToHashSet();
        var groups = TemporalDxbcLockGate.ReadBarriers(code, definitions, shifts)
            .GroupBy(barrier => branches[barrier.Index].LastOrDefault((-1, false))).ToArray();
        var gate = new TemporalDxbcLockGate(code, definitions);
        foreach (var group in groups)
            if (!gate.Grades(group.Key.Item1, group.Key.Item2, group.ToArray())) failures.Add(Failure.BarrierGuard);
        if (groups.Length != releases || groups.Any(barriers => barriers.Count() != 12))
            failures.Add(Failure.BarrierCount);
    }
}

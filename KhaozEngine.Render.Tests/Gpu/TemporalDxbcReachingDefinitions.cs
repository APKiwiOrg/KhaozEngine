using System;
using System.Collections.Generic;
using System.Linq;
using static KhaozEngine.Tests.Gpu.TemporalVisibilityDxbc;

namespace KhaozEngine.Tests.Gpu;

internal sealed class TemporalDxbcReachingDefinitions
{
    internal readonly record struct Value(int Index, string Register, int Component);

    readonly List<Instruction> _code;
    readonly Operand[][] _destinations;
    readonly int[][] _predecessors;

    internal TemporalDxbcReachingDefinitions(List<Instruction> code)
    {
        _code = code;
        _destinations = code.Select(step => step.Destinations.Select(Operand.Parse).ToArray()).ToArray();
        _predecessors = Predecessors(code);
    }

    internal Value[] Read(int before, string source, int component)
    {
        var operand = Operand.Parse(source);
        if (!IsPlainRegister(operand)) return [];
        var pending = new Stack<Value>();
        pending.Push(new(before, operand.Name, operand.Component(component)));
        var seen = new HashSet<Value>();
        var results = new HashSet<Value>();
        while (pending.TryPop(out var use))
        {
            if (!seen.Add(use)) continue;
            foreach (int index in _predecessors[use.Index])
            {
                var value = use with { Index = index };
                if (index < 0)
                    results.Add(value);
                else if (!_destinations[index].Any(dest => dest.Name == use.Register && dest.Mask().Contains(use.Component)))
                    pending.Push(value);
                else if (_code[index].Opcode == "mov" && Operand.Parse(_code[index].Sources.Single()) is { } moved
                    && IsPlainRegister(moved))
                    pending.Push(new(index, moved.Name, moved.Component(use.Component)));
                else
                    results.Add(value);
            }
        }
        return results.Any(value => value.Index < 0) ? [] : results.OrderBy(value => value.Index)
            .ThenBy(value => value.Register, StringComparer.Ordinal).ThenBy(value => value.Component).ToArray();
    }

    static bool IsPlainRegister(Operand operand) => operand.IsRegister && !operand.Negated && !operand.Absolute;

    static int[][] Predecessors(List<Instruction> code)
    {
        int count = code.Count;
        var successors = Enumerable.Range(0, count).Select(i => new[] { i + 1 }).ToArray();
        var branches = new Stack<(int Head, int Else)>();
        var loops = new Stack<(int Head, List<int> Breaks)>();
        for (int i = 0; i < count; i++)
        {
            switch (code[i].Opcode)
            {
                case "if_nz" or "if_z":
                    branches.Push((i, -1));
                    break;
                case "else":
                    branches.Push((branches.Pop().Head, i));
                    break;
                case "endif":
                    var (head, other) = branches.Pop();
                    successors[head] = [head + 1, other < 0 ? i + 1 : other + 1];
                    if (other >= 0) successors[other] = [i + 1];
                    break;
                case "loop":
                    loops.Push((i, []));
                    break;
                case "break" or "breakc_nz" or "breakc_z":
                    loops.Peek().Breaks.Add(i);
                    break;
                case "continue" or "continuec_nz" or "continuec_z":
                    int start = loops.Peek().Head + 1;
                    successors[i] = code[i].Opcode == "continue" ? [start] : [start, i + 1];
                    break;
                case "endloop":
                    var loop = loops.Pop();
                    successors[i] = [loop.Head + 1];
                    foreach (int exit in loop.Breaks)
                        successors[exit] = code[exit].Opcode == "break" ? [i + 1] : [i + 1, exit + 1];
                    break;
                case "ret":
                    successors[i] = [];
                    break;
            }
        }

        var prev = Enumerable.Range(0, count).Select(_ => new List<int>()).ToArray();
        if (count == 0) return [];
        prev[0].Add(-1);
        var reached = new HashSet<int>();
        var pending = new Stack<int>();
        pending.Push(0);
        while (pending.TryPop(out int i))
        {
            if (!reached.Add(i)) continue;
            foreach (int next in successors[i].Where(next => next < count).Distinct())
            {
                prev[next].Add(i);
                pending.Push(next);
            }
        }
        return prev.Select(edges => edges.ToArray()).ToArray();
    }
}

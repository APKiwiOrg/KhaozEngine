using System;
using System.Collections.Generic;
using System.Linq;
using static KhaozEngine.Tests.Gpu.TemporalVisibilityDxbc;
using Value = KhaozEngine.Tests.Gpu.TemporalDxbcReachingDefinitions.Value;

namespace KhaozEngine.Tests.Gpu;

internal sealed class TemporalDxbcLockGate(List<Instruction> code, TemporalDxbcReachingDefinitions definitions)
{
    internal readonly record struct Barrier(int Index, int Lane, string Input);

    internal static IEnumerable<Barrier> ReadBarriers(List<Instruction> code, TemporalDxbcReachingDefinitions definitions,
        IReadOnlySet<int> shifts)
    {
        if (shifts.Count == 0) yield break;
        for (int i = 0; i < code.Count; i++)
        {
            Instruction instruction = code[i];
            if (instruction.Opcode != "or") continue;
            foreach (int lane in Operand.Parse(instruction.Destinations.Single()).Mask())
            {
                int sign = Array.FindIndex(instruction.Sources, source =>
                    definitions.Read(i, source, lane) is { Length: > 0 } incoming
                    && incoming.All(value => shifts.Contains(value.Index)));
                if (sign >= 0) yield return new(i, lane, instruction.Sources[1 - sign]);
            }
        }
    }

    internal bool Grades(int head, bool then, IReadOnlyList<Barrier> barriers)
    {
        if (head < 0 || !then || code[head].Opcode != "if_nz") return false;
        var roots = new Dictionary<Value, Value[]>();
        foreach (var (index, lane, input) in barriers)
        {
            var destination = Operand.Parse(code[index].Destinations.Single());
            var values = definitions.Read(index, input, lane);
            if (values.Length > 0 && values.All(value => value.Index < head))
                roots.Add(new(index, destination.Name, lane), values);
        }
        var last = barriers[^1];
        if (definitions.Read(last.Index, last.Input, last.Lane) is not [var product]
            || code[product.Index].Opcode != "mul")
            return false;
        var lockRoots = code[product.Index].Sources.Select(source => definitions.Read(product.Index, source, product.Component))
            .Where(values => values is [var value] && roots.ContainsKey(value)).Select(values => values[0]).ToArray();
        if (lockRoots.Length != 1 || roots.Count != 4) return false;
        Value[][] required = [roots[lockRoots[0]], .. roots.Where(pair => pair.Key != lockRoots[0]).Select(pair => pair.Value)];
        for (int i = 0; i < required.Length; i++)
            if (required.Skip(i + 1).Any(other => other.SequenceEqual(required[i]))) return false;

        var cache = new Dictionary<Value, int>();
        return ReadPredicate(head, code[head].Sources.Single(), 0) == (1 << required.Length) - 1
            && MergesRelease(head, last, required[0]);

        int ReadPredicate(int before, string input, int component)
        {
            int checks = 0;
            foreach (var definition in definitions.Read(before, input, component))
            {
                int alternative = ReadChecks(definition);
                if (alternative == 0 || checks != 0 && checks != alternative) return 0;
                checks = alternative;
            }
            return checks;
        }

        int ReadChecks(Value condition)
        {
            if (cache.TryGetValue(condition, out int cached)) return cached;
            cache.Add(condition, 0);
            Instruction step = code[condition.Index];
            int checks = 0;
            if (step.Opcode == "or")
            {
                int left = ReadPredicate(condition.Index, step.Sources[0], condition.Component);
                int right = ReadPredicate(condition.Index, step.Sources[1], condition.Component);
                if (left != 0 && right != 0 && (left & right) == 0) checks = left | right;
            }
            else if (step.Opcode == "ine" && ComparedInput(step, condition.Component, "0") is { } lockBits
                && SourceRole(condition, lockBits) == 0)
                checks = 1;
            else if (step.Opcode == "ieq" && ComparedInput(step, condition.Component, "0x7f800000") is { } exponent)
                checks = ExponentChecks(condition, exponent);
            return cache[condition] = checks;
        }

        int ExponentChecks(Value condition, string exponent)
        {
            int role = -1;
            foreach (var masked in definitions.Read(condition.Index, exponent, condition.Component))
            {
                if (code[masked.Index].Opcode != "and"
                    || ComparedInput(code[masked.Index], masked.Component, "0x7f800000") is not { } input)
                    return 0;
                int alternative = SourceRole(masked, input);
                if (alternative <= 0 || role >= 0 && alternative != role) return 0;
                role = alternative;
            }
            return role < 0 ? 0 : 1 << role;
        }

        int SourceRole(Value test, string input)
        {
            var values = definitions.Read(test.Index, input, test.Component);
            return Array.FindIndex(required, root => root.SequenceEqual(values));
        }
    }

    bool MergesRelease(int head, Barrier last, Value[] lockRoots)
    {
        int merge = definitions.MergeAfter(head);
        if (merge < 0) return false;
        string register = Operand.Parse(code[last.Index].Destinations.Single()).Name;
        var ordered = new Value(last.Index, register, last.Lane);
        var incoming = definitions.Read(merge, register, last.Lane);
        return incoming.Length > 1 && incoming.Contains(ordered) && incoming.All(value =>
            value == ordered || value.Index < head && lockRoots.Contains(value)
            || code[value.Index].Opcode == "mov" && code[value.Index].Sources is [var source]
                && Operand.Parse(source).Literal(value.Component) is "0" or "0.000000" or "0x00000000");
    }

    static string? ComparedInput(Instruction step, int component, string literal)
    {
        for (int i = 0; i < step.Sources.Length; i++)
            if (Operand.Parse(step.Sources[i]).Literal(component) == literal)
                return step.Sources[1 - i];
        return null;
    }

}

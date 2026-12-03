using System;
using System.Collections.Generic;
using System.Linq;
using static KhaozEngine.Tests.Gpu.TemporalVisibilityDxbc;
using Value = KhaozEngine.Tests.Gpu.TemporalDxbcReachingDefinitions.Value;

namespace KhaozEngine.Tests.Gpu;

internal sealed class TemporalDxbcLockGate(List<Instruction> code)
{
    readonly TemporalDxbcReachingDefinitions _definitions = new(code);

    internal bool Grades(int head, bool then, IReadOnlyList<(int Index, string Sign)> barriers)
    {
        if (head < 0 || !then || code[head].Opcode != "if_nz") return false;
        var roots = new Dictionary<Value, Value[]>();
        foreach (var (index, sign) in barriers)
        {
            var step = code[index];
            var destination = Operand.Parse(step.Destinations.Single());
            var signOperand = Operand.Parse(sign);
            foreach (int component in destination.Mask())
            {
                string input = Input(step, signOperand, component);
                var values = _definitions.Read(index, input, component);
                if (values.Length > 0 && values.All(value => value.Index < head))
                    roots.Add(new(index, destination.Name, component), values);
            }
        }
        var last = barriers[^1];
        int lane = Operand.Parse(code[last.Index].Destinations.Single()).Mask().Single();
        if (_definitions.Read(last.Index, Input(code[last.Index], Operand.Parse(last.Sign), lane), lane) is not [var product]
            || code[product.Index].Opcode != "mul")
            return false;
        var lockRoots = code[product.Index].Sources.Select(source => _definitions.Read(product.Index, source, product.Component))
            .Where(values => values is [var value] && roots.ContainsKey(value)).Select(values => values[0]).ToArray();
        if (lockRoots.Length != 1 || roots.Count != 4) return false;
        Value[][] required = [roots[lockRoots[0]], .. roots.Where(pair => pair.Key != lockRoots[0]).Select(pair => pair.Value)];
        for (int i = 0; i < required.Length; i++)
            if (required.Skip(i + 1).Any(other => other.SequenceEqual(required[i]))) return false;

        var cache = new Dictionary<Value, int>();
        return ReadPredicate(head, code[head].Sources.Single(), 0) == (1 << required.Length) - 1;

        int ReadPredicate(int before, string input, int component)
        {
            int checks = 0;
            foreach (var definition in _definitions.Read(before, input, component))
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
            foreach (var masked in _definitions.Read(condition.Index, exponent, condition.Component))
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
            var values = _definitions.Read(test.Index, input, test.Component);
            return Array.FindIndex(required, root => root.SequenceEqual(values));
        }
    }

    static string Input(Instruction step, Operand sign, int component)
        => step.Sources.Single(source =>
        {
            Operand operand = Operand.Parse(source);
            return operand.Name != sign.Name || operand.Component(component) != sign.Component(0);
        });

    static string? ComparedInput(Instruction step, int component, string literal)
    {
        for (int i = 0; i < step.Sources.Length; i++)
            if (Operand.Parse(step.Sources[i]).Literal(component) == literal)
                return step.Sources[1 - i];
        return null;
    }

}

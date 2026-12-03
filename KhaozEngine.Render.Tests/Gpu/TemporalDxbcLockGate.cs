using System;
using System.Collections.Generic;
using System.Linq;
using static KhaozEngine.Tests.Gpu.TemporalVisibilityDxbc;

namespace KhaozEngine.Tests.Gpu;

internal sealed class TemporalDxbcLockGate(List<Instruction> code)
{
    readonly record struct Value(int Index, string Register, int Component);

    internal bool Grades(int head, bool then, IReadOnlyList<(int Index, string Sign)> barriers)
    {
        if (head < 0 || !then || code[head].Opcode != "if_nz") return false;
        var roots = new Dictionary<Value, Value>();
        foreach (var (index, sign) in barriers)
        {
            var step = code[index];
            var destination = Operand.Parse(step.Destinations.Single());
            var signOperand = Operand.Parse(sign);
            foreach (int component in destination.Mask())
            {
                string input = Input(step, signOperand, component);
                if (Read(index, input, component) is { } value && value.Index < head)
                    roots.Add(new(index, destination.Name, component), value);
            }
        }
        var last = barriers[^1];
        int lane = Operand.Parse(code[last.Index].Destinations.Single()).Mask().Single();
        if (Read(last.Index, Input(code[last.Index], Operand.Parse(last.Sign), lane), lane) is not { } product
            || code[product.Index].Opcode != "mul")
            return false;
        var lockRoots = code[product.Index].Sources.Select(source => Read(product.Index, source, product.Component))
            .OfType<Value>().Where(roots.ContainsKey).Select(value => roots[value]).ToArray();
        if (lockRoots.Length != 1 || roots.Count != 4 || roots.Values.Distinct().Count() != 4) return false;

        var finite = new List<Value>();
        var nonzero = new List<Value>();
        return ReadPredicate(head, code[head].Sources.Single(), 0, finite, nonzero)
            && nonzero.SequenceEqual(lockRoots)
            && finite.Count == 3
            && finite.ToHashSet().SetEquals(roots.Values.Except(lockRoots));
    }

    static string Input(Instruction step, Operand sign, int component)
        => step.Sources.Single(source =>
        {
            Operand operand = Operand.Parse(source);
            return operand.Name != sign.Name || operand.Component(component) != sign.Component(0);
        });

    bool ReadPredicate(int before, string source, int component, List<Value> finite, List<Value> nonzero)
    {
        if (Read(before, source, component) is not { } condition) return false;
        Instruction step = code[condition.Index];
        if (step.Opcode == "or")
            return step.Sources.All(input => ReadPredicate(condition.Index, input, condition.Component, finite, nonzero));
        if (step.Opcode == "ine" && ComparedInput(step, condition.Component, "0") is { } lockBits
            && Read(condition.Index, lockBits, condition.Component) is { } value)
        {
            nonzero.Add(value);
            return true;
        }
        if (step.Opcode == "ieq" && ComparedInput(step, condition.Component, "0x7f800000") is { } exponent
            && Read(condition.Index, exponent, condition.Component) is { } masked
            && code[masked.Index].Opcode == "and"
            && ComparedInput(code[masked.Index], masked.Component, "0x7f800000") is { } input
            && Read(masked.Index, input, masked.Component) is { } raw)
        {
            finite.Add(raw);
            return true;
        }
        return false;
    }

    static string? ComparedInput(Instruction step, int component, string literal)
    {
        for (int i = 0; i < step.Sources.Length; i++)
            if (Operand.Parse(step.Sources[i]).Literal(component) == literal)
                return step.Sources[1 - i];
        return null;
    }

    Value? Read(int before, string source, int component)
    {
        var operand = Operand.Parse(source);
        if (!operand.IsRegister || operand.Negated || operand.Absolute) return null;
        int lane = operand.Component(component);
        for (int i = before - 1; i >= 0; i--)
        {
            if (!code[i].Destinations.Select(Operand.Parse).Any(dest => dest.Name == operand.Name && dest.Mask().Contains(lane)))
                continue;
            return code[i].Opcode == "mov" && Operand.Parse(code[i].Sources.Single()).IsRegister
                ? Read(i, code[i].Sources.Single(), lane) : new Value(i, operand.Name, lane);
        }
        return null;
    }
}

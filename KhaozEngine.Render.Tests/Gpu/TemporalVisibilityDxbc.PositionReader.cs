using System;
using System.Collections.Generic;
using System.Linq;
using Value = KhaozEngine.Tests.Gpu.TemporalDxbcReachingDefinitions.Value;

namespace KhaozEngine.Tests.Gpu;

internal static partial class TemporalVisibilityDxbc
{
    sealed class PositionReader(List<Instruction> code, CoordinateOperand? coordinate = null)
    {
        readonly TemporalDxbcReachingDefinitions _definitions = new(code);

        internal List<Chain> Found()
        {
            var chains = new List<Chain>();
            for (int at = 0; at < code.Count; at++)
                foreach (int lane in PositionComponents(at))
                    if (Read(at, lane) is { } found) chains.Add(new(found, code[at].Depth));
            return chains;
        }

        IEnumerable<int> PositionComponents(int at)
        {
            Instruction step = code[at];
            if (step.Destinations.Length != 1) yield break;
            foreach (int lane in Operand.Parse(step.Destinations[0]).Mask())
            {
                if (step.Opcode == "mad" && step.Sources.Length == 3
                    && Operand.Parse(step.Sources[1]).IsConstant && Operand.Parse(step.Sources[2]).Literal(lane) == MinusHalf
                    || step.Opcode == "add" && step.Sources.Length == 2 && Scaled(at, lane).Length > 0)
                    yield return lane;
            }
        }

        (Value Producer, Operand Scale, Operand Input)[] Scaled(int at, int lane)
        {
            var sources = code[at].Sources.Select(Operand.Parse).ToArray();
            for (int i = 0; i < sources.Length; i++)
            {
                Operand value = sources[1 - i];
                if (sources[i].Literal(lane) != MinusHalf || !CanFollow(value)) continue;
                var producers = _definitions.Read(at, value, lane).Select(ScaleFrom).ToArray();
                if (producers.All(item => item.HasValue)) return producers.OfType<(Value, Operand, Operand)>().ToArray();
            }
            return [];
        }

        (Value, Operand, Operand)? ScaleFrom(Value value)
        {
            Instruction step = code[value.Index];
            if (step.Opcode != "mul" || step.Sources.Length != 2) return null;
            var operands = step.Sources.Select(Operand.Parse).ToArray();
            for (int i = 0; i < operands.Length; i++)
                if (operands[i].IsConstant && CanFollow(operands[1 - i]))
                    return (value, operands[i], operands[1 - i]);
            return null;
        }

        string? Read(int at, int lane)
        {
            Instruction last = code[at];
            if (last.Opcode == "mad")
            {
                Operand scale = Operand.Parse(last.Sources[1]), chain = Operand.Parse(last.Sources[0]);
                if (!CanFollow(chain)) return null;
                string? found = AfterDivision(at, chain, lane, 4);
                return found is null ? null : $"{found} > {Marked(last, lane)} {scale.Kind(lane)} l({MinusHalf})";
            }
            return TemporalDxbcReachingDefinitions.Agree(Scaled(at, lane).Select(mul =>
            {
                var (producer, scale, input) = mul;
                string? found = AfterDivision(producer.Index, input, producer.Component, 4);
                return found is null ? null : $"{found} > {Marked(code[producer.Index], producer.Component)} "
                    + $"{scale.Kind(producer.Component)} > {Marked(last, lane)} l({MinusHalf})";
            }));
        }

        string? AfterDivision(int at, Operand chain, int lane, int adds)
            => TemporalDxbcReachingDefinitions.Agree(_definitions.Read(at, chain, lane).Select(value =>
            {
                Instruction step = code[value.Index];
                if (step.Opcode != "div" || step.Sources.Length != 2)
                    return ReadAdd(value, adds, AfterDivision, coordinate);
                Operand dividend = Operand.Parse(step.Sources[0]), divisor = Operand.Parse(step.Sources[1]);
                if (!CanFollow(dividend) || !divisor.IsConstant) return null;
                string? head = BeforeDivision(value.Index, dividend, value.Component, 3);
                return head is null ? null : $"{head} > {Marked(step, value.Component)} {divisor.Kind(value.Component)}";
            }));

        string? BeforeDivision(int at, Operand chain, int lane, int adds)
            => TemporalDxbcReachingDefinitions.Agree(_definitions.Read(at, chain, lane).Select(value =>
                code[value.Index].Opcode == "itof" ? Marked(code[value.Index], value.Component)
                    : ReadAdd(value, adds, BeforeDivision)));

        string? ReadAdd(Value value, int adds, Func<int, Operand, int, int, string?> previous,
            CoordinateOperand? normalize = null)
        {
            Instruction step = code[value.Index];
            if (step.Opcode != "add" || step.Sources.Length != 2 || adds == 0) return null;
            var operands = step.Sources.Select(Operand.Parse).ToArray();
            for (int i = 0; i < operands.Length; i++)
            {
                Operand along = operands[i], beside = operands[1 - i];
                if (!CanFollow(along)) continue;
                string? before = previous(value.Index, along, value.Component, adds - 1);
                if (before is not null)
                    return $"{before} > {Marked(step, value.Component)} {normalize?.Invoke(code, value.Index, beside, value.Component)
                        ?? Beside(value.Index, beside, value.Component)}";
            }
            return null;
        }

        string Beside(int at, Operand operand, int lane)
        {
            string kind = operand.Kind(lane);
            if (!operand.IsRegister) return kind;
            string? source = TemporalDxbcReachingDefinitions.Agree(_definitions.Read(at, operand, lane).Select(Provenance));
            return $"{kind}({source ?? "?"})";
        }

        string Provenance(Value value)
        {
            Instruction step = code[value.Index];
            var sources = step.Sources.Select(Operand.Parse).ToArray();
            if (step.Opcode == "mov" && sources is [var moved] && !moved.IsRegister) return moved.Kind(value.Component);
            return step.Opcode != "mov" && sources.Length > 0 && sources.All(o => !o.IsRegister)
                ? step.Opcode + " " + string.Join(" ", sources.Select(o => o.Kind(value.Component))) : step.Opcode;
        }

        internal List<string> Unread()
        {
            var unread = new List<string>();
            for (int at = 0; at < code.Count; at++)
            {
                Instruction last = code[at];
                if (last.Destinations.Length != 1 || last.Opcode is not ("mad" or "add")) continue;
                int[] candidates = last.Opcode == "mad" && last.Sources.Length == 3
                    ? Operand.Parse(last.Destinations[0]).Mask().Where(lane =>
                        Operand.Parse(last.Sources[2]).Literal(lane) == MinusHalf).ToArray()
                    : PositionComponents(at).ToArray();
                foreach (int lane in candidates)
                {
                    if (PositionComponents(at).Contains(lane) && Read(at, lane) is not null) continue;
                    var behind = new List<string> { Text(last) };
                    var traced = new HashSet<Value>();
                    AddSources(at, lane);
                    unread.Add($"component {"xyzw"[lane]}: " + string.Join(" < ", behind));

                    void AddSources(int instruction, int component)
                    {
                        Operand? first = code[instruction].Sources.Select(Operand.Parse).FirstOrDefault(o => o.IsRegister);
                        if (first is null || behind.Count >= 9) return;
                        foreach (var source in _definitions.Read(instruction, first, component))
                        {
                            if (behind.Count >= 9 || !traced.Add(source)) continue;
                            behind.Add(Text(code[source.Index]));
                            AddSources(source.Index, source.Component);
                        }
                    }
                }
            }
            return unread;
        }

        static bool CanFollow(Operand operand) => operand.IsRegister && !operand.Negated && !operand.Absolute;

        static string Marked(Instruction step, int component)
            => step.Precise.Contains("xyzw"[component], StringComparison.Ordinal) ? step.Opcode + " [precise]" : step.Opcode;
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

internal static class WaterOpticsQuotientSpirv
{
    const uint Constant = 43, Load = 61, Store = 62, IAdd = 128, ISub = 130;
    const uint IEqual = 170, INotEqual = 171, UGreater = 172, UGreaterEqual = 174, ULess = 176, SLess = 177;
    const uint ShiftRight = 194, ShiftLeft = 196, BitwiseOr = 197, BitwiseAnd = 199;
    const uint Phi = 245, LoopMerge = 246, SelectionMerge = 247, Label = 248, Jump = 249, BranchIf = 250, Switch = 251;

    internal static void Verify(ReadOnlySpan<byte> bytes) => new Graph(bytes).Verify();

    internal static byte[] WithTwoBitShift(ReadOnlySpan<byte> bytes)
    {
        var graph = new Graph(bytes);
        var loop = graph.Loop(27);
        var shift = graph.Code.Skip(loop.Condition).Take(loop.Exit - loop.Condition).First(i => i.Op == ShiftLeft);
        uint shiftType = graph.Constants[shift.Args[3]].Args[0];
        uint two = graph.Constants.Values.First(i => i.Args[0] == shiftType && i.Args[2] == 2).Id;
        uint[] words = MemoryMarshal.Cast<byte, uint>(bytes).ToArray();
        words[shift.Offset + 4] = two;
        return MemoryMarshal.AsBytes(words.AsSpan()).ToArray();
    }

    internal static byte[] WithOverwrittenQuotient(ReadOnlySpan<byte> bytes)
    {
        var graph = new Graph(bytes);
        var load = graph.Verify();
        uint zero = graph.Constants.Values.First(i => i.Args[0] == load.Args[0] && i.Args[2] == 0).Id;
        var words = MemoryMarshal.Cast<byte, uint>(bytes);
        uint[] mutant = [..words[..load.Offset], (3u << 16) | Store, load.Args[2], zero, ..words[load.Offset..]];
        return MemoryMarshal.AsBytes(mutant.AsSpan()).ToArray();
    }

    sealed record Instruction(uint Op, uint[] Args, int Offset, uint Block)
    {
        internal uint Id => Args[1];
        internal IEnumerable<uint> Inputs => Args.Skip(2).Where((_, index) => index % 2 == 0);
        internal uint From(uint block) => Args[Array.IndexOf(Args, block, 3) - 1];
    }

    sealed class Graph
    {
        internal readonly List<Instruction> Code = [];
        internal readonly Dictionary<uint, Instruction> Constants;

        internal Graph(ReadOnlySpan<byte> bytes)
        {
            var words = MemoryMarshal.Cast<byte, uint>(bytes);
            Assert.Equal(0x07230203u, words[0]);
            uint block = 0;
            for (int offset = 5; offset < words.Length;)
            {
                int size = (int)(words[offset] >> 16);
                Assert.InRange(size, 1, words.Length - offset);
                uint op = words[offset] & 65535u;
                if (op == Label) block = words[offset + 1];
                Code.Add(new(op, words[(offset + 1)..(offset + size)].ToArray(), offset, block));
                offset += size;
            }
            Constants = Code.Where(i => i.Op == Constant && i.Args.Length == 3).ToDictionary(i => i.Id);
        }

        uint? Literal(uint id) => Constants.GetValueOrDefault(id)?.Args[2];

        internal (int Condition, int Exit, Instruction Header) Loop(int bound)
        {
            int condition = Code.IndexOf(Assert.Single(Code, i => i.Op is ULess or SLess && Literal(i.Args[3]) == bound));
            var loop = Code.Take(condition).Last(i => i.Op == LoopMerge);
            Assert.Equal(2u, loop.Args[2]); // DontUnroll.
            int exit = Code.FindIndex(condition, i => i.Op == Label && i.Block == loop.Args[0]);
            Assert.True(exit > condition);
            return (condition, exit, loop);
        }

        internal Instruction Verify()
        {
            var schedule = Loop(23);
            var quotient = Loop(27);
            Assert.InRange(quotient.Condition, schedule.Condition + 1, schedule.Exit - 1);
            Assert.InRange(quotient.Exit, quotient.Condition + 1, schedule.Exit - 1);
            var interpolation = Code.GetRange(schedule.Condition, schedule.Exit - schedule.Condition);
            Assert.DoesNotContain(interpolation, i => i.Op is 134 or 135 or 136 or 140 or 141);
            var selector = Assert.Single(interpolation, i => i.Op == Switch && i.Args.Length == 48);
            Assert.Equal(Code[schedule.Condition].Args[2], selector.Args[0]);
            Assert.Equal(Enumerable.Range(0, 23).Select(i => (uint)i), selector.Args.Skip(2).Where((_, i) => i % 2 == 0));

            var body = Code.GetRange(quotient.Condition, quotient.Exit - quotient.Condition);
            var compare = Assert.Single(body, i => i.Op == UGreaterEqual);
            (uint taken, uint skipped) = Branch(compare, body);
            var remainder = HeaderPhi(compare.Args[2], quotient.Header);
            var sub = Assert.Single(body, i => i.Op == ISub && i.Args[2..].SequenceEqual(compare.Args[2..]));
            var reduced = Assert.Single(body, i => i.Op == Phi && i.Inputs.Contains(sub.Id) && i.Inputs.Contains(remainder.Id));
            Assert.Equal(sub.Id, reduced.From(taken));
            Assert.Equal(remainder.Id, reduced.From(skipped));

            var shift = Assert.Single(body, i => i.Op == ShiftLeft && i.Args[2] != reduced.Id);
            var accumulator = HeaderPhi(shift.Args[2], quotient.Header);
            Assert.Contains(accumulator.Inputs, input => Literal(input) == 0);
            Assert.Equal(1u, Literal(shift.Args[3]));
            var bit = Assert.Single(body, i => i.Op == BitwiseOr && i.Args[2] == shift.Id && Literal(i.Args[3]) == 1);
            var quotientNext = Assert.Single(body, i => i.Op == Phi && i.Id == accumulator.From(quotient.Header.Args[1]));
            Assert.Equal(bit.Id, quotientNext.From(taken));
            Assert.Equal(shift.Id, quotientNext.From(skipped));

            var moreBits = Assert.Single(body, i => i.Op == INotEqual && i.Args[2] == Code[quotient.Condition].Args[2]
                && Literal(i.Args[3]) == 26);
            (taken, skipped) = Branch(moreBits, body);
            var remainderShift = Assert.Single(body, i => i.Op == ShiftLeft && i.Args[2] == reduced.Id);
            Assert.Equal(1u, Literal(remainderShift.Args[3]));
            var remainderNext = Assert.Single(body, i => i.Op == Phi && i.Id == remainder.From(quotient.Header.Args[1]));
            Assert.Equal(remainderShift.Id, remainderNext.From(taken));
            Assert.Equal(reduced.Id, remainderNext.From(skipped));

            var after = Code.GetRange(quotient.Exit, schedule.Exit - quotient.Exit);
            var stickyTest = Assert.Single(after.Where(i => i.Block == quotient.Header.Args[0]),
                i => i.Op == INotEqual && i.Args[2] == remainder.Id && Literal(i.Args[3]) == 0);
            (taken, skipped) = Branch(stickyTest, after);
            var sticky = Assert.Single(after, i => i.Op == BitwiseOr && i.Block == taken
                && i.Args[2] == accumulator.Id && Literal(i.Args[3]) == 1);
            var stickyResult = Assert.Single(after, i => i.Op == Phi && i.Inputs.Contains(sticky.Id));
            Assert.Equal(sticky.Id, stickyResult.From(taken));
            Assert.Equal(accumulator.Id, stickyResult.From(skipped));

            var forwardingLoad = VerifyRoundAndResult(after, stickyResult.Id, schedule.Header);
            VerifyOrientationLoops();
            return forwardingLoad;
        }

        Instruction VerifyRoundAndResult(List<Instruction> after, uint sticky, Instruction schedule)
        {
            var roundedInput = Assert.Single(after, i => i.Op == Phi && i.Inputs.Contains(sticky));
            var tail = WithLiteral(after, BitwiseAnd, roundedInput.Id, 7);
            var mantissa = WithLiteral(after, ShiftRight, roundedInput.Id, 3);
            var greater = WithLiteral(after, UGreater, tail.Id, 4);
            var equal = WithLiteral(after, IEqual, tail.Id, 4);
            var odd = WithLiteral(after, BitwiseAnd, mantissa.Id, 1);
            var oddTest = WithLiteral(after, INotEqual, odd.Id, 0);
            var increment = WithLiteral(after, IAdd, mantissa.Id, 1);
            var incrementChoice = Assert.Single(after, i => i.Op == BranchIf && i.Args[1] == increment.Block);
            uint choiceId = incrementChoice.Args[0];
            foreach (uint test in new[] { greater.Id, equal.Id, oddTest.Id })
                Assert.True(DependsOn(choiceId, test, after, true), "Nearest-even increment lost a rounding condition.");
            var rounded = Assert.Single(after, i => i.Op == Phi && i.Inputs.Contains(mantissa.Id) && i.Inputs.Contains(increment.Id));
            var normal = WithLiteral(after, ShiftRight, rounded.Id, 1);
            var normalized = Assert.Single(after, i => i.Op == Phi && i.Inputs.Contains(rounded.Id) && i.Inputs.Contains(normal.Id));
            var fraction = WithLiteral(after, BitwiseAnd, normalized.Id, 0x7fffff);
            var pack = Assert.Single(after, i => i.Op == BitwiseOr && i.Args[3] == fraction.Id);

            var destinations = Code.Where(i => i.Op == Phi && i.Block == schedule.Block).ToArray();
            Assert.Equal(17, destinations.Length);
            var packed = LoadFromLastStore(after, pack.Id);
            var returned = LoadFromLastStore(after, packed.Id);
            var forwarded = Assert.Single(after.Where(i => i.Op == Phi && i.Inputs.Count() == 2),
                i => i.Inputs.Contains(returned.Id));
            Assert.Equal(returned.Id, forwarded.From(returned.Block));
            var result = Assert.Single(after.Where(i => i.Op == Phi && i.Inputs.Count() == 2),
                i => i.Inputs.Contains(forwarded.Id));
            Assert.Equal(forwarded.Id, result.From(forwarded.Block));
            int written = destinations.Count(slot => after.Any(i => i.Op == Phi && i.Id == slot.From(schedule.Args[1])
                && i.Inputs.Contains(result.Id) && i.Inputs.Contains(slot.Id)));
            Assert.Equal(16, written);
            return returned;
        }

        static Instruction LoadFromLastStore(List<Instruction> code, uint value)
        {
            var expected = Assert.Single(code, i => i.Op == Store && i.Args[1] == value);
            uint variable = expected.Args[0];
            var load = Assert.Single(code, i => i.Op == Load && i.Args[2] == variable);
            var last = expected;
            uint block = expected.Block;
            int offset = expected.Offset;
            var visited = new HashSet<uint>();
            while (visited.Add(block))
            {
                var path = code.Where(i => i.Block == block && i.Offset > offset).ToArray();
                foreach (var instruction in path)
                {
                    if (ReferenceEquals(instruction, load))
                    {
                        Assert.Same(expected, last);
                        return load;
                    }
                    if (instruction.Op == Store && instruction.Args[0] == variable)
                        last = instruction;
                }

                // The normal pack flows through unconditional merge edges. The other predecessors
                // carry the separate overflow and signed-zero returns.
                var jump = path.Last();
                Assert.Equal(Jump, jump.Op);
                block = jump.Args[0];
                offset = 0;
            }

            throw new Xunit.Sdk.XunitException("The quotient forwarding path loops before the load.");
        }

        static bool DependsOn(uint id, uint input, List<Instruction> after, bool control, HashSet<uint>? visited = null)
        {
            if (id == input) return true;
            visited ??= [];
            if (!visited.Add(id)) return false;
            var definition = after.SingleOrDefault(i => i.Op == Phi && i.Id == id);
            if (definition is null) return false;
            if (definition.Inputs.Any(value => DependsOn(value, input, after, control, visited))) return true;
            return control && after.Where(i => i.Op == SelectionMerge && i.Args[0] == definition.Block)
                .Select(merge => after.Single(i => i.Op == BranchIf && i.Block == merge.Block).Args[0])
                .Any(condition => DependsOn(condition, input, after, control, visited));
        }

        Instruction WithLiteral(IEnumerable<Instruction> instructions, uint op, uint value, uint literal) =>
            Assert.Single(instructions, i => i.Op == op && i.Args[2] == value && Literal(i.Args[3]) == literal);

        Instruction HeaderPhi(uint id, Instruction loop) =>
            Assert.Single(Code, i => i.Op == Phi && i.Id == id && i.Block == loop.Block);

        static (uint Taken, uint Skipped) Branch(Instruction condition, IEnumerable<Instruction> code)
        {
            var branch = Assert.Single(code, i => i.Op == BranchIf && i.Block == condition.Block && i.Args[0] == condition.Id);
            return (branch.Args[1], branch.Args[2]);
        }

        void VerifyOrientationLoops()
        {
            var rolledTerms = Code.Where(i => i.Op is ULess or SLess && Literal(i.Args[3]) == 6)
                .Where(i => Code.Take(Code.IndexOf(i)).LastOrDefault(previous => previous.Op == LoopMerge) is { } loop
                    && loop.Args[2] == 2).ToArray();
            Assert.Equal(3, rolledTerms.Length);
        }
    }
}

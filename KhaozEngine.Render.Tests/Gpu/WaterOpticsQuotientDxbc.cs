using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

internal static class WaterOpticsQuotientDxbc
{
    [Flags]
    enum Value
    {
        None = 0, Quotient = 1, Remainder = 2, QuotientShift = 4, RemainderShift = 8,
        Compare = 16, Difference = 32, QuotientBit = 64, Sticky = 128, Tail = 256,
        Mantissa = 512, Half = 1024, Odd = 2048, Rounded = 4096, Fraction = 8192,
        Packed = 16384, Selected = 32768, Entry = 65536,
        Divisor = 131072, QuotientStep = 262144, StickyOne = 524288,
        FiniteExponent = 1048576, DivisionResult = 2097152,
        MustFacts = Entry | FiniteExponent | Packed | DivisionResult | Selected,
    }

    internal static void Verify(string listing) => Prove(listing, static _ => true);

    internal static void RejectCorruptedQuotient(string listing) => Prove(listing, proof =>
    {
        foreach (var update in proof.QuotientUpdates)
        {
            string mutant = WithTwoBitShift(listing, update);
            Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Verify(mutant));
        }
        var overwritten = ReplaceInstruction(listing, proof.Latch, $"\n  mov {proof.Slot}, l(0)\n" + proof.Latch.Text);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Verify(overwritten));
        return true;
    });

    internal static string WithTwoBitShift(string listing) =>
        Prove(listing, proof => WithTwoBitShift(listing, Assert.Single(proof.QuotientUpdates)));

    static string WithTwoBitShift(string listing, Doubling doubling)
    {
        var instruction = doubling.Instruction;
        if (doubling.ScaleOperand is not { } operand)
        {
            string lane = instruction.WriteRegister(doubling.Lane);
            return ReplaceInstruction(listing, instruction, instruction.Text + $"\n  ishl {lane}, {lane}, l(1)\n");
        }

        return ReplaceInstruction(listing, instruction, instruction.WithLiteralAt(operand, doubling.Lane, doubling.BadScale));
    }

    static string ReplaceInstruction(string listing, Instruction target, string replacement)
    {
        Assert.True(listing.AsSpan(target.Start).StartsWith(target.Text, StringComparison.Ordinal),
            $"DXBC mutation instruction was not found at its recorded offset: {target.Op}");
        Assert.NotEqual(target.Text, replacement);
        return listing[..target.Start] + replacement + listing[(target.Start + target.Text.Length)..];
    }

    sealed record Doubling(Instruction Instruction, int Lane, int InputOperand, int? ScaleOperand,
        string BadScale, int? BitOperand)
    {
        internal string? Input => Instruction.ReadRegister(InputOperand, Lane);
    }

    sealed record Proof(Doubling[] QuotientUpdates, Instruction Latch, string Slot);
    sealed record SlotWrite(string Selector, uint Number, string Register, Instruction Instruction, int Lane, int ResultOperand);

    static T Prove<T>(string listing, Func<Proof, T> validate)
    {
        string excerpt = FallbackExcerpt(listing);
        try
        {
            return validate(FindProof(listing, value => excerpt = value));
        }
        catch (Exception error) when (error is Xunit.Sdk.XunitException or InvalidOperationException
            or ArgumentException or IndexOutOfRangeException or FormatException or OverflowException)
        {
            const int maxExcerpt = 12_000;
            if (excerpt.Length > maxExcerpt)
                excerpt = excerpt[..(maxExcerpt / 2)] + "\n…\n" + excerpt[^(maxExcerpt / 2)..];
            throw new Xunit.Sdk.XunitException($"{error.Message}\nOptimized DXBC excerpt\n{excerpt}");
        }
    }

    static Proof FindProof(string listing, Action<string> reportExcerpt)
    {
        var code = Regex.Matches(listing, @"(?m)^\s*(?<op>[a-z][a-z0-9_]*)\b(?: +(?<args>[^\r\n]+))?\s*$")
            .Select(match => new Instruction(match.Groups["op"].Value,
                Operands.Matches(match.Groups["args"].Value).Select(arg => arg.Value.Trim()).ToArray(),
                match.Index, match.Value, match.Groups["args"].Index - match.Index)).ToArray();
        var loops = new List<(int Start, int End)>();
        var open = new Stack<int>();
        for (int i = 0; i < code.Length; i++)
        {
            if (code[i].Op == "loop") open.Push(i);
            if (code[i].Op == "endloop") loops.Add((open.Pop(), i));
        }
        var bounded = loops.Where(range => code[(range.Start + 1)..range.End].Any(i =>
            i.Op is "ilt" or "ige" or "ult" or "uge" or "ieq" or "ine" && (i.Literal(26) || i.Literal(27))));
        var loop = Assert.Single(bounded, range => !bounded.Any(inner => inner.Start > range.Start && inner.End < range.End));
        var body = code[(loop.Start + 1)..loop.End];
        var enclosing = loops.Where(candidate => candidate.Start < loop.Start && candidate.End > loop.End)
            .MaxBy(candidate => candidate.Start);
        string loopText = Excerpt(code[loop.Start..(loop.End + 1)].Select(i => i.Text), 26, 26);
        reportExcerpt("Quotient loop\n" + loopText);
        Assert.True(enclosing.End > loop.End, "The quotient must feed a retained interpolation loop.");
        var resultPath = code[(loop.End + 1)..enclosing.End];
        string routeText = Excerpt(resultPath.Select(i => i.Text), 48, 42);
        string excerpt = "Quotient loop\n" + loopText + "\nResult path to interpolation latch\n" + routeText;
        reportExcerpt(excerpt);
        Assert.DoesNotContain(body, i => i.Op is "div" or "rcp");
        var shifts = body.SelectMany(i => i.DestinationLanes().Select(lane => MatchDoubling(i, lane)))
            .OfType<Doubling>().Where(candidate => candidate.Input is not null).ToArray();
        var indexedSlots = IndexedWrites(resultPath);
        var slots = indexedSlots.Count == 0
            ? LiveInputs(code[(enclosing.Start + 1)..loop.Start])
            : indexedSlots.Values.Select(slot => slot.Register).ToHashSet(StringComparer.Ordinal);
        var comparisons = body.Where(i => i.Op == "uge").SelectMany(i => i.DestinationLanes().Select(lane =>
            (Remainder: i.ReadRegister(1, lane), Divisor: i.ReadRegister(2, lane)))).Distinct().ToArray();

        int recurrenceMatches = 0;
        var proofs = new List<Proof>();
        foreach (var quotient in shifts.GroupBy(candidate => candidate.Input!))
        foreach (var remainder in shifts.Where(candidate => candidate.Input != quotient.Key))
        foreach (var (remainderInput, divisor) in comparisons)
        {
            if (remainderInput is null || divisor is null || remainderInput == divisor
                || quotient.Key == remainderInput || quotient.Key == divisor) continue;
            var updates = quotient.ToArray();
            var flow = new Flow
            {
                [quotient.Key] = Value.Quotient,
                [remainderInput] = Value.Remainder,
                [divisor] = Value.Divisor,
            };
            foreach (var instruction in body)
                flow.Apply(instruction, updates, remainder);

            if (!Includes(flow[quotient.Key], Value.QuotientStep)
                || !Includes(flow[remainderInput], Value.RemainderShift | Value.Difference)) continue;

            recurrenceMatches++;
            flow = new Flow(slots, indexedSlots) { [quotient.Key] = Value.Quotient, [remainderInput] = Value.Remainder };
            foreach (var instruction in resultPath)
                flow.Apply(instruction);
            string[] written = slots.Where(slot => Includes(flow[slot], Value.Selected)).ToArray();
            if (written.Length != 0 && (indexedSlots.Count == 0 || written.Length == slots.Count)
                && flow.TargetedSlots.IsSubsetOf(written))
                proofs.Add(new(updates, code[enclosing.End], written[0]));
        }
        reportExcerpt($"Doubling lanes {shifts.Length}, coupled backedges {recurrenceMatches}, verified slots {proofs.Count}\n" + excerpt);
        return Assert.Single(proofs.Distinct());
    }

    static Doubling? MatchDoubling(Instruction instruction, int lane)
    {
        if (instruction.Op == "ishl" && instruction.LiteralAt(2, lane, 1))
            return new(instruction, lane, 1, 2, "2", null);
        if (instruction.Op == "iadd" && instruction.ReadRegister(1, lane) is { } source
            && source == instruction.ReadRegister(2, lane)
            && !instruction.Arguments[1].StartsWith('-') && !instruction.Arguments[2].StartsWith('-'))
            return new(instruction, lane, 1, null, "", null);
        if (instruction.Op is "imad" or "umad")
        {
            if (instruction.LiteralAt(2, lane, 2)) return new(instruction, lane, 1, 2, "4", 3);
            if (instruction.LiteralAt(1, lane, 2)) return new(instruction, lane, 2, 1, "4", 3);
        }
        if (instruction.Op == "bfi" && instruction.LiteralAt(1, lane, 31) && instruction.LiteralAt(2, lane, 1))
            return new(instruction, lane, 3, 2, "2", 4);
        return null;
    }

    static string FallbackExcerpt(string listing)
    {
        string[] lines = listing.Split('\n');
        int bound = Array.FindIndex(lines, line => Regex.IsMatch(line,
            @"\b(?:ige|ilt|uge|ult|ieq|ine)\b.*\bl\((?:26|27|0x0*1[ab])[,)]"));
        return Excerpt(lines.Skip(Math.Max(0, bound - 22)).Take(155), 90, 30);
    }

    static string Excerpt(IEnumerable<string> lines, int head, int tail)
    {
        var text = lines.Select(line => line.Trim()).ToArray();
        if (text.Length <= head + tail) return string.Join('\n', text);
        return string.Join('\n', text[..head].Append($"… ({text.Length - head - tail} instructions omitted)")
            .Concat(text[^tail..]));
    }

    static Dictionary<(Instruction, int), SlotWrite> IndexedWrites(IEnumerable<Instruction> instructions)
    {
        var comparisons = new Dictionary<string, (string Selector, uint Number)>(StringComparer.Ordinal);
        var writes = new List<SlotWrite>();
        foreach (var instruction in instructions)
        {
            int[] lanes = instruction.DestinationLanes().ToArray();
            if (instruction.Op == "movc")
            {
                foreach (int lane in lanes)
                {
                    string destination = instruction.WriteRegister(lane);
                    if (instruction.ReadRegister(1, lane) is not { } predicate) continue;
                    if (instruction.ReadRegister(3, lane) == destination
                        && comparisons.TryGetValue(predicate, out var comparison))
                        writes.Add(new(comparison.Selector, comparison.Number, destination, instruction, lane, 2));
                    if (instruction.ReadRegister(2, lane) == destination)
                        writes.Add(new(predicate, 0, destination, instruction, lane, 3));
                }
            }
            foreach (int lane in lanes)
            {
                string destination = instruction.WriteRegister(lane);
                comparisons.Remove(destination);
                if (instruction.Op == "ieq" && instruction.ReadRegister(1, lane) is { } selector
                    && instruction.LiteralValue(2, lane) is uint number && number is > 0 and < 16)
                    comparisons[destination] = (selector, number);
            }
        }

        var indexed = writes.GroupBy(write => write.Selector)
            .SingleOrDefault(group => group.Where(write => write.Number != 0).Select(write => write.Number).Distinct().Count() >= 2);
        if (indexed is null) return [];
        Assert.Equal(Enumerable.Range(0, 16).Select(number => (uint)number), indexed.Select(write => write.Number).Order());
        Assert.Equal(16, indexed.Select(write => write.Register).Distinct().Count());
        return indexed.ToDictionary(write => (write.Instruction, write.Lane));
    }

    static HashSet<string> LiveInputs(IEnumerable<Instruction> prefix)
    {
        var inputs = new HashSet<string>(StringComparer.Ordinal);
        var written = new HashSet<string>(StringComparer.Ordinal);
        foreach (var instruction in prefix)
        {
            int[] lanes = instruction.DestinationLanes().ToArray();
            foreach (int lane in lanes)
                for (int operand = 1; operand < instruction.Arguments.Length; operand++)
                    if (instruction.ReadRegister(operand, lane) is { } register && !written.Contains(register))
                        inputs.Add(register);
            foreach (int lane in lanes)
                written.Add(instruction.WriteRegister(lane));
        }
        return inputs;
    }

    sealed class Flow(HashSet<string>? interpolationSlots = null,
        Dictionary<(Instruction, int), SlotWrite>? indexedSlots = null)
    {
        Dictionary<string, Value> _values = [];
        int _skippedAlternative;
        readonly Stack<(Value Condition, Dictionary<string, Value> Before, Dictionary<string, Value>? Taken)> _branches = [];

        internal HashSet<string> TargetedSlots { get; } = new(StringComparer.Ordinal);

        internal Value this[string lane]
        {
            get => _values.GetValueOrDefault(lane, Value.Entry);
            set => _values[lane] = value;
        }

        internal void Apply(Instruction instruction, Doubling[]? quotient = null, Doubling? remainder = null)
        {
            if (_skippedAlternative != 0)
            {
                if (instruction.Op is "if_nz" or "if_z") _skippedAlternative++;
                else if (instruction.Op == "endif") _skippedAlternative--;
                return;
            }

            switch (instruction.Op)
            {
                case "if_nz":
                case "if_z":
                    _branches.Push((Read(instruction, 0, 0), new(_values), null));
                    return;
                case "else":
                    if (_branches.TryPop(out var preceding))
                    {
                        _branches.Push((preceding.Condition, preceding.Before, _values));
                        _values = new(preceding.Before);
                    }
                    else if (interpolationSlots is not null)
                    {
                        // The trace begins inside the division arm, after its opening conditional.
                        _skippedAlternative = 1;
                    }
                    return;
                case "endif":
                    if (_branches.TryPop(out var branch))
                        JoinBranches(branch.Taken ?? branch.Before);
                    return;
                case "loop":
                case "endloop":
                case "switch":
                case "case":
                case "breakc_nz":
                case "breakc_z":
                case "continuec_nz":
                case "continuec_z":
                    return;
            }

            string op = instruction.Op;
            var control = _branches.Aggregate(Value.None, (value, branch) => value | branch.Condition);
            var writes = new List<(string Lane, Value Result)>();
            foreach (int lane in instruction.DestinationLanes())
            {
                string destination = instruction.WriteRegister(lane);
                var sources = Enumerable.Range(1, instruction.Arguments.Length - 1)
                    .Select(operand => Read(instruction, operand, lane)).ToArray();
                bool select = op == "movc";
                var data = select ? sources[1..] : sources;
                Value input = data.Aggregate(Value.None, (left, right) => left | right);
                Value predicate = control | (select ? sources[0] : Value.None);
                Value result = input & ~Value.MustFacts;
                if (op is not ("mov" or "movc"))
                    result &= ~(Value.Quotient | Value.QuotientShift | Value.QuotientBit | Value.QuotientStep
                        | Value.StickyOne);
                var doubling = quotient?.SingleOrDefault(update => instruction == update.Instruction && lane == update.Lane);
                if (doubling is not null && Includes(Read(instruction, doubling.InputOperand, lane), Value.Quotient))
                {
                    result |= Value.QuotientShift;
                    if (doubling.BitOperand is int bitOperand)
                    {
                        Value bit = Read(instruction, bitOperand, lane);
                        if (instruction.LiteralAt(bitOperand, lane, 1))
                            result |= Value.QuotientBit;
                        else if (Includes(bit, Value.QuotientBit)
                            || Includes(bit, Value.Compare) && (op == "bfi" || instruction.Arguments[bitOperand].StartsWith('-')))
                            result |= Value.QuotientBit | Value.QuotientStep;
                    }
                }
                if (remainder is not null && instruction == remainder.Instruction && lane == remainder.Lane
                    && Includes(Read(instruction, remainder.InputOperand, lane), Value.Remainder))
                    result |= Value.RemainderShift;
                if (op == "uge" && Includes(sources[0], Value.Remainder) && Includes(sources[1], Value.Divisor)
                    || op is "ieq" or "ine" && Includes(input, Value.Remainder) && instruction.LaneLiteral(lane, 0))
                    result |= Value.Compare;
                if (op == "iadd" && Includes(input, Value.Remainder | Value.Divisor)
                    && (Includes(sources[0], Value.Divisor) && instruction.Arguments[1].StartsWith('-')
                        || Includes(sources[1], Value.Divisor) && instruction.Arguments[2].StartsWith('-')))
                    result |= Value.Difference;
                if ((op == "and" && instruction.LaneLiteral(lane, 1) || op == "ineg") && Includes(input, Value.Compare))
                    result |= Value.QuotientBit;
                bool insertsLowBit = op == "bfi" && instruction.LiteralAt(1, lane, 1) && instruction.LiteralAt(2, lane, 0);
                if ((op is "or" or "iadd" || insertsLowBit)
                    && (instruction.LaneLiteral(lane, 1) || Includes(input, Value.QuotientBit) || insertsLowBit)
                    && Includes(input, Value.QuotientShift) && Includes(predicate | input, Value.Compare))
                    result |= Value.QuotientShift | Value.QuotientBit | Value.QuotientStep;
                if (select && Includes(sources[0], Value.Compare) && (input & Value.QuotientShift) != 0)
                {
                    result &= ~Value.QuotientStep;
                    if (Includes(data[0], Value.QuotientShift | Value.QuotientBit)
                        && (data[1] & (Value.QuotientShift | Value.QuotientBit)) == Value.QuotientShift)
                        result |= Value.QuotientStep;
                }
                if (op == "or" && Includes(input, Value.Quotient) && instruction.LaneLiteral(lane, 1))
                    result |= Value.StickyOne;
                if (op is "or" or "movc" or "iadd" && Includes(input, Value.Quotient)
                    && Includes(predicate | input, Value.Compare)
                    || select && Includes(sources[0], Value.Remainder)
                        && Includes(data[0], Value.StickyOne) && Includes(data[1], Value.Quotient))
                    result |= Value.Sticky;
                if (op == "and" && instruction.LaneLiteral(lane, 7) && Includes(input, Value.Sticky)) result |= Value.Tail;
                if (op == "ushr" && instruction.LaneLiteral(lane, 3) && Includes(input, Value.Sticky)) result |= Value.Mantissa;
                if (op is "ult" or "uge" or "ieq" && instruction.LaneLiteral(lane, 4) && Includes(input, Value.Tail)) result |= Value.Half;
                if (op == "and" && instruction.LaneLiteral(lane, 1) && Includes(input, Value.Mantissa)
                    || op == "ubfe" && instruction.LiteralAt(1, lane, 1) && instruction.LiteralAt(2, lane, 3)
                        && Includes(sources[2], Value.Sticky))
                    result |= Value.Odd;
                if (op is "iadd" or "movc" && Includes(input | predicate, Value.Mantissa | Value.Half | Value.Odd))
                    result |= Value.Rounded;
                if (op == "and" && instruction.LaneLiteral(lane, 0x7fffff) && Includes(input, Value.Rounded)) result |= Value.Fraction;
                if (op == "or" && Includes(input, Value.Fraction)
                    || op == "bfi" && instruction.LiteralAt(1, lane, 23) && instruction.LiteralAt(2, lane, 0)
                        && Includes(sources[2], Value.Rounded))
                    result = Value.Packed | Value.DivisionResult;
                else if (op == "ilt" && instruction.LiteralAt(2, lane, 255))
                    result |= Value.FiniteExponent;
                else if (op is "mov" or "movc")
                    result |= Forward(instruction, lane, destination);
                writes.Add((destination, result));
            }
            foreach (var (lane, result) in writes) this[lane] = result;
        }

        void JoinBranches(Dictionary<string, Value> alternative)
        {
            foreach (string lane in _values.Keys.Union(alternative.Keys).ToArray())
            {
                Value left = this[lane];
                Value right = alternative.GetValueOrDefault(lane, Value.Entry);
                Value joined = ((left | right) & ~Value.MustFacts) | (left & right & Value.MustFacts);
                if (indexedSlots?.Count == 0 && interpolationSlots!.Contains(lane)
                    && (Includes(left, Value.DivisionResult) && Includes(right, Value.Entry)
                        || Includes(right, Value.DivisionResult) && Includes(left, Value.Entry)))
                {
                    TargetedSlots.Add(lane);
                    joined |= Value.Selected;
                }
                this[lane] = joined;
            }
        }

        Value Forward(Instruction instruction, int lane, string destination)
        {
            Value Arm(int operand)
            {
                if (instruction.Arguments[operand].StartsWith('-')) return Value.None;
                Value facts = Read(instruction, operand, lane) & Value.MustFacts;
                return instruction.ReadRegister(operand, lane) == destination
                    ? facts : facts & ~(Value.Entry | Value.Selected);
            }

            if (instruction.Op == "mov") return Arm(1);
            Value whenTrue = Arm(2);
            Value whenFalse = Arm(3);
            Value guaranteed = whenTrue & whenFalse;
            // FXC keeps the overflow result in the destination when the rounded exponent reaches 255.
            if (Includes(Read(instruction, 1, lane), Value.FiniteExponent)
                && Includes(whenTrue, Value.Packed) && Includes(whenFalse, Value.Entry))
                guaranteed |= Value.DivisionResult;

            if (interpolationSlots?.Contains(destination) != true) return guaranteed;
            var slot = indexedSlots?.GetValueOrDefault((instruction, lane));
            if (slot is null && indexedSlots?.Count != 0) return guaranteed;
            bool writesTrue = Includes(whenTrue, Value.DivisionResult) && Includes(whenFalse, Value.Entry);
            bool writesFalse = Includes(whenFalse, Value.DivisionResult) && Includes(whenTrue, Value.Entry);
            if (writesTrue && slot?.ResultOperand is null or 2 || writesFalse && slot?.ResultOperand is null or 3)
            {
                TargetedSlots.Add(destination);
                guaranteed |= Value.Selected;
            }
            return guaranteed;
        }

        Value Read(Instruction instruction, int operand, int lane) =>
            instruction.ReadRegister(operand, lane) is { } register ? this[register] : Value.None;
    }

    static bool Includes(Value actual, Value expected) => (actual & expected) == expected;

    static readonly Regex Temporary = new(@"^-?(?<name>r\d+)(?:\.(?<lanes>[xyzw]+))?\b");
    const string Components = "xyzw";

    static readonly Regex Immediate = new(@"^l\(([^)]*)\)$");
    static readonly Regex Operands = new(@"(?:[^,()\r\n]|\([^)]*\))+");

    sealed record Instruction(string Op, string[] Arguments, int Start, string Text, int OperandStart)
    {
        internal IEnumerable<int> DestinationLanes()
        {
            if (Op is "loop" or "endloop" or "switch" or "case" or "breakc_nz" or "breakc_z"
                or "continuec_nz" or "continuec_z" or "if_z" or "if_nz" or "else" or "endif") return [];
            var register = Temporary.Match(Arguments.FirstOrDefault() ?? "");
            if (!register.Success) return [];
            string lanes = register.Groups["lanes"].Success ? register.Groups["lanes"].Value : Components;
            return lanes.Select(lane => Components.IndexOf(lane));
        }

        internal string WriteRegister(int lane) =>
            Temporary.Match(Arguments[0]).Groups["name"].Value + "." + Components[lane];

        internal string? ReadRegister(int operand, int lane)
        {
            var match = Temporary.Match(Arguments[operand]);
            if (!match.Success) return null;
            string lanes = match.Groups["lanes"].Success ? match.Groups["lanes"].Value : Components;
            return match.Groups["name"].Value + "." + lanes[OperandLane(lanes.Length, lane)];
        }

        internal bool Literal(uint value) => DestinationLanes().Any(lane => LaneLiteral(lane, value));

        internal bool LaneLiteral(int lane, uint value) =>
            Enumerable.Range(1, Arguments.Length - 1).Any(operand => LiteralAt(operand, lane, value));

        internal bool LiteralAt(int operand, int lane, uint value) =>
            LiteralValue(operand, lane) == value;

        internal uint? LiteralValue(int operand, int lane)
        {
            if (Terms(Arguments[operand]) is not { } terms) return null;
            string token = terms[OperandLane(terms.Length, lane)].Trim();
            return token.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                ? uint.TryParse(token[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint hex) ? hex : null
                : uint.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out uint number) ? number : null;
        }

        internal string WithLiteralAt(int operand, int lane, string replacement)
        {
            var terms = Assert.IsType<string[]>(Terms(Arguments[operand]));
            if (terms.Length == 1 && DestinationLanes().Count() > 1)
                terms = Enumerable.Repeat(terms[0], 4).ToArray();
            int selected = OperandLane(terms.Length, lane);
            terms[selected] = Regex.Replace(terms[selected], @"\S+", replacement);
            var arguments = Operands.Matches(Text[OperandStart..]);
            Assert.InRange(operand, 0, arguments.Count - 1);
            var argument = arguments[operand];
            int operandOffset = argument.Value.IndexOf(Arguments[operand], StringComparison.Ordinal);
            Assert.True(operandOffset >= 0, $"DXBC mutation operand {operand} was not found in {Op}.");
            int start = OperandStart + argument.Index + operandOffset;
            return Text[..start] + $"l({string.Join(",", terms)})" + Text[(start + Arguments[operand].Length)..];
        }

        int OperandLane(int width, int lane)
        {
            if (width == 1) return 0;
            if (width == 4) return lane;
            return DestinationLanes().TakeWhile(component => component != lane).Count();
        }

        static string[]? Terms(string operand) =>
            Immediate.Match(operand) is { Success: true } match ? match.Groups[1].Value.Split(',') : null;
    }
}

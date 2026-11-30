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
        Packed = 16384, Selected = 32768,
    }

    internal static void Verify(string listing) => FindShift(listing);

    internal static void RejectTwoBitShift(string listing)
    {
        var shift = FindShift(listing);
        string changed = shift.Text.Replace(shift.Arguments[2],
            Regex.Replace(shift.Arguments[2], @"(?<=[(,])\s*(?:1|0x0*1)(?=\s*[,\)])", "2"), StringComparison.Ordinal);
        Assert.NotEqual(shift.Text, changed);
        string mutant = listing[..shift.Start] + changed + listing[(shift.Start + shift.Text.Length)..];
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Verify(mutant));
    }

    static Instruction FindShift(string listing)
    {
        var code = Regex.Matches(listing, @"(?m)^\s*(?<op>[a-z][a-z0-9_]*)\b(?: +(?<args>[^\r\n]+))?\s*$")
            .Select(match => new Instruction(match.Groups["op"].Value,
                Regex.Matches(match.Groups["args"].Value, @"(?:[^,()]|\([^)]*\))+")
                    .Select(arg => arg.Value.Trim()).ToArray(), match.Index, match.Value)).ToArray();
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
        var enclosing = loops.Where(candidate => candidate.Start < loop.Start && candidate.End > loop.End)
            .MaxBy(candidate => candidate.Start);
        Assert.True(enclosing.End > loop.End, "The quotient must feed a retained interpolation loop.");
        var body = code[(loop.Start + 1)..loop.End];
        Assert.DoesNotContain(body, i => i.Op is "div" or "rcp");
        var shifts = body.Where(i => i.Op == "ishl" && i.Literal(1))
            .SelectMany(i => i.DestinationLanes().Select(lane => (Instruction: i, Lane: lane,
                Input: Register(i.Arguments[1], lane)))).Where(shift => shift.Input is not null).ToArray();

        var proofs = new List<Instruction>();
        foreach (var quotient in shifts)
        foreach (var remainder in shifts)
        {
            if (quotient == remainder || quotient.Input == remainder.Input) continue;
            var flow = new Flow { [quotient.Input!] = Value.Quotient, [remainder.Input!] = Value.Remainder };
            foreach (var instruction in body)
                flow.Apply(instruction, quotient.Instruction, quotient.Lane, remainder.Instruction, remainder.Lane);

            if (!Includes(flow[quotient.Input!], Value.QuotientShift | Value.QuotientBit)
                || !Includes(flow[remainder.Input!], Value.RemainderShift | Value.Difference)) continue;

            flow = new Flow { [quotient.Input!] = Value.Quotient, [remainder.Input!] = Value.Remainder };
            foreach (var instruction in code[(loop.End + 1)..enclosing.End])
                flow.Apply(instruction);
            if (flow.SawSelectedResult) proofs.Add(quotient.Instruction);
        }
        return Assert.Single(proofs.Distinct());
    }

    sealed class Flow
    {
        Dictionary<string, Value> _values = [];
        readonly Stack<(Value Condition, Dictionary<string, Value> Before, Dictionary<string, Value>? Taken)> _branches = [];
        internal bool SawSelectedResult { get; private set; }

        internal Value this[string lane]
        {
            get => _values.GetValueOrDefault(lane);
            set => _values[lane] = value;
        }

        internal void Apply(Instruction instruction, Instruction? quotientShift = null, int qLane = -1,
            Instruction? remainderShift = null, int rLane = -1)
        {
            switch (instruction.Op)
            {
                case "if_nz":
                case "if_z":
                    _branches.Push((Read(instruction.Arguments[0], 0), new(_values), null));
                    return;
                case "else":
                    if (_branches.TryPop(out var preceding))
                    {
                        _branches.Push((preceding.Condition, preceding.Before, _values));
                        _values = new(preceding.Before);
                    }
                    return;
                case "endif":
                    if (_branches.TryPop(out var branch))
                        foreach (var (key, value) in branch.Taken ?? branch.Before) this[key] |= value;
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
                var sources = instruction.Arguments.Skip(1).Select(arg => Read(arg, lane)).ToArray();
                Value input = sources.Aggregate(Value.None, (left, right) => left | right);
                Value predicate = control | (op == "movc" ? sources[0] : Value.None);
                Value result = input;
                if (instruction == quotientShift && lane == qLane && Includes(input, Value.Quotient)) result |= Value.QuotientShift;
                if (instruction == remainderShift && lane == rLane && Includes(input, Value.Remainder)) result |= Value.RemainderShift;
                if (op is "ult" or "uge" or "ieq" or "ine" && Includes(input, Value.Remainder)) result |= Value.Compare;
                if (op is "iadd" or "ineg" && Includes(input, Value.Remainder)) result |= Value.Difference;
                if ((op == "and" && instruction.Literal(1) || op == "ineg") && Includes(input, Value.Compare))
                    result |= Value.QuotientBit;
                if (op is "or" or "iadd" && (instruction.Literal(1) || Includes(input, Value.QuotientBit))
                    && Includes(input, Value.QuotientShift)
                    && Includes(predicate | input, Value.Compare)) result |= Value.QuotientBit;
                if (op is "or" or "movc" or "iadd" && Includes(input, Value.Quotient)
                    && Includes(predicate | input, Value.Compare)) result |= Value.Sticky;
                if (op == "and" && instruction.Literal(7) && Includes(input, Value.Sticky)) result |= Value.Tail;
                if (op == "ushr" && instruction.Literal(3) && Includes(input, Value.Sticky)) result |= Value.Mantissa;
                if (op is "ult" or "uge" or "ieq" && instruction.Literal(4) && Includes(input, Value.Tail)) result |= Value.Half;
                if (op == "and" && instruction.Literal(1) && Includes(input, Value.Mantissa)) result |= Value.Odd;
                if (op is "iadd" or "movc" && Includes(input | predicate, Value.Mantissa | Value.Half | Value.Odd))
                    result |= Value.Rounded;
                if (op == "and" && instruction.Literal(0x7fffff) && Includes(input, Value.Rounded)) result |= Value.Fraction;
                if (op == "or" && Includes(input, Value.Fraction)
                    || op == "bfi" && instruction.Literal(23) && Includes(input, Value.Rounded)) result |= Value.Packed;
                if ((op == "movc" || op == "mov" && _branches.Count != 0) && Includes(input, Value.Packed))
                    result |= Value.Selected;
                SawSelectedResult |= Includes(result, Value.Selected);
                writes.Add((Register(instruction.Arguments[0], lane)!, result));
            }
            foreach (var (lane, result) in writes) this[lane] = result;
        }

        Value Read(string source, int lane) => Register(source, lane) is { } register ? this[register] : Value.None;
    }

    static bool Includes(Value actual, Value expected) => (actual & expected) == expected;

    static readonly Regex Temporary = new(@"^-?(?<name>r\d+)(?:\.(?<lanes>[xyzw]+))?\b");
    const string Components = "xyzw";

    static string? Register(string operand, int lane)
    {
        var match = Temporary.Match(operand);
        if (!match.Success) return null;
        string lanes = match.Groups["lanes"].Success ? match.Groups["lanes"].Value : Components;
        return match.Groups["name"].Value + "." + lanes[Math.Min(lane, lanes.Length - 1)];
    }

    sealed record Instruction(string Op, string[] Arguments, int Start, string Text)
    {
        internal IEnumerable<int> DestinationLanes()
        {
            var register = Temporary.Match(Arguments.FirstOrDefault() ?? "");
            if (!register.Success) return [];
            string lanes = register.Groups["lanes"].Success ? register.Groups["lanes"].Value : Components;
            return lanes.Select(lane => Components.IndexOf(lane));
        }

        internal bool Literal(uint value) => Arguments.Skip(1).Any(arg =>
            Regex.Matches(arg, @"l\(([^)]*)\)").SelectMany(match => match.Groups[1].Value.Split(','))
                .Any(token => Constant(token.Trim(), value)));

        static bool Constant(string token, uint value)
        {
            if (token.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                return uint.TryParse(token[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint hex) && hex == value;
            return uint.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out uint number) && number == value;
        }
    }
}

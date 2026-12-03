using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace KhaozEngine.Tests.Gpu;

/// <summary>Reads temporal coordinate-chain signatures from FXC control flow.</summary>
internal static partial class TemporalVisibilityDxbc
{
    /// <summary>One instruction: the opcode with any resource suffix, the components its precise marking covers
    /// (all four for a bare <c>[precise]</c>, none without one), its operands and how many loops enclose it.</summary>
    internal readonly record struct Instruction(string Opcode, string Precise, string[] Destinations, string[] Sources,
        int Depth);

    /// <summary>A position chain component: its signature and the loop depth of its last step.</summary>
    internal readonly record struct Chain(string Signature, int LoopDepth);

    static readonly HashSet<string> TwoDestinations = new(StringComparer.Ordinal)
    {
        "udiv", "sincos", "imul", "umul", "swapc", "uaddc", "usubb",
    };

    static readonly HashSet<string> NoDestination = new(StringComparer.Ordinal)
    {
        "if_nz", "if_z", "else", "endif", "loop", "endloop", "break", "breakc_nz", "breakc_z", "continue",
        "continuec_nz", "continuec_z", "ret", "retc_nz", "retc_z", "discard_nz", "discard_z", "switch", "case",
        "default", "endswitch", "label", "call", "callc_nz", "callc_z", "nop",
    };

    /// <summary>The instructions of a disassembly, declarations, an immediate constant buffer's lines and comments
    /// left out.</summary>
    internal static List<Instruction> Parse(string disassembly)
    {
        var instructions = new List<Instruction>();
        int depth = 0;
        foreach (string raw in disassembly.Split('\n'))
        {
            string line = raw;
            int comment = line.IndexOf("//", StringComparison.Ordinal);
            if (comment >= 0) line = line[..comment];
            line = line.Trim();
            if (line.Length == 0 || !char.IsLetter(line[0]) || line.StartsWith("dcl_", StringComparison.Ordinal)
                || line.StartsWith("ps_", StringComparison.Ordinal) || line.StartsWith("vs_", StringComparison.Ordinal))
                continue;
            int space = line.IndexOf(' ');
            string opcode = space < 0 ? line : line[..space];
            string rest = space < 0 ? "" : line[(space + 1)..].Trim();
            string precise = "";
            if (rest.StartsWith('['))
            {
                int close = rest.IndexOf(']');
                string marking = rest[1..close];
                precise = marking == "precise" ? "xyzw"
                    : marking.StartsWith("precise(", StringComparison.Ordinal) ? marking["precise(".Length..^1] : "";
                rest = rest[(close + 1)..];
                // A resource opcode's types follow the marking with no space, as in ld_indexable [precise](texture2d).
                int end = rest.IndexOf(' ');
                if (end < 0) end = rest.Length;
                opcode += rest[..end];
                rest = rest[end..].Trim();
            }
            string[] operands = SplitOperands(rest);
            int dests = NoDestination.Contains(opcode) || operands.Length == 0 ? 0
                : TwoDestinations.Contains(opcode) ? Math.Min(2, operands.Length) : 1;
            if (opcode == "endloop") depth--;
            instructions.Add(new Instruction(opcode, precise, operands[..dests], operands[dests..], depth));
            if (opcode == "loop") depth++;
        }
        return instructions;
    }

    /// <summary>The <c>dcl_temps</c> count and every <c>dcl_indexableTemp</c> declaration.</summary>
    internal static (int Temps, string[] IndexableTemps) Declarations(string disassembly)
    {
        int temps = 0;
        var indexable = new List<string>();
        foreach (string raw in disassembly.Split('\n'))
        {
            string line = raw.Trim();
            if (line.StartsWith("dcl_temps ", StringComparison.Ordinal))
                temps = int.Parse(line["dcl_temps ".Length..].Trim(), System.Globalization.CultureInfo.InvariantCulture);
            else if (line.StartsWith("dcl_indexableTemp", StringComparison.Ordinal)) indexable.Add(line);
        }
        return (temps, indexable.ToArray());
    }

    /// <summary>One signature for every position chain component found, in program order.</summary>
    internal static List<string> Chains(string disassembly) => Found(disassembly).Select(c => c.Signature).ToList();

    /// <summary>Every position chain component found, in program order, with the loop depth of its last step.</summary>
    internal delegate string? CoordinateOperand(List<Instruction> code, int at, Operand operand, int component);

    internal static List<Chain> Found(string disassembly, CoordinateOperand? coordinate = null)
        => new PositionReader(Parse(disassembly), coordinate).Found();

    const string MinusHalf = "-0.500000";

    /// <summary>The association order of a chain's head.</summary>
    internal enum HeadForm { Written, Reassociated, Other }

    /// <summary>Which of the two analysed association orders a chain's head is, from the <c>itof</c> to the
    /// division: an <c>add</c> of the literal 0.5 and an <c>add</c> of a negated constant-buffer element, the jitter,
    /// in either order. A register beside the head counts as what it holds where that is one constant-buffer element or
    /// literal, moved. Precise markings are ignored here, and kept in <see cref="HeadMarking"/> and
    /// <see cref="Remainder"/>.</summary>
    internal static HeadForm Form(string chain)
    {
        string[] head = Head(chain);
        if (head.Length != 3 || !head[0].StartsWith("itof", StringComparison.Ordinal)) return HeadForm.Other;
        string? first = Added(head[1]), second = Added(head[2]);
        if (first == Half && IsJitter(second)) return HeadForm.Written;
        if (IsJitter(first) && second == Half) return HeadForm.Reassociated;
        return HeadForm.Other;
    }

    /// <summary>The jitter element a chain's head subtracts, or null where it is not one of the analysed forms.</summary>
    internal static string? Jitter(string chain)
    {
        if (Form(chain) == HeadForm.Other) return null;
        string[] head = Head(chain);
        return IsJitter(Added(head[1])) ? Added(head[1]) : Added(head[2]);
    }

    /// <summary>The precise marking of each head step by its role, as in
    /// <c>itof [precise] | half [precise] | jitter [precise]</c>, so the two orders of one marking read the same
    /// (review 7f r4, M-2). A head in neither analysed order reads as its steps.</summary>
    internal static string HeadMarking(string chain)
    {
        int division = chain.IndexOf(" > div", StringComparison.Ordinal);
        string[] steps = (division < 0 ? chain : chain[..division]).Split(" > ");
        if (Form(chain) == HeadForm.Other) return string.Join(" > ", steps);
        int half = Added(Head(chain)[1]) == Half ? 1 : 2;
        return $"itof{Marked(steps[0])} | half{Marked(steps[half])} | jitter{Marked(steps[3 - half])}";

        static string Marked(string step) => step.Contains(" [precise]", StringComparison.Ordinal) ? " [precise]" : "";
    }

    /// <summary>The chain from its division on, the part the head's order does not change.</summary>
    internal static string Remainder(string chain)
    {
        int division = chain.IndexOf(" > div", StringComparison.Ordinal);
        return division < 0 ? chain : chain[(division + 3)..];
    }

    const string Half = "+l(0.500000)";

    static bool IsJitter(string? operand) => operand is not null && operand.StartsWith("-cb", StringComparison.Ordinal);

    // The steps before the division, precise markings dropped.
    static string[] Head(string chain)
    {
        int division = chain.IndexOf(" > div", StringComparison.Ordinal);
        string head = division < 0 ? chain : chain[..division];
        return head.Replace(" [precise]", "", StringComparison.Ordinal).Split(" > ");
    }

    // What an add step adds: its operand, or what a register beside it holds where that is one element or literal.
    static string? Added(string step)
    {
        if (!step.StartsWith("add ", StringComparison.Ordinal)) return null;
        string operand = step["add ".Length..];
        Match moved = Regex.Match(operand, @"^\+r\(([+-](?:cb\d+\[\d+\]\.[xyzw]|l\([^)]*\)))\)$");
        return moved.Success ? moved.Groups[1].Value : operand;
    }

    /// <summary>Every <c>mad</c> by a literal -0.5, and every <c>add</c> of a literal -0.5 to a register a
    /// multiplication by a constant wrote, that reads as no chain, with up to eight instructions behind its first
    /// register source, nearest first, so a log shows the shape the reader missed.</summary>
    internal static List<string> Unread(string disassembly) => new PositionReader(Parse(disassembly)).Unread();

    static string Text(Instruction instruction)
    {
        string marking = instruction.Precise.Length == 0 ? "" : $" [precise({instruction.Precise})]";
        return instruction.Opcode + marking + " "
            + string.Join(", ", instruction.Destinations.Concat(instruction.Sources));
    }

    static string[] SplitOperands(string text)
    {
        var operands = new List<string>();
        var current = new StringBuilder();
        int depth = 0;
        foreach (char ch in text)
        {
            if (ch == '(' || ch == '[') depth++;
            else if (ch == ')' || ch == ']') depth--;
            if (ch == ',' && depth == 0)
            {
                operands.Add(current.ToString().Trim());
                current.Clear();
            }
            else current.Append(ch);
        }
        if (current.Length > 0) operands.Add(current.ToString().Trim());
        return operands.Where(o => o.Length > 0).ToArray();
    }

    internal sealed partial class Operand
    {
        internal string Name = "";
        internal string Swizzle = "";
        internal bool Negated, Absolute;
        internal string[] Values = [];

        internal bool IsRegister => Name.Length > 1 && Name[0] == 'r' && char.IsDigit(Name[1]);
        internal bool IsConstant => Name.StartsWith("cb", StringComparison.Ordinal);
        bool IsInput => Name.Length > 1 && Name[0] == 'v' && char.IsDigit(Name[1]);
        bool IsLiteral => Values.Length > 0;

        internal static Operand Parse(string text)
        {
            var operand = new Operand();
            string t = text.Trim();
            if (t.StartsWith('-')) { operand.Negated = true; t = t[1..]; }
            if (t.StartsWith('|') && t.EndsWith('|')) { operand.Absolute = true; t = t[1..^1]; }
            if (t.StartsWith("l(", StringComparison.Ordinal) && t.EndsWith(')'))
            {
                operand.Values = t[2..^1].Split(',').Select(v => v.Trim()).ToArray();
                return operand;
            }
            Match m = Shape().Match(t);
            if (m.Success)
            {
                operand.Name = m.Groups["name"].Value;
                operand.Swizzle = m.Groups["swizzle"].Value;
            }
            else operand.Name = t;
            return operand;
        }

        /// <summary>The destination components a write mask names, every one where it names none.</summary>
        internal int[] Mask() => Swizzle.Length == 0 ? [0, 1, 2, 3] : Swizzle.Select(Index).ToArray();

        /// <summary>The source component read for destination component <paramref name="c"/>.</summary>
        internal int Component(int c) => Swizzle.Length == 0 ? c : Swizzle.Length == 1 ? Index(Swizzle[0])
            : Index(Swizzle[Math.Min(c, Swizzle.Length - 1)]);

        internal string Literal(int c) => !IsLiteral ? "" : Values.Length == 1 ? Values[0]
            : c < Values.Length ? Values[c] : "";

        /// <summary>The operand's shape for destination component <paramref name="c"/>: its sign, a register as
        /// <c>r</c>, a constant-buffer element or shader input with the component read, or a literal's value.</summary>
        internal string Kind(int c)
        {
            string sign = Negated ? "-" : "+";
            if (IsLiteral) return $"{sign}l({Literal(c)})";
            string body = IsRegister ? "r" : IsConstant || IsInput ? $"{Name}.{"xyzw"[Component(c)]}" : Name;
            return sign + (Absolute ? $"|{body}|" : body);
        }

        static int Index(char ch) => "xyzw".IndexOf(ch, StringComparison.Ordinal);

        [GeneratedRegex(@"^(?<name>[a-zA-Z]+\d*(?:\[[^\]]*\])*)(?:\.(?<swizzle>[xyzw]+))?$")]
        private static partial Regex Shape();
    }
}

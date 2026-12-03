using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;
using static KhaozEngine.Tests.Gpu.TemporalVisibilityDxbc;

namespace KhaozEngine.Tests.Gpu;

internal sealed class TemporalDxbcCoordinateInputs(GpuShaderProgram program, string listing)
{
    readonly record struct Value(int Before, Operand Operand, int Lane);
    sealed record Operation(string Name, Value[] Inputs);
    readonly record struct TextureLoad(string Register, int Component, Value Address);

    TemporalDxbcReachingDefinitions? _definitions;

    bool Fixture => program.Id is TemporalActiveDxbcChains.Decision or TemporalActiveDxbcChains.Slow;
    bool Fused => program.Id == "temporal.resolve";
    string Register(string name, string prefix)
        => prefix + program.Bindings.Single(b => b.Name == name).HlslRegister;

    internal string? Normalize(List<Instruction> code, int at, Operand operand, int component)
    {
        if (!operand.IsRegister || operand.Absolute) return null;
        string sign = operand.Negated ? "-" : "+";
        var value = new Value(at, operand, component);
        string? actual = operand.Negated ? Expression(code, value, 5, magnitude: true) : null;
        var caseLoad = Fixture ? Load(Resolve(code, value)) : null;
        foreach (char axis in "xy")
        {
            if (Fixture)
            {
                if (caseLoad is not { } input || !CaseAddress(code, input.Address)) return null;
                if (MatchesTexture(input, "CaseUv" + char.ToUpperInvariant(axis), 'x'))
                    return $"{sign}r(uv.{axis})";
                if (MatchesTexture(input, "CasePreviousUv" + char.ToUpperInvariant(axis), 'x'))
                    return $"{sign}r(previousUv.{axis})";
            }
            else
            {
                if (actual == DisplayUv(axis)) return $"{sign}r(uv.{axis})";
                if (!operand.Negated && IsReprojection(code, value, axis)) return $"{sign}r(previousUv.{axis})";
            }
        }
        return null;
    }

    string DisplayUv(char axis)
    {
        int sizes = UniformLane(nameof(TemporalResolveUniforms.Sizes));
        return Expr("div", Expr("add", Expr("round_z", Position(axis)), "+l(0.500000)"),
            Constant(sizes, axis == 'x' ? 'z' : 'w'));
    }

    string Position(char axis)
    {
        string input = Regex.Match(listing, @"(?m)^dcl_input_ps_siv [^\n]* (?<input>v\d+)\.xy, position$").Groups["input"].Value;
        return $"+{input}.{axis}";
    }

    bool CaseAddress(List<Instruction> code, Value address)
    {
        string varying = Regex.Match(listing, @"(?m)^dcl_input_ps linear (?<input>v\d+)\.x$").Groups["input"].Value;
        return Coordinate(0, Expr("mul", $"+{varying}.x", "+l(0.000000)"))
            && Coordinate(1, "+l(0)") && Expression(code, address with { Lane = 3 }, 3) == "+l(0)";

        bool Coordinate(int lane, string zero)
        {
            string position = Position("xy"[lane]);
            string actual = Expression(code, address with { Lane = lane }, 5);
            return actual == Expr("ftoi", position) || actual == Expr("ftoi", Expr("add", zero, position));
        }
    }

    string MaxTexel(char axis) => Expr("iadd", Expr("ftoi", Constant(UniformLane(nameof(TemporalResolveUniforms.Sizes)), axis)), "+l(-1)");

    string CentreTexel(char axis)
    {
        string position = Expr("mad", DisplayUv(axis), Constant(UniformLane(nameof(TemporalResolveUniforms.Sizes)), axis),
            Constant(UniformLane(nameof(TemporalResolveUniforms.Jitter)), axis));
        return Expr("imin", MaxTexel(axis), Expr("imax", Expr("ftoi", Expr("round_ni", position)), "+l(0)"));
    }

    bool CentreAddress(List<Instruction> code, Value address) => Expression(code, address with { Lane = 0 }, 10) == CentreTexel('x')
        && Expression(code, address with { Lane = 1 }, 10) == CentreTexel('y')
        && Expression(code, address with { Lane = 3 }, 3) == "+l(0)";

    bool IsReprojection(List<Instruction> code, Value value, char axis)
    {
        if (Resolve(code, value) is not { Name: "movc", Inputs: [var background, var projected, var moved] }
            || Resolve(code, moved) is not { Name: "add", Inputs: [var left, var right] })
            return false;

        string uv = DisplayUv(axis);
        Value motion;
        if (Expression(code, left, 5) == uv) motion = right;
        else if (Expression(code, right, 5) == uv) motion = left;
        else return false;
        if (!motion.Operand.Negated || motion.Operand.Absolute || !IsMotion(code, motion, axis)) return false;

        string clip = Clip(axis), w = Clip('w');
        string projection = Expr("movc", Expr("lt", "+l(0.000001)", w),
            Expr("mad", Expr("div", clip, w), axis == 'x' ? "+l(0.500000)" : "+l(-0.500000)", "+l(0.500000)"),
            "+l(-1.000000)");
        return Expression(code, projected, 12) == projection && IsBackground(code, background);
    }

    bool IsMotion(List<Instruction> code, Value value, char axis)
    {
        if (!Fused) return IsCentreLoad(code, Resolve(code, value), "PreparedSurface", axis);
        if (Resolve(code, value) is not { Name: "movc", Inputs: [_, var zero, var surface] }
            || Expression(code, zero, 1) != "+l(0)"
            || Resolve(code, surface) is not { Name: "movc", Inputs: [_, var centre, var closest] }
            || !IsCentreLoad(code, Resolve(code, centre), "MotionTex", axis))
            return false;
        return NearestAlternatives(code, closest, "+l(0)", operation => IsNearestLoad(code, operation, axis));
    }

    bool IsBackground(List<Instruction> code, Value value)
    {
        if (!Fused)
            return Expression(code, value, 5) == Expr("and", Expr("ftoi",
                Expr("add", TextureExpression(Register("PreparedSurface", "t"), 'z', CentreTexel('x'), CentreTexel('y'), "+l(0)"),
                    "+l(0.500000)")), "+l(1)");
        // The fused surface selects centre or closest motion, then clears the background flag when assigned to foreground.
        return Resolve(code, value) is { Name: "movc", Inputs: [_, var clear, var selected] }
            && Expression(code, clear, 1) == "+l(0)"
            && Resolve(code, selected) is { Name: "movc", Inputs: [_, var centre, var closest] }
            && IsSentinel(code, Resolve(code, centre), load => IsCentreLoad(code, load, "MotionTex", 'x'))
            && NearestAlternatives(code, closest, "+l(-1)",
                operation => IsSentinel(code, operation, load => IsNearestLoad(code, load, 'x')));
    }

    bool IsCentreLoad(List<Instruction> code, Operation? operation, string name, char axis)
        => Load(operation) is { } load && MatchesTexture(load, name, axis) && CentreAddress(code, load.Address);

    bool IsNearestLoad(List<Instruction> code, Operation? operation, char axis)
        => Load(operation) is { } load && MatchesTexture(load, "MotionTex", axis)
            && NearestAddress(code, load.Address);

    static bool IsSentinel(List<Instruction> code, Operation? operation, Func<Operation?, bool> texture)
        => operation is { Name: "lt", Inputs: [var limit, var motion] }
            && Expression(code, limit, 1) == "+l(60000.000000)" && motion.Operand.Absolute
            && !motion.Operand.Negated && texture(Resolve(code, motion));

    bool NearestAlternatives(List<Instruction> code, Value value, string fallback, Func<Operation, bool> expected)
    {
        var choices = Definitions(code, value).Select(definition => OperationAt(code, definition.Index, definition.Component)).ToArray();
        return choices.Any(expected) && choices.All(choice => expected(choice)
            || choice is { Name: "mov", Inputs: [var literal] } && Expression(code, literal, 1) == fallback);
    }

    bool NearestAddress(List<Instruction> code, Value address)
    {
        if (Expression(code, address with { Lane = 3 }, 3) != "+l(0)") return false;
        int? winner = Winner(0);
        return winner.HasValue && winner == Winner(1);

        int? Winner(int lane)
        {
            var values = Definitions(code, address with { Lane = lane });
            char axis = "xy"[lane];
            var selected = values.Where(value => code[value.Index].Opcode == "movc").ToArray();
            if (selected is not [var chosen] || values.Length < 2) return null;
            foreach (var seed in values.Where(value => value != chosen))
            {
                var destination = Operand.Parse($"{seed.Register}.{"xyzw"[seed.Component]}");
                if (Expression(code, new Value(seed.Index + 1, destination, 0), 10) != CentreTexel(axis)) return null;
            }
            return IsNearestSelection(code, chosen, axis) ? chosen.Index : null;
        }
    }

    bool IsNearestSelection(List<Instruction> code, TemporalDxbcReachingDefinitions.Value selected, char axis)
    {
        var choice = OperationAt(code, selected.Index, selected.Component);
        if (choice.Inputs is not [var condition, var candidate, var previous]
            || Resolve(code, condition) is not { Name: "lt", Inputs: [var depth, var minimum] })
            return false;
        var chooseDepth = OperationAt(code, selected.Index, 0);
        return chooseDepth.Inputs is [_, var candidateDepth, var priorDepth]
            && Definitions(code, depth).SequenceEqual(Definitions(code, candidateDepth))
            && Definitions(code, minimum).SequenceEqual(Definitions(code, priorDepth))
            && Definitions(code, previous).Contains(selected)
            && Definitions(code, candidate) is { Length: > 0 } candidates
            && candidates.All(site => IsClampedTap(code, site.Index, site.Component, axis));
    }

    bool IsClampedTap(List<Instruction> code, int at, int lane, char axis)
        => OperationAt(code, at, lane) is { Name: "imin", Inputs: [var maximum, var floor] }
            && Expression(code, maximum, 3) == MaxTexel(axis)
            && Resolve(code, floor) is { Name: "imax", Inputs: [var shifted, var zero] }
            && Expression(code, zero, 1) == "+l(0)"
            && Resolve(code, shifted) is { Name: "iadd", Inputs: [var centre, _] }
            && Expression(code, centre, 10) == CentreTexel(axis);

    TemporalDxbcReachingDefinitions.Value[] Definitions(List<Instruction> code, Value value)
        => (_definitions ??= new TemporalDxbcReachingDefinitions(code))
            .Read(value.Before, value.Operand.Name, value.Operand.Component(value.Lane));

    string Clip(char axis)
    {
        int matrix = UniformLane(nameof(TemporalResolveUniforms.BackgroundToPrevious));
        string x = Expr("mad", DisplayUv('x'), "+l(2.000000)", "+l(-1.000000)");
        string y = Expr("mad", DisplayUv('y'), "+l(-2.000000)", "+l(1.000000)");
        return Expr("add", Expr("add", Expr("mad", Constant(matrix, axis), x,
            Expr("mul", y, Constant(matrix + 1, axis))), Constant(matrix + 2, axis)), Constant(matrix + 3, axis));
    }

    string Constant(int slot, char axis) => $"+{Register("Resolve", "cb")}[{slot}].{axis}";
    bool MatchesTexture(TextureLoad load, string name, char axis)
        => load.Register == Register(name, "t") && "xyzw"[load.Component] == axis;

    static TextureLoad? Load(Operation? operation)
        => operation is { Name: var opcode, Inputs: [var address, var texture] }
            && opcode.StartsWith("ld_indexable(texture2d)", StringComparison.Ordinal)
            ? new TextureLoad(texture.Operand.Name, texture.Operand.Component(texture.Lane), address) : null;

    static string TextureExpression(string register, char channel, string x, string y, string mip)
        => $"load({register}.{channel}, {x}, {y}, {mip})";
    static int UniformLane(string name) => Marshal.OffsetOf<TemporalResolveUniforms>(name).ToInt32() / 16;

    static Operation? Resolve(List<Instruction> code, Value value)
    {
        if (!value.Operand.IsRegister) return null;
        int at = Moved(code, value.Before, value.Operand.Name, value.Operand.Component(value.Lane), out int lane);
        return at < 0 ? null : OperationAt(code, at, lane);
    }

    static Operation OperationAt(List<Instruction> code, int at, int lane)
        => new(code[at].Opcode, code[at].Sources.Select(source => new Value(at, Operand.Parse(source), lane)).ToArray());

    static string Expression(List<Instruction> code, Value value, int depth, bool magnitude = false)
    {
        if (depth < 0) return "?";
        string result;
        var operand = value.Operand;
        if (!operand.IsRegister)
        {
            result = operand.Kind(value.Lane);
            return result.StartsWith('-') && magnitude ? "+" + result[1..] : result;
        }
        if (Resolve(code, value) is not { } op) return "?";
        if (Load(op) is { } load)
            result = TextureExpression(load.Register, "xyzw"[load.Component],
                Expression(code, load.Address with { Lane = 0 }, 10), Expression(code, load.Address with { Lane = 1 }, 10),
                Expression(code, load.Address with { Lane = 3 }, 3));
        else if (op.Name == "mov" && op.Inputs is [var source])
            result = Expression(code, source, depth - 1);
        else
            result = Expr(op.Name, op.Inputs.Select(input => Expression(code, input, depth - 1)).ToArray());
        if (operand.Absolute) result = $"abs({result})";
        return !magnitude && operand.Negated ? $"-({result})" : result;
    }

    static string Expr(string op, params string[] parts)
    {
        if ((op is "add" or "mul" or "and" or "mad" or "iadd" or "imax" or "imin") && string.CompareOrdinal(parts[0], parts[1]) > 0)
            (parts[0], parts[1]) = (parts[1], parts[0]);
        return $"{op}({string.Join(",", parts)})";
    }
}

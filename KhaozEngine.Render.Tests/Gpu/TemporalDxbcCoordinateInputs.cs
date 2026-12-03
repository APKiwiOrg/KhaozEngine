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
        if (Fixture)
            return TemporalDxbcReachingDefinitions.Agree(Operations(code, value).Select(CaseRole));
        string? actual = operand.Negated ? Expression(code, value, 5, magnitude: true) : null;
        foreach (char axis in "xy")
        {
            if (actual == DisplayUv(axis)) return $"{sign}r(uv.{axis})";
            if (!operand.Negated && IsReprojection(code, value, axis)) return $"{sign}r(previousUv.{axis})";
        }
        return null;

        string? CaseRole(Operation operation)
        {
            if (Load(operation) is not { } load || !CaseAddress(code, load.Address)) return null;
            foreach (char axis in "xy")
            {
                if (MatchesTexture(load, "CaseUv" + char.ToUpperInvariant(axis), 'x'))
                    return $"{sign}r(uv.{axis})";
                if (MatchesTexture(load, "CasePreviousUv" + char.ToUpperInvariant(axis), 'x'))
                    return $"{sign}r(previousUv.{axis})";
            }
            return null;
        }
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
        string clip = Clip(axis), w = Clip('w');
        string projection = Expr("movc", Expr("lt", "+l(0.000001)", w),
            Expr("mad", Expr("div", clip, w), axis == 'x' ? "+l(0.500000)" : "+l(-0.500000)", "+l(0.500000)"),
            "+l(-1.000000)");
        return Every(code, value, op => op is { Name: "movc", Inputs: [var background, var projected, var moved] }
            && Expression(code, projected, 12) == projection && IsBackground(code, background)
            && Every(code, moved, ReprojectsMotion));

        bool ReprojectsMotion(Operation step)
        {
            if (step is not { Name: "add", Inputs: [var left, var right] }) return false;
            string uv = DisplayUv(axis);
            Value motion;
            if (Expression(code, left, 5) == uv) motion = right;
            else if (Expression(code, right, 5) == uv) motion = left;
            else return false;
            return motion.Operand.Negated && !motion.Operand.Absolute && IsMotion(code, motion, axis);
        }
    }

    bool IsMotion(List<Instruction> code, Value value, char axis)
    {
        if (!Fused) return Every(code, value, step => IsCentreLoad(code, step, "PreparedSurface", axis));
        return Every(code, value, step => step is { Name: "movc", Inputs: [_, var zero, var surface] }
            && Expression(code, zero, 1) == "+l(0)"
            && Every(code, surface, choice => choice is { Name: "movc", Inputs: [_, var centre, var closest] }
                && Every(code, centre, load => IsCentreLoad(code, load, "MotionTex", axis))
                && NearestAlternatives(code, closest, "+l(0)", load => IsNearestLoad(code, load, axis))));
    }

    bool IsBackground(List<Instruction> code, Value value)
    {
        if (!Fused)
            return Expression(code, value, 5) == Expr("and", Expr("ftoi",
                Expr("add", TextureExpression(Register("PreparedSurface", "t"), 'z', CentreTexel('x'), CentreTexel('y'), "+l(0)"),
                    "+l(0.500000)")), "+l(1)");
        return Every(code, value, step => step is { Name: "movc", Inputs: [_, var clear, var selected] }
            && Expression(code, clear, 1) == "+l(0)"
            && Every(code, selected, choice => choice is { Name: "movc", Inputs: [_, var centre, var closest] }
                && Every(code, centre, check => IsSentinel(code, check, load => IsCentreLoad(code, load, "MotionTex", 'x')))
                && NearestAlternatives(code, closest, "+l(-1)",
                    check => IsSentinel(code, check, load => IsNearestLoad(code, load, 'x')))));
    }

    bool IsCentreLoad(List<Instruction> code, Operation? operation, string name, char axis)
        => Load(operation) is { } load && MatchesTexture(load, name, axis) && CentreAddress(code, load.Address);

    bool IsNearestLoad(List<Instruction> code, Operation? operation, char axis)
        => Load(operation) is { } load && MatchesTexture(load, "MotionTex", axis)
            && NearestAddress(code, load.Address);

    bool IsSentinel(List<Instruction> code, Operation? operation, Func<Operation, bool> texture)
        => operation is { Name: "lt", Inputs: [var limit, var motion] }
            && Expression(code, limit, 1) == "+l(60000.000000)" && motion.Operand.Absolute
            && !motion.Operand.Negated && Every(code, motion, texture);

    bool NearestAlternatives(List<Instruction> code, Value value, string fallback, Func<Operation, bool> expected)
    {
        var choices = Operations(code, value);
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
                if (OperationExpression(code, OperationAt(code, seed.Index, seed.Component), 10) != CentreTexel(axis))
                    return null;
            }
            return IsNearestSelection(code, chosen, axis) ? chosen.Index : null;
        }
    }

    bool IsNearestSelection(List<Instruction> code, TemporalDxbcReachingDefinitions.Value selected, char axis)
    {
        var choice = OperationAt(code, selected.Index, selected.Component);
        if (choice.Inputs is not [var condition, var candidate, var previous]
            || OperationAt(code, selected.Index, 0).Inputs is not [_, var candidateDepth, var priorDepth])
            return false;
        return Every(code, condition, comparison => comparison is { Name: "lt", Inputs: [var depth, var minimum] }
                && Definitions(code, depth).SequenceEqual(Definitions(code, candidateDepth))
                && Definitions(code, minimum).SequenceEqual(Definitions(code, priorDepth)))
            && Definitions(code, previous).Contains(selected)
            && Every(code, candidate, tap => IsClampedTap(code, tap, axis));
    }

    bool IsClampedTap(List<Instruction> code, Operation tap, char axis)
        => tap is { Name: "imin", Inputs: [var maximum, var floor] }
            && Expression(code, maximum, 3) == MaxTexel(axis)
            && Every(code, floor, clamp => clamp is { Name: "imax", Inputs: [var shifted, var zero] }
                && Expression(code, zero, 1) == "+l(0)"
                && Every(code, shifted, offset => offset is { Name: "iadd", Inputs: [var centre, _] }
                    && Expression(code, centre, 10) == CentreTexel(axis)));

    TemporalDxbcReachingDefinitions.Value[] Definitions(List<Instruction> code, Value value)
        => (_definitions ??= new TemporalDxbcReachingDefinitions(code)).Read(value.Before, value.Operand, value.Lane);

    Operation[] Operations(List<Instruction> code, Value value) => Definitions(code, value)
        .Select(definition => OperationAt(code, definition.Index, definition.Component)).ToArray();

    bool Every(List<Instruction> code, Value value, Func<Operation, bool> predicate)
        => Operations(code, value) is { Length: > 0 } steps && steps.All(predicate);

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

    static Operation OperationAt(List<Instruction> code, int at, int lane)
        => new(code[at].Opcode, code[at].Sources.Select(source => new Value(at, Operand.Parse(source), lane)).ToArray());

    string Expression(List<Instruction> code, Value value, int depth, bool magnitude = false)
    {
        if (depth < 0) return "?";
        var operand = value.Operand;
        if (!operand.IsRegister)
        {
            string literal = operand.Kind(value.Lane);
            return literal.StartsWith('-') && magnitude ? "+" + literal[1..] : literal;
        }
        string result = TemporalDxbcReachingDefinitions.Agree(Operations(code, value)
            .Select(op => OperationExpression(code, op, depth))) ?? "?";
        if (operand.Absolute) result = $"abs({result})";
        return !magnitude && operand.Negated ? $"-({result})" : result;
    }

    string OperationExpression(List<Instruction> code, Operation op, int depth)
    {
        if (Load(op) is { } load)
            return TextureExpression(load.Register, "xyzw"[load.Component],
                Expression(code, load.Address with { Lane = 0 }, 10), Expression(code, load.Address with { Lane = 1 }, 10),
                Expression(code, load.Address with { Lane = 3 }, 3));
        return op is { Name: "mov", Inputs: [var source] } ? Expression(code, source, depth - 1)
            : Expr(op.Name, op.Inputs.Select(input => Expression(code, input, depth - 1)).ToArray());
    }

    static string Expr(string op, params string[] parts)
    {
        if ((op is "add" or "mul" or "and" or "mad" or "iadd" or "imax" or "imin") && string.CompareOrdinal(parts[0], parts[1]) > 0)
            (parts[0], parts[1]) = (parts[1], parts[0]);
        return $"{op}({string.Join(",", parts)})";
    }
}

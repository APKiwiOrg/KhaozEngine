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

    bool Fixture => program.Id is TemporalActiveDxbcChains.Decision or TemporalActiveDxbcChains.Slow;
    bool Fused => program.Id == "temporal.resolve";
    string Register(string name, string prefix)
        => prefix + program.Bindings.Single(b => b.Name == name).HlslRegister;

    internal string? Normalize(List<Instruction> code, int at, Operand operand, int component)
    {
        if (!operand.IsRegister || operand.Absolute) return null;
        string sign = operand.Negated ? "-" : "+";
        var value = new Value(at, operand, component);
        string? actual = Fixture || operand.Negated ? Expression(code, value, 5, magnitude: true) : null;
        foreach (char axis in "xy")
        {
            if (Fixture)
            {
                if (actual == ReadTexture("CaseUv" + char.ToUpperInvariant(axis), 'x'))
                    return $"{sign}r(uv.{axis})";
                if (actual == ReadTexture("CasePreviousUv" + char.ToUpperInvariant(axis), 'x'))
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
        string position = Regex.Match(listing, @"(?m)^dcl_input_ps_siv [^\n]* (?<input>v\d+)\.xy, position$").Groups["input"].Value;
        int sizes = UniformLane(nameof(TemporalResolveUniforms.Sizes));
        return Expr("div", Expr("add", Expr("round_z", $"+{position}.{axis}"), "+l(0.500000)"),
            Constant(sizes, axis == 'x' ? 'z' : 'w'));
    }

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
        if (!motion.Operand.Negated || motion.Operand.Absolute || !IsMotion(code, motion, axis, 3)) return false;

        string clip = Clip(axis), w = Clip('w');
        string projection = Expr("movc", Expr("lt", "+l(0.000001)", w),
            Expr("mad", Expr("div", clip, w), axis == 'x' ? "+l(0.500000)" : "+l(-0.500000)", "+l(0.500000)"),
            "+l(-1.000000)");
        return Expression(code, projected, 12) == projection && IsBackground(code, background);
    }

    bool IsMotion(List<Instruction> code, Value value, char axis, int depth)
    {
        if (Expression(code, value, 1, magnitude: true) == ReadTexture(Fused ? "MotionTex" : "PreparedSurface", axis))
            return true;
        return Fused && depth > 0 && Resolve(code, value) is { Name: "movc", Inputs: [_, var left, var right] }
            && (IsMotion(code, left, axis, depth - 1) && ReadsMotionOrZero(right)
                || IsMotion(code, right, axis, depth - 1) && ReadsMotionOrZero(left));

        bool ReadsMotionOrZero(Value arm) => Expression(code, arm, 1) == "+l(0)"
            || IsMotion(code, arm, axis, depth - 1);
    }

    bool IsBackground(List<Instruction> code, Value value)
    {
        if (!Fused)
            return Expression(code, value, 5) == Expr("and", Expr("ftoi",
                Expr("add", ReadTexture("PreparedSurface", 'z'), "+l(0.500000)")), "+l(1)");
        // The fused surface selects centre or closest motion, then clears the background flag when assigned to foreground.
        return Resolve(code, value) is { Name: "movc", Inputs: [_, var clear, var selected] }
            && Expression(code, clear, 1) == "+l(0)"
            && Resolve(code, selected) is { Name: "movc", Inputs: [_, var centre, var closest] }
            && Expression(code, centre, 2) == Expr("lt", "+l(60000.000000)", $"abs({ReadTexture("MotionTex", 'x')})")
            && Expression(code, closest, 1) == "+l(-1)";
    }

    string Clip(char axis)
    {
        int matrix = UniformLane(nameof(TemporalResolveUniforms.BackgroundToPrevious));
        string x = Expr("mad", DisplayUv('x'), "+l(2.000000)", "+l(-1.000000)");
        string y = Expr("mad", DisplayUv('y'), "+l(-2.000000)", "+l(1.000000)");
        return Expr("add", Expr("add", Expr("mad", Constant(matrix, axis), x,
            Expr("mul", y, Constant(matrix + 1, axis))), Constant(matrix + 2, axis)), Constant(matrix + 3, axis));
    }

    string Constant(int slot, char axis) => $"+{Register("Resolve", "cb")}[{slot}].{axis}";
    string ReadTexture(string name, char axis) => $"load({Register(name, "t")}.{axis})";
    static int UniformLane(string name) => Marshal.OffsetOf<TemporalResolveUniforms>(name).ToInt32() / 16;

    static Operation? Resolve(List<Instruction> code, Value value)
    {
        if (!value.Operand.IsRegister) return null;
        int at = Moved(code, value.Before, value.Operand.Name, value.Operand.Component(value.Lane), out int lane);
        return at < 0 ? null : new Operation(code[at].Opcode,
            code[at].Sources.Select(source => new Value(at, Operand.Parse(source), lane)).ToArray());
    }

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
        if (op.Name.StartsWith("ld_indexable(", StringComparison.Ordinal) && op.Inputs is [_, var texture])
            result = $"load({texture.Operand.Name}.{"xyzw"[texture.Operand.Component(texture.Lane)]})";
        else if (op.Name == "mov" && op.Inputs is [var source])
            result = Expression(code, source, depth - 1);
        else
            result = Expr(op.Name, op.Inputs.Select(input => Expression(code, input, depth - 1)).ToArray());
        if (operand.Absolute) result = $"abs({result})";
        return !magnitude && operand.Negated ? $"-({result})" : result;
    }

    static string Expr(string op, params string[] parts)
    {
        if ((op is "add" or "mul" or "and" or "mad") && string.CompareOrdinal(parts[0], parts[1]) > 0)
            (parts[0], parts[1]) = (parts[1], parts[0]);
        return $"{op}({string.Join(",", parts)})";
    }
}

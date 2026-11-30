using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using KhaozEngine.Render3D.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class BundledWaterOpticsEmissionTests
{
    static readonly string[] Slots = ["dx", "dz", "ex", "ez", "px", "pz", "first", "second",
        "det", "bn", "cn", "wb", "wc", "db", "dc", "depthBits"];

    static readonly (string Left, string Right, int Operation, string Destination)[] Steps =
    [
        ("b.x", "-a.x", 0, "dx"), ("b.y", "-a.y", 0, "dz"), ("c.x", "-a.x", 0, "ex"), ("c.y", "-a.y", 0, "ez"),
        ("p.x", "-a.x", 0, "px"), ("p.y", "-a.y", 0, "pz"),
        ("dx", "ez", 1, "first"), ("dz", "ex", 1, "second"), ("first", "-second", 0, "det"),
        ("px", "ez", 1, "first"), ("pz", "ex", 1, "second"), ("first", "-second", 0, "bn"),
        ("dx", "pz", 1, "first"), ("dz", "px", 1, "second"), ("first", "-second", 0, "cn"),
        ("bn", "det", 2, "wb"), ("cn", "det", 2, "wc"),
        ("b.z", "-a.z", 0, "db"), ("c.z", "-a.z", 0, "dc"),
        ("wb", "db", 1, "first"), ("a.z", "first", 0, "depthBits"),
        ("wc", "dc", 1, "first"), ("depthBits", "first", 0, "depthBits"),
    ];

    [Theory]
    [InlineData("water.triangle")]
    [InlineData("water.clipmap-triangle")]
    public void EmbeddedTriangleRetainsOrderedInterpolationAndRestoringQuotient(string id)
    {
        var stage = Render3DShaderBundle.Get(id).Fragment;
        VerifyText(Normalize(stage.Hlsl));
        VerifyText(Normalize(stage.Msl));
        VerifySpirv(stage.Spirv.Span);
    }

    [Theory]
    [InlineData("water.triangle", false)]
    [InlineData("water.triangle", true)]
    [InlineData("water.clipmap-triangle", false)]
    [InlineData("water.clipmap-triangle", true)]
    public void EmissionContractRejectsCorruptedInterpolationRoutes(string id, bool metal)
    {
        var stage = Render3DShaderBundle.Get(id).Fragment;
        string source = Normalize(metal ? stage.Msl : stage.Hlsl);
        VerifyText(source);
        string interpolate = Function(source, "opticsInterpolate");
        for (int i = 0; i < Slots.Length; i++)
        {
            string slot = Slots[i], other = Slots[(i + 1) % Slots.Length];
            string good = $"if(destination=={i}){{{slot}=result;}}";
            RejectWithin(interpolate, good, $"if(destination=={(i + 1) % Slots.Length}){{{slot}=result;}}");
            RejectWithin(interpolate, good, $"if(destination=={i}){{{slot}={slot};}}");
            RejectWithin(interpolate, good, good + $"else{{{slot}={other};}}");
        }

        string round = Function(source, "opticsRound");
        string pack = ReturnExpressions(round).Last();
        foreach (string name in new[] { "Add", "Mul", "Div" })
        {
            string function = Function(source, "optics" + name);
            string helperReturn = ReturnExpressions(function).Last();
            foreach ((string operand, string parameter) in new[] { ("left", "a"), ("right", "b") })
            {
                RejectWithin(interpolate, $"result=optics{name}(left,right);", $"result={operand};");
                RejectWithin(function, $"return{helperReturn};", $"return{parameter};");
                RejectWithin(round, $"return{pack};", parameter == "a" ? "returnsign;" : "returnsig;");
            }
        }
        string add = Function(source, "opticsAdd");
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => VerifyText(source.Replace(add,
            add.Replace("returnb;", "return_swapped;", StringComparison.Ordinal)
                .Replace("returna;", "returnb;", StringComparison.Ordinal)
                .Replace("return_swapped;", "returna;", StringComparison.Ordinal), StringComparison.Ordinal)));
        RejectWithin(Function(source, "opticsDiv"), "uintsign=(a^b)&2147483648;",
            "uintsign=asuint(asfloat(a)/asfloat(b));");

        void RejectWithin(string scope, string before, string after)
        {
            Assert.Single(Regex.Matches(scope, Regex.Escape(before)));
            string changed = scope.Replace(before, after, StringComparison.Ordinal);
            Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => VerifyText(source.Replace(scope, changed, StringComparison.Ordinal)));
        }
    }

    static void VerifyText(string source)
    {
        string interpolate = Function(source, "opticsInterpolate");
        Assert.Contains("if(step<23)", interpolate);
        Assert.Contains("result=opticsAdd(left,right);", interpolate);
        Assert.Contains("result=opticsMul(left,right);", interpolate);
        Assert.Contains("result=opticsDiv(left,right);", interpolate);
        Assert.Equal("depthBits", ReturnExpressions(interpolate).Last());
        Assert.DoesNotMatch(@"\buint\w*\[16\]", interpolate);
        VerifySchedule(interpolate);

        string divide = Function(source, "opticsDiv");
        Assert.Contains("uintsign=(a^b)&2147483648;", divide);
        Assert.Contains("if((a&2147483647)==0){returnsign;}", divide);
        Assert.Contains("if(bit<27)", divide);
        Assert.Contains("if(bit!=26)", divide);
        Assert.Contains("if(remainder>=divisor){", divide);
        Assert.Contains("remainder=remainder-divisor;", divide);
        Assert.Contains("if(remainder!=0){sig=sig|1;}", divide);
        Assert.Equal("opticsRound(sign,exponent,sig)", ReturnExpressions(divide).Last());
        Assert.DoesNotMatch(@"[/]|\b(?:rcp|reciprocal|asfloat|float\()", divide + interpolate);
        Assert.Matches(@"bool(_S\d+)=am==0;.*if\(\1\)\{returnb;\}", Function(source, "opticsAdd"));
        Assert.Contains("if(bm==0){returna;}", Function(source, "opticsAdd"));
        Assert.StartsWith("opticsRound(sign,", ReturnExpressions(Function(source, "opticsAdd")).Last());
        Assert.StartsWith("opticsRound(sign,", ReturnExpressions(Function(source, "opticsMul")).Last());
        string round = Function(source, "opticsRound");
        Assert.Contains("opticsJam(sig,1-exponent)", round);
        Assert.Contains("tail>4", round);
        Assert.Contains("tail==4", round);
        Assert.Contains("(m&1)!=0", round);
        Assert.Matches(@"^\(sign\|\(uint\(\w+\)<<23\)\)\|\(m&8388607\)$", ReturnExpressions(round).Last());

        string wide = Function(source, "opticsOrientWide");
        Assert.Matches(@"(?:uint4products\[6\]|array<uint4,6>products);", wide);
        Assert.Contains("if(word<18)", wide);
        Assert.DoesNotContain("products[18]", wide);
        Assert.Matches(@"int(_S\d+)=term;.*products\[\1\]=uint4\(", wide);
        Assert.Contains("uint4product=products[term];", wide);
        Assert.DoesNotMatch(@"products\[[^\]]+\]\[[^\]]+\]", wide);
    }

    static void VerifySchedule(string interpolate)
    {
        Match[] reads = Regex.Matches(interpolate, @"uint(?<value>_S\d+)=opticsScalar\(atlas,width,triangle(?:\+(?<offset>\d))?\);")
            .Cast<Match>().ToArray();
        Assert.Equal(9, reads.Length);
        string[] coordinates = ["a.x", "a.y", "a.z", "b.x", "b.y", "b.z", "c.x", "c.y", "c.z"];
        var sampled = reads.ToDictionary(m => m.Groups["value"].Value,
            m => coordinates[m.Groups["offset"].Success ? Int(m.Groups["offset"].Value) : 0], StringComparer.Ordinal);

        var cases = Regex.Matches(interpolate, @"case(?<index>\d+):\{(?<body>[^}]+)\}");
        Assert.Equal(Steps.Length, cases.Count);
        for (int i = 0; i < cases.Count; i++)
        {
            var row = cases[i];
            Assert.Equal(i, Int(row.Groups["index"].Value));
            var definition = new Dictionary<string, string>(sampled, StringComparer.Ordinal);
            foreach (Match assignment in Regex.Matches(row.Groups["body"].Value, @"(?:uint)?(\w+)=([^;]+);"))
                definition[assignment.Groups[1].Value] = assignment.Groups[2].Value;
            string dest = definition["destination"];
            bool currentStep = Regex.IsMatch(interpolate, @"\bint" + Regex.Escape(dest) + @"=int\(step\);");
            int destination = currentStep ? i : Int(dest);
            Assert.Equal(Steps[i], (Resolve("left"), Resolve("right"), Int(definition["operation"]), Slots[destination]));

            string Resolve(string value)
            {
                string expression = definition.GetValueOrDefault(value, value);
                if (expression == value) return value;
                string[] parts = expression.Split('^', 2);
                string operand = Resolve(parts[0]);
                return parts.Length == 1 ? operand : parts[1] == "2147483648" ? "-" + operand : parts[1] + "^" + operand;
            }
        }

        for (int i = 0; i < Slots.Length; i++)
        {
            string slot = Slots[i];
            Assert.Contains($"uint{slot}=0;", interpolate);
            Assert.Contains($"if(destination=={i}){{{slot}=result;}}", interpolate);
            Assert.Equal(2, Regex.Matches(interpolate, @"\b(?:uint)?" + slot + @"=(?!=)").Count);
        }
    }

    static void VerifySpirv(ReadOnlySpan<byte> spirv)
    {
        var code = Decode(spirv);
        var constants = code.Where(i => i.Op == 43 && i.Args.Length == 3).ToDictionary(i => i.Args[1], i => i.Args[2]);
        var schedule = Assert.Single(code, i => i.Op == 251 && i.Args.Length == 48);
        Assert.Equal(Enumerable.Range(0, 23).Select(i => (uint)i), schedule.Args.Skip(2).Where((_, i) => i % 2 == 0));
        var scheduleBound = Assert.Single(code, i => i.Op == 176 && i.Args[2] == schedule.Args[0] && constants.GetValueOrDefault(i.Args[3]) == 23);
        int scheduleStart = code.IndexOf(scheduleBound);
        var scheduleLoop = code.Take(scheduleStart).Last(i => i.Op == 246);
        Assert.Equal(2u, scheduleLoop.Args[2]);
        int scheduleEnd = code.FindIndex(scheduleStart, i => i.Op == 248 && i.Args[0] == scheduleLoop.Args[0]);
        Assert.True(scheduleEnd > scheduleStart);
        Instruction[] slice = code.GetRange(scheduleStart, scheduleEnd - scheduleStart).ToArray();
        Assert.DoesNotContain(slice, i => i.Op is 134 or 135 or 136 or 140 or 141);

        var quotientBound = Assert.Single(slice, i => i.Op is 176 or 177 && constants.GetValueOrDefault(i.Args[3]) == 27);
        int quotientStart = code.IndexOf(quotientBound);
        var quotientLoop = code.Take(quotientStart).Last(i => i.Op == 246);
        Assert.Equal(2u, quotientLoop.Args[2]);
        int quotientEnd = code.FindIndex(quotientStart, i => i.Op == 248 && i.Args[0] == quotientLoop.Args[0]);
        Assert.InRange(quotientEnd, quotientStart + 1, scheduleEnd - 1);
        var restoring = code.GetRange(quotientStart, quotientEnd - quotientStart);
        var compare = Assert.Single(restoring, i => i.Op == 174); // OpUGreaterThanEqual.
        Assert.Contains(restoring, i => i.Op == 130 && i.Args[2..].SequenceEqual(compare.Args[2..]));
        Assert.Contains(restoring, i => i.Op == 196 && constants.GetValueOrDefault(i.Args[3]) == 1); // Quotient shift.
        Assert.Contains(restoring, i => i.Op == 197 && constants.GetValueOrDefault(i.Args[3]) == 1); // Quotient bit.
        var sticky = code[quotientEnd + 1];
        Assert.Equal(171u, sticky.Op);
        Assert.Equal(compare.Args[2], sticky.Args[2]);
        Assert.Equal(0u, constants[sticky.Args[3]]);
        Assert.Contains(code.Skip(quotientEnd).Take(scheduleEnd - quotientEnd),
            i => i.Op == 199 && constants.GetValueOrDefault(i.Args[3]) == 7); // Guard, round and sticky feed the final pack.
    }

    static List<Instruction> Decode(ReadOnlySpan<byte> bytes)
    {
        var words = MemoryMarshal.Cast<byte, uint>(bytes);
        Assert.Equal(0x07230203u, words[0]);
        var instructions = new List<Instruction>();
        for (int offset = 5; offset < words.Length;)
        {
            int size = (int)(words[offset] >> 16);
            Assert.InRange(size, 1, words.Length - offset);
            instructions.Add(new(words[offset] & 65535u, words[(offset + 1)..(offset + size)].ToArray()));
            offset += size;
        }
        return instructions;
    }

    internal static void VerifyOptimizedDxbcQuotient(string text)
    {
        var loops = Regex.Matches(text, @"(?ms)^\s*loop\s*\r?\n(?:(?!\b(?:loop|endloop)\b).)*\bendloop\b");
        Assert.NotEmpty(loops);
        Assert.Contains(loops.Cast<Match>(), loop =>
            Regex.IsMatch(loop.Value, @"\b(?:ilt|ige|ult|uge|ieq|ine)\b[^\r\n]*\bl\((?:26|27|0x0*1[ab])[,)]")
            && loop.Value.Contains("ishl", StringComparison.Ordinal)
            && Regex.IsMatch(loop.Value, @"\b(?:ult|uge)\b")
            && !Regex.IsMatch(loop.Value, @"\b(?:div|rcp)\b"));
    }

    static string Normalize(string text)
    {
        text = Regex.Replace(text, @"\b([a-zA-Z]\w*?)_\d+\b", "$1");
        text = Regex.Replace(text, @"\bint\((-?\d+)\)", "$1");
        text = Regex.Replace(text, @"(?<=\d)[UL]\b|\s+", "");
        return text;
    }

    static string Function(string text, string name)
    {
        Match signature = Regex.Match(text, @"(?:uint|int|bool)" + name + @"\([^{}]*\)\{");
        Assert.True(signature.Success, name);
        int start = signature.Index + signature.Length;
        int depth = 1;
        for (int i = start; i < text.Length; i++)
        {
            if (text[i] == '{') depth++;
            if (text[i] == '}' && --depth == 0) return text[start..i];
        }
        throw new InvalidOperationException(name);
    }

    static string[] ReturnExpressions(string function) =>
        Regex.Matches(function, @"return([^;]+);").Select(m => m.Groups[1].Value).ToArray();

    static int Int(string value) => int.Parse(value, CultureInfo.InvariantCulture);
    sealed record Instruction(uint Op, uint[] Args);
}

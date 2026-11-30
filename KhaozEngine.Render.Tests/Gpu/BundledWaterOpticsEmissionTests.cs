using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using KhaozEngine.Render3D.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class BundledWaterOpticsEmissionTests
{
    const string ArithmeticDispatch = "if(operation==0){result=opticsAdd(left,right);}else{" +
        "if(operation==1){result=opticsMul(left,right);}else{result=opticsDiv(left,right);}}";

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
        foreach (string text in new[] { stage.Hlsl, stage.Msl })
        {
            VerifyText(Normalize(text));
            string raw = Normalize(text, preserveNames: true);
            WaterOpticsQuotientText.Verify(Function(raw, "opticsDiv"), Function(raw, "opticsRound"));
        }
        WaterOpticsQuotientSpirv.Verify(stage.Spirv.Span);
    }

    [Theory]
    [InlineData("water.triangle", "hlsl")]
    [InlineData("water.triangle", "msl")]
    [InlineData("water.triangle", "spirv")]
    [InlineData("water.clipmap-triangle", "hlsl")]
    [InlineData("water.clipmap-triangle", "msl")]
    [InlineData("water.clipmap-triangle", "spirv")]
    public void EmissionRejectsATwoBitQuotientShift(string id, string carrier)
    {
        var fragment = Render3DShaderBundle.Get(id).Fragment;
        if (carrier == "spirv")
        {
            byte[] changed = WaterOpticsQuotientSpirv.WithTwoBitShift(fragment.Spirv.Span);
            Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => WaterOpticsQuotientSpirv.Verify(changed));
            return;
        }

        string source = Normalize(carrier == "hlsl" ? fragment.Hlsl : fragment.Msl, preserveNames: true);
        string divide = Function(source, "opticsDiv");
        string shift = Assert.Single(Regex.Matches(divide, @"uintsig_\d+=sig_\d+<<1;")).Value;
        string mutant = divide.Replace(shift, shift.Replace("<<1", "<<2", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => WaterOpticsQuotientText.Verify(mutant, Function(source, "opticsRound")));
    }

    [Theory]
    [InlineData("water.triangle", "hlsl")]
    [InlineData("water.triangle", "msl")]
    [InlineData("water.triangle", "spirv")]
    [InlineData("water.clipmap-triangle", "hlsl")]
    [InlineData("water.clipmap-triangle", "msl")]
    [InlineData("water.clipmap-triangle", "spirv")]
    public void EmissionRejectsAnOverwriteOfTheSelectedQuotient(string id, string carrier)
    {
        var fragment = Render3DShaderBundle.Get(id).Fragment;
        if (carrier == "spirv")
        {
            byte[] mutant = WaterOpticsQuotientSpirv.WithOverwrittenQuotient(fragment.Spirv.Span);
            Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => WaterOpticsQuotientSpirv.Verify(mutant));
            return;
        }

        string source = Normalize(carrier == "hlsl" ? fragment.Hlsl : fragment.Msl);
        Assert.Single(Regex.Matches(source, Regex.Escape(ArithmeticDispatch)));
        string changed = source.Replace(ArithmeticDispatch, ArithmeticDispatch + "if(operation==2){result=0;}",
            StringComparison.Ordinal);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => VerifyText(changed));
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
        string slotWrites = string.Concat(Slots.Select((slot, index) => $"if(destination=={index}){{{slot}=result;}}"));
        Assert.Contains("uintresult;" + ArithmeticDispatch + slotWrites, interpolate);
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
            Assert.Equal(2, Regex.Matches(interpolate, @"\b(?:uint)?" + slot + @"=(?!=)").Count);
        }
    }

    static string Normalize(string text, bool preserveNames = false)
    {
        if (!preserveNames) text = Regex.Replace(text, @"\b([a-zA-Z]\w*?)_\d+\b", "$1");
        text = Regex.Replace(text, @"\bint\((-?\d+)\)", "$1");
        text = Regex.Replace(text, @"(?<=\d)[UL]\b|\s+", "");
        return text;
    }

    static string Function(string text, string name)
    {
        Match signature = Regex.Match(text, @"(?:uint|int|bool)" + name + @"(?:_\d+)?\([^{}]*\)\{");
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
}

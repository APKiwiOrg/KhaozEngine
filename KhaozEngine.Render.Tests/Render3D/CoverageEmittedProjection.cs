using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace KhaozEngine.Tests.Render3D;

internal static class CoverageEmittedProjection
{
    internal static bool HasOrderedOutputs(string source, string entryPoint, string id, bool metal)
    {
        source = Regex.Replace(source, @"//[^\r\n]*|/\*[\s\S]*?\*/", " ");
        var reducer = Regex.Match(source,
            @"\bfloat\s+(?<name>\w+)\(float4\s+(?<row>\w+),\s*float4\s+(?<vector>\w+)\)\s*\{\s*return\s+(?<sum>[^;]+);\s*\}");
        if (!reducer.Success) return false;
        if (!HasOrderedReducer(source, reducer, metal)) return false;

        const string namedVector = @"(?<name>\w+)\s*\([^{};\r\n]+\)\s*\{";
        string dot = Regex.Escape(reducer.Groups["name"].Value);
        string call = $@"{dot}\((?<matrix>\w+)\[(?:int\(0\)|0L?)\],(?<vector>\w+)\)";
        for (int lane = 1; lane < 4; lane++)
            call += $@",{dot}\(\k<matrix>\[(?:int\({lane}\)|{lane}L?)\],\k<vector>\)";
        var transform = Regex.Matches(source, @"\bfloat4\s+" + namedVector + @"(?<body>[^{}]+)\}")
            .SingleOrDefault(method => Regex.IsMatch(Compact(method.Groups["body"].Value), $@"\Areturnfloat4\({call}\);\z"));
        if (transform is null) return false;

        string function = transform.Groups["name"].Value;
        var entry = Regex.Match(source, $@"\b(?<result>\w+)\s+{Regex.Escape(entryPoint)}\([^{{}};\r\n]+\)\s*\{{");
        if (!entry.Success) return false;
        var result = Regex.Match(source, $@"\bstruct\s+{Regex.Escape(entry.Groups["result"].Value)}\s*\{{(?<fields>[^}}]+)\}}");
        if (!result.Success) return false;
        int start = entry.Index + entry.Length - 1;
        string body = source[(start + 1)..EndOf(source, start, '{', '}')];
        body = Regex.Replace(body, @"\(\s*&\s*(?<owner>\w+)\s*\)\s*->\s*", "${owner}.");
        var returned = Regex.Match(body, @"\breturn\s+(?<value>\w+)\s*;\s*\z");
        if (!returned.Success || Regex.Matches(body, @"\breturn\b").Count != 1) return false;

        var trace = new CoverageProjectionOutputTrace(body);
        string resultVariable = returned.Groups["value"].Value;
        bool cascade = id.StartsWith("coverage.cascade", StringComparison.Ordinal);
        int[] clip = Output(@"(?:\:\s*SV_Position|\[\[position\]\])", cascade);
        if (clip.Length != 1) return false;
        if (!id.EndsWith("-motion", StringComparison.Ordinal)) return true;

        int[] current = Output(@"(?:\:\s*TEXCOORD10|\[\[user\(TEXCOORD_10\)\]\])", false);
        int[] previous = Output(@"(?:\:\s*TEXCOORD11|\[\[user\(TEXCOORD_11\)\]\])", false);
        return current.Length == 1 && previous.Length == 2 && previous.Contains(current[0])
            && current[0] != clip[0] && !previous.Contains(clip[0]);

        int[] Output(string semantic, bool allowClamp)
        {
            var field = Regex.Match(result.Groups["fields"].Value, $@"\bfloat4\s+(?<name>\w+)\s*{semantic}\s*;");
            return field.Success
                ? trace.Origins(resultVariable + "." + field.Groups["name"].Value, returned.Index,
                    value => allowClamp ? IsClampedProjection(source, value, function) : IsCall(value, function))
                : [];
        }
    }

    static bool HasOrderedReducer(string source, Match reducer, bool metal)
    {
        string row = reducer.Groups["row"].Value, vector = reducer.Groups["vector"].Value;
        string Product(char lane, string multiply) => $@"{multiply}\({row}\.{lane},{vector}\.{lane}\)";
        string first = Product('x', @"(?<multiply>\w+)");
        string second = Product('y', @"\k<multiply>");
        string third = Product('z', @"\k<multiply>");
        string last = Product('w', @"\k<multiply>");
        var sum = Regex.Match(Compact(reducer.Groups["sum"].Value),
            $@"\A(?<add>\w+)\(\k<add>\(\k<add>\({first},{second}\),{third}\),{last}\)\z");
        return sum.Success && IsRoundedOperation(source, sum.Groups["multiply"].Value, '*', metal)
            && IsRoundedOperation(source, sum.Groups["add"].Value, '+', metal);
    }

    static bool IsRoundedOperation(string source, string name, char operation, bool metal)
    {
        var helper = Regex.Match(source, $@"\bfloat\s+{name}\(float\s+(?<a>\w+),\s*float\s+(?<b>\w+)\)\s*\{{(?<body>[^{{}}]+)\}}");
        if (!helper.Success) return false;
        string a = helper.Groups["a"].Value, b = helper.Groups["b"].Value;
        string body = Compact(helper.Groups["body"].Value);
        if (metal)
            return body == (operation == '*' ? $"returnfma({a},{b},-0.0f);" : $"return{a}+{b};");
        return Regex.IsMatch(body, $@"\Aprecisefloat(?<result>\w+)={a}{Regex.Escape(operation.ToString())}{b};return\k<result>;\z");
    }

    static bool IsClampedProjection(string source, string value, string transform)
    {
        var call = Regex.Match(value, @"\A(?<name>\w+)\(\s*");
        if (!call.Success || !value.AsSpan(call.Length).StartsWith(transform + "(", StringComparison.Ordinal)) return false;
        int projectedEnd = EndOf(value, call.Length + transform.Length, '(', ')');
        if (projectedEnd >= value.Length
            || !Regex.IsMatch(value[(projectedEnd + 1)..], @"\A\s*,\s*&?\w+(?:\.\w+)+\s*\)\z")) return false;
        string clamp = Regex.Escape(call.Groups["name"].Value);
        var helper = Regex.Match(source, $@"\bfloat4\s+{clamp}\(float4\s+(?<clip>\w+),\s*(?:out float|float thread\*)\s*(?<out>\w+)\)\s*\{{(?<body>[^{{}}]+)\}}");
        if (!helper.Success) return false;

        string clip = Regex.Escape(helper.Groups["clip"].Value), depthOut = Regex.Escape(helper.Groups["out"].Value);
        return Regex.IsMatch(Compact(helper.Groups["body"].Value),
            $@"\A(?:thread)?float4(?<copy>\w+)={clip};float(?<depth>\w+)={clip}\.z;\*?{depthOut}=\k<depth>/{clip}\.w;\k<copy>(?:\.z|\[2L?\])=max\(\k<depth>,0\.0f\);return\k<copy>;\z");
    }

    static bool IsCall(string value, string name) => value.StartsWith(name + "(", StringComparison.Ordinal)
        && EndOf(value, name.Length, '(', ')') == value.Length - 1;

    static int EndOf(string text, int start, char open, char close)
    {
        int depth = 0;
        for (int i = start; i < text.Length; i++)
        {
            if (text[i] == open) depth++;
            if (text[i] == close && --depth == 0) return i;
        }
        return text.Length;
    }

    static string Compact(string s) => Regex.Replace(s, @"\s+", "");
}

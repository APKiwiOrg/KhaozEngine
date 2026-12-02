using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace KhaozEngine.Tests.Gpu;

internal sealed class MslNeutralDiscardReturn(string msl, string entryBody, string resultType)
{
    const string Identifier = @"[A-Za-z_]\w*";
    const string FloatType = @"float[234]?";
    const string ZeroScalar = @"0(?:\.0+f?)?";
    const string ZeroVector = @"float[234]\s*\(\s*" + ZeroScalar + @"(?:\s*,\s*" + ZeroScalar + @")*\s*\)";
    const string ZeroValue = "(?:" + ZeroScalar + "|" + ZeroVector + ")";
    const string Argument = @"(?<arg>" + ZeroValue + "|" + Identifier + ")";
    const string Arguments = Argument + @"(?:\s*,\s*" + Argument + ")*";

    internal bool IsNeutralExit(int afterDiscard)
    {
        string type = Regex.Escape(resultType);
        var exit = Regex.Match(entryBody[afterDiscard..], @"\A\s*(?:(?:const\s+)?" + type
            + @"\s+(?<local>" + Identifier + @")\s*=\s*[^;]+;\s*)?return\s+(?<value>[^;]+);");
        if (!exit.Success) return false;

        var returned = exit.Groups["value"];
        string expression = returned.Value.Trim();
        var local = exit.Groups["local"];
        if (local.Success && local.Value != expression) return false;

        string prefix = entryBody[..(afterDiscard + returned.Index)];
        if (Regex.IsMatch(expression, @"\A" + Identifier + @"\z"))
        {
            var initializer = StableInitializer(prefix, type, expression, allowPriorReturns: true);
            if (initializer is null) return false;
            expression = initializer.Groups["initializer"].Value.Trim();
            prefix = prefix[..initializer.Index];
        }

        const string target = @"(?:color\(\d+\)|depth\(any\))";
        const string member = @"(?<memberType>" + FloatType + @")\s+(?<member>" + Identifier + @")\s*\[\[" + target + @"\]\]\s*;";
        var structure = Regex.Match(msl, @"(?m)^struct\s+" + type + @"\s*\{\s*(?:" + member + @"\s*)+\};");
        if (!structure.Success) return false;
        var members = structure.Groups["member"].Captures;
        var memberTypes = structure.Groups["memberType"].Captures;

        var aggregate = Regex.Match(expression, @"\A(?:" + type + @"\s*)?\{\s*(?:" + Arguments + @")?\s*\}\z");
        if (aggregate.Success)
        {
            var args = aggregate.Groups["arg"].Captures;
            return args.Count <= members.Count && args.All(arg => IsZeroArgument(arg.Value, prefix));
        }

        var call = Regex.Match(expression, @"\A(?<function>" + Identifier + @")\s*\(\s*" + Arguments + @"\s*\)\z");
        if (!call.Success) return false;
        var arguments = call.Groups["arg"].Captures;
        return arguments.Count == members.Count
            && arguments.All(arg => IsZeroArgument(arg.Value, prefix))
            && CopiesArgumentsIntoResult(type, call.Groups["function"].Value, members, memberTypes);
    }

    bool CopiesArgumentsIntoResult(string type, string function, CaptureCollection members, CaptureCollection memberTypes)
    {
        // Slang can lower a zero aggregate to a helper that copies its arguments into the target fields.
        string name = Regex.Escape(function);
        if (Regex.Matches(msl, @"(?m)^[ \t]*(?:\w+\s+)+" + name + @"\s*\([^;{}]*\)\s*\{").Count != 1)
            return false;

        const string parameter = @"(?<parameterType>" + FloatType + @")\s+(?<parameter>" + Identifier + ")";
        const string assignment = @"\(&\k<result>\)->(?<target>" + Identifier + @")\s*=\s*(?<from>" + Identifier + @")\s*;";
        var helper = Regex.Match(msl, @"(?m)^" + type + @"\s+" + name
            + @"\s*\(\s*" + parameter + @"(?:\s*,\s*" + parameter + @")*\s*\)\s*\{\s*thread\s+" + type
            + @"\s+(?<result>" + Identifier + @")\s*;\s*(?:" + assignment + @"\s*)+return\s+\k<result>\s*;\s*\}");
        if (!helper.Success) return false;

        var parameters = helper.Groups["parameter"].Captures;
        var parameterTypes = helper.Groups["parameterType"].Captures;
        var targets = helper.Groups["target"].Captures;
        var values = helper.Groups["from"].Captures;
        if (parameters.Count != members.Count || targets.Count != members.Count) return false;

        var inputs = parameters.Zip(parameterTypes).ToDictionary(pair => pair.First.Value, pair => pair.Second.Value);
        var outputs = members.Zip(memberTypes).ToDictionary(pair => pair.First.Value, pair => pair.Second.Value);
        return targets.Zip(values).All(pair => outputs.Remove(pair.First.Value, out string? fieldType)
            && inputs.TryGetValue(pair.Second.Value, out string? parameterType) && fieldType == parameterType);
    }

    static bool IsZeroArgument(string expression, string prefix)
    {
        if (Regex.IsMatch(expression, @"\A" + ZeroValue + @"\z")) return true;
        if (!Regex.IsMatch(expression, @"\A" + Identifier + @"\z")) return false;
        var initializer = StableInitializer(prefix, FloatType, expression);
        return initializer is not null
            && Regex.IsMatch(initializer.Groups["initializer"].Value.Trim(), @"\A" + ZeroValue + @"\z");
    }

    static Match? StableInitializer(string prefix, string type, string name, bool allowPriorReturns = false)
    {
        string identifier = Regex.Escape(name);
        var declarations = Regex.Matches(prefix, @"(?m)^[ \t]*(?:const\s+)?" + type + @"\s+"
            + identifier + @"\s*=\s*(?<initializer>[^;]+);");
        if (declarations.Count != 1) return null;

        var declaration = declarations[0];
        string intervening = prefix[(declaration.Index + declaration.Length)..];
        // Any other use could write the local or expose it through a reference.
        string uses = allowPriorReturns
            ? Regex.Replace(intervening, @"\breturn\s+" + identifier + @"\s*;", "")
            : intervening;
        if (Regex.IsMatch(uses, @"\b" + identifier + @"\b")) return null;

        int nesting = 0;
        foreach (char token in intervening)
        {
            if (token == '{') nesting++;
            if (token == '}' && --nesting < 0) return null;
        }
        return declaration;
    }
}

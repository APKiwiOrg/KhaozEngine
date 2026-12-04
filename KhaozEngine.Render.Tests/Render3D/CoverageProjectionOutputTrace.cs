using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace KhaozEngine.Tests.Render3D;

internal sealed class CoverageProjectionOutputTrace(string body)
{
    const string Target = @"[A-Za-z_]\w*(?:\s*(?:\.\s*\w+|\[[^\[\]\r\n;]*\]))*";
    const string Operator = @"(?:<<|>>|[-+*/%&|^])?=(?!=)|\+\+|--";
    static readonly Regex Mutation = new(
        $@"(?<![\w.>])(?:(?<op>\+\+|--)\s*(?<target>{Target})|(?<target>{Target})\s*(?<op>{Operator}))");
    static readonly Regex Reference = new(@"\A\w+(?:\.\w+)*\z");

    readonly Write[] writes = Mutation.Matches(body).Select(match => ReadWrite(body, match)).ToArray();

    readonly record struct Write(string Target, string Operator, string Value, int Index);

    internal int[] Origins(string reference, int before, Func<string, bool> isProjection)
        => Trace(reference, before, isProjection)?.Distinct().ToArray() ?? [];

    int[]? Trace(string reference, int before, Func<string, bool> isProjection)
    {
        var relevant = writes.Where(write => write.Index < before && (write.Target == reference
            || Extends(write.Target, reference) || Extends(reference, write.Target))).ToArray();
        if (relevant.Length is < 1 or > 2
            || relevant.Any(write => write.Operator != "=" || Extends(write.Target, reference))) return null;

        if (relevant.Any(write => write.Target != reference))
            return relevant is [var alias] && Reference.IsMatch(alias.Value)
                ? Trace(alias.Value + reference[alias.Target.Length..], alias.Index, isProjection)
                : null;

        var origins = new List<int>();
        foreach (var write in relevant)
        {
            if (isProjection(write.Value)) origins.Add(write.Index);
            else if (Reference.IsMatch(write.Value) && Trace(write.Value, write.Index, isProjection) is { } nested)
                origins.AddRange(nested);
            else return null;
        }
        return origins.ToArray();
    }

    static bool Extends(string path, string prefix) => path.Length > prefix.Length
        && path.StartsWith(prefix, StringComparison.Ordinal) && path[prefix.Length] is '.' or '[';

    static Write ReadWrite(string body, Match match)
    {
        int start = match.Index + match.Length;
        string op = match.Groups["op"].Value;
        int end = op == "=" ? body.IndexOf(';', start) : -1;
        string value = end >= 0 ? body[start..end].Trim() : "";
        return new(Regex.Replace(match.Groups["target"].Value, @"\s+", ""), op, value, match.Index);
    }
}

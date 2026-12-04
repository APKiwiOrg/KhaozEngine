using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace KhaozEngine.Tests.Render3D;

internal sealed class CoverageProjectionOutputTrace(string body)
{
    const string Path = @"[A-Za-z_]\w*(?:\s*\.\s*\w+)*";
    static readonly Regex Access = new($@"(?<!\w){Path}");
    static readonly Regex Assignment = new($@"(?<![\w.>])(?<target>{Path})\s*=(?!=)\s*(?<value>[^;]+);");
    static readonly Regex Declaration = new(@"(?m)^\s*(?:thread\s+)?(?!return\b)\w+\s+(?<name>\w+)\s*;");
    static readonly Regex Reference = new($@"\A{Path}\z");

    readonly Write[] writes = Assignment.Matches(body).Select(ReadWrite).ToArray();
    readonly AccessSite[] accesses = Access.Matches(body).Select(match => new AccessSite(Compact(match.Value), match.Index)).ToArray();
    readonly HashSet<int> declarations = Declaration.Matches(body).Select(match => match.Groups["name"].Index).ToHashSet();

    readonly record struct Write(string Target, string Value, int Index, int? CopyIndex);
    readonly record struct AccessSite(string Path, int Index);

    internal int[] Origins(string reference, int before, Func<string, bool> isProjection)
        => Trace(reference, before, isProjection)?.Distinct().ToArray() ?? [];

    int[]? Trace(string reference, int before, Func<string, bool> isProjection)
    {
        var relevant = writes.Where(write => write.Index < before && Overlaps(write.Target, reference)).ToArray();
        if (relevant.Length is < 1 or > 2 || relevant.Any(write => Extends(write.Target, reference))) return null;
        if (accesses.Any(access => access.Index < before && Overlaps(access.Path, reference)
            && !declarations.Contains(access.Index) && !relevant.Any(write => write.Index == access.Index)
            && !writes.Any(write => write.CopyIndex == access.Index && !Extends(access.Path, reference))))
            return null;

        if (relevant.Any(write => write.Target != reference))
            return relevant is [var alias] && alias.CopyIndex.HasValue
                ? Trace(alias.Value + reference[alias.Target.Length..], alias.Index, isProjection)
                : null;

        var origins = new List<int>();
        foreach (var write in relevant)
        {
            if (isProjection(write.Value)) origins.Add(write.Index);
            else if (write.CopyIndex.HasValue && Trace(write.Value, write.Index, isProjection) is { } nested)
                origins.AddRange(nested);
            else return null;
        }
        return origins.ToArray();
    }

    static bool Overlaps(string a, string b) => a == b || Extends(a, b) || Extends(b, a);

    static bool Extends(string path, string prefix) => path.Length > prefix.Length
        && path.StartsWith(prefix, StringComparison.Ordinal) && path[prefix.Length] == '.';

    static Write ReadWrite(Match match)
    {
        var value = match.Groups["value"];
        string rhs = value.Value.TrimEnd();
        bool copy = Reference.IsMatch(rhs);
        return new(Compact(match.Groups["target"].Value), copy ? Compact(rhs) : rhs, match.Index, copy ? value.Index : null);
    }

    static string Compact(string value) => Regex.Replace(value, @"\s+", "");
}

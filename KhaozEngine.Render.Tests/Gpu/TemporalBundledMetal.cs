using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using KhaozEngine.Gpu;

namespace KhaozEngine.Tests.Gpu;

internal static class TemporalBundledMetal
{
    internal enum Failure { CurrentLoads, HistoryGathers, RangeGuard }

    internal static HashSet<Failure> Inspect(GpuShaderProgram program, string source)
    {
        var failures = new HashSet<Failure>();
        var (decisions, _) = TemporalArtifactRoles.Work(program);
        if (decisions == 0)
        {
            if (source.Contains(".gather(", StringComparison.Ordinal)) failures.Add(Failure.HistoryGathers);
            return failures;
        }

        Match[] currentReads = Readers(source, @"(?:KeyShadowVisibility|inputs_currentVisibility)_\d+");
        var currentReaders = currentReads.Select(match => match.Groups["reader"].Value).Distinct().ToArray();
        if (currentReaders.Length != 1 || currentReaders.Any(reader =>
                Regex.Matches(Body(source, reader), @"\.read\(").Count != 9
                || Loops(Body(source, reader))))
            failures.Add(Failure.CurrentLoads);

        Match[] previous = Readers(source, @"(?:PreviousKeyShadowVisibility|inputs_previousVisibility)_\d+");
        Match[] depth = Readers(source, @"(?:PrevDepth|inputs_surface_previousDepth)_\d+");
        if (previous.Length == 0 || previous.Length != depth.Length
            || !previous.Select(Reader).SequenceEqual(depth.Select(Reader))
            || previous.Any(match => !HasGatherBlock(source, Reader(match))))
            failures.Add(Failure.HistoryGathers);
        else
        {
            for (int i = 0; i < depth.Length; i++)
            {
                int start = previous[i].Index + previous[i].Length;
                if (depth[i].Index <= start || !HasRangeExit(source[start..depth[i].Index]))
                    failures.Add(Failure.RangeGuard);
            }
        }
        return failures;
    }

    static string Reader(Match match) => match.Groups["reader"].Value;

    static Match[] Readers(string source, string resource)
        => Regex.Matches(source, @"(?m)^\s*\w+\s+\w+\s*=\s*(?<reader>\w+)\(\s*(?:\(&\w+\)->)?"
            + resource + @"\s*,[^\n]*;").Cast<Match>()
            .Where(match => Regex.IsMatch(Body(source, Reader(match)), @"\.read\(|\bfloat4\s+\w+\s*=\s*\w+\("))
            .ToArray();

    static string Body(string source, string function)
        => Regex.Match(source, @"(?ms)^\w+\s+" + Regex.Escape(function)
            + @"\(texture2d<[^>]+>[^\n]*\)\s*\{(?<body>.*?)^\}").Groups["body"].Value;

    static bool Loops(string body) => Regex.IsMatch(body, @"\b(?:for|while)\s*\(");

    static bool HasGatherBlock(string source, string reader)
    {
        string body = Body(source, reader);
        var helpers = Regex.Matches(body, @"\bfloat4\s+\w+\s*=\s*(?<callee>\w+)\(")
            .Select(match => match.Groups["callee"].Value)
            .Where(callee => Body(source, callee).Contains(".gather(", StringComparison.Ordinal)).ToArray();
        return helpers.Length == 4 && !Loops(body)
            && helpers.Distinct().All(callee => Regex.Matches(Body(source, callee), @"\.gather\(").Count == 1);
    }

    static bool HasRangeExit(string region)
    {
        var margin = Regex.Match(region, @"(?m)^\s*if\([^\n]*<=\s*\((?<factor>0\.\d+)f\s*\*[^\n]*\)\s*\{[^}]*\bbreak\s*;");
        return margin.Success && float.Parse(margin.Groups["factor"].Value, CultureInfo.InvariantCulture)
            == 0.1f - 1.220703125e-4f;
    }
}

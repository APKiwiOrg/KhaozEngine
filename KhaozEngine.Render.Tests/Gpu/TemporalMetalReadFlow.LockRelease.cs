using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Failure = KhaozEngine.Tests.Gpu.TemporalBundledMetal.Failure;

namespace KhaozEngine.Tests.Gpu;

internal sealed partial class TemporalMetalReadFlow
{
    internal Failure? InspectLockRelease(string entry, int expectedSites)
    {
        string[] releases = _helpers.Keys.Where(name => IsLoweredHelper(name, "temporalReleaseLock")).ToArray();
        string[] barriers = _helpers.Keys.Where(name => IsLoweredHelper(name, "ordered")).ToArray();
        if (expectedSites == 0)
            return releases.Length == 0 && barriers.Length == 0 ? null : Failure.ReleaseGate;
        if (releases is not [var release] || barriers is not [var barrier] || !HasOrderedResult(release, barrier))
            return Failure.ReleaseArithmetic;

        // Metal leaves Fine's lock evaluation shared between the candidate and final accumulation.
        var scopes = _helpers.ToDictionary(helper => helper.Value, helper => helper.Key);
        int sites = 0;
        foreach (Match call in FunctionCalls(release))
        {
            if (!HasReleaseGate(call, release)) return Failure.ReleaseGate;
            int paths = EntryPaths(call, entry, scopes, []);
            if (paths == 0) return Failure.ReleaseGate;
            sites += paths;
        }
        return sites == expectedSites ? null : Failure.ReleaseGate;
    }

    static bool IsLoweredHelper(string name, string stem) =>
        name.StartsWith(stem + "_", StringComparison.Ordinal) && name.AsSpan(stem.Length + 1).IndexOfAnyExceptInRange('0', '9') < 0;

    Match[] FunctionCalls(string name) =>
        Regex.Matches(_source, $@"\b{Regex.Escape(name)}\s*\(").Where(match => At(match.Index) is not null).ToArray();

    int EntryPaths(Match call, string entry, Dictionary<Scope, string> functions, HashSet<string> visiting)
    {
        Scope? owner = Ancestors(At(call.Index)).LastOrDefault();
        if (owner is null || !functions.TryGetValue(owner, out string? caller) || !visiting.Add(caller)) return 0;
        int count = caller == entry ? 1 : FunctionCalls(caller).Sum(site => EntryPaths(site, entry, functions, visiting));
        visiting.Remove(caller);
        return count;
    }

    bool HasOrderedResult(string release, string barrier)
    {
        Scope ordered = _helpers[barrier];
        Scope calculation = _helpers[release];
        if (Parameters(ordered) is not [var value, var mask]
            || Parameters(calculation) is not [var input, var motion, var reactive, var edge, var width])
            return false;
        if (Compact(Body(ordered)) != $"{{return(as_type<float>(({Bits(value)}|{mask})));")
            return false;

        string body = Compact(Body(calculation));
        var widthSign = Regex.Match(body, $@"^\{{uint(?<sign>\w+)={Regex.Escape(Bits(width))}>>31U;");
        if (!widthSign.Success) return false;
        string sign = widthSign.Groups["sign"].Value;
        string Round(string operand) => $"{barrier}({operand},{sign})";
        string Keep(string operand) => Round($"1.0f-clamp({operand},0.0f,1.0f)");
        string moved = Round($"{Round(motion)}-1.0f");
        string motionKeep = Keep(Round($"{moved}*0.3333333432674408f"));
        string reactiveKeep = Keep($"{Round(reactive)}*2.0f");
        string edgeKeep = Keep(Round(edge));
        string keep = Round($"{Round($"{motionKeep}*{reactiveKeep}")}*{edgeKeep}");
        return body[widthSign.Length..] == $"return{Round($"{Round(input)}*{keep}")};"
            && FunctionCalls(barrier).All(call => At(call.Index) == calculation);
    }

    bool HasReleaseGate(Match call, string release)
    {
        Scope? gate = At(call.Index);
        if (gate?.Parent is not { } parent) return false;
        var guard = Regex.Match(Compact(gate.Header), @"^if\((?<guard>\w+)\)$");
        var assignment = Regex.Match(Compact(Body(gate)),
            $@"^\{{(?<lock>\w+)={Regex.Escape(release)}\(\k<lock>,(?<motion>\w+),(?<reactive>\w+),(?<edge>\w+),(?<sizes>\w+)\.x\);$");
        if (!guard.Success || !assignment.Success) return false;
        string condition = guard.Groups["guard"].Value;
        string value = assignment.Groups["lock"].Value;
        string sizes = assignment.Groups["sizes"].Value;
        string Accept(string test, string operand) =>
            $"if({test}){{{condition}=true;}}else{{{condition}=({Bits(operand)}&2139095040U)==2139095040U;}}";
        string predicate = Accept($"{Bits(value)}!=0U", assignment.Groups["motion"].Value)
            + Accept(condition, assignment.Groups["reactive"].Value)
            + Accept(condition, assignment.Groups["edge"].Value);
        string prefix = Compact(_source[(parent.Start + 1)..gate.Start]);
        return prefix.EndsWith($"{predicate}if({condition})", StringComparison.Ordinal)
            && HasWidthDefinition(Ancestors(parent).Last(), gate, sizes)
            && Regex.IsMatch(Compact(_source[(gate.End + 1)..parent.End]),
                $@"^if\(!\w+\)\{{\w+={Regex.Escape(value)}>0\.0f;");
    }

    bool HasWidthDefinition(Scope function, Scope gate, string sizes)
    {
        var definitions = Regex.Matches(_source[function.Start..gate.Start], $@"\b{Regex.Escape(sizes)}\s*=\s*([^;]+);");
        return definitions.Count == 1
            && Regex.IsMatch(Compact(definitions[0].Groups[1].Value), @"^\(&\(&\w+->surface_\d+\)->resolve_\d+\)->Sizes_\d+$");
    }

    static string[] Parameters(Scope function) => Regex.Matches(function.Header, @"\b(?:float|uint)\s+(\w+)\s*(?=[,)])")
        .Select(match => match.Groups[1].Value).ToArray();

    static string Bits(string operand) => $"(as_type<uint>(({operand})))";
    static string Compact(string source) => Regex.Replace(source, @"\s+", "");
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace KhaozEngine.ShaderBuild;

internal static class TextFragmentSignature
{
    private const string Attribute = @"\[\[(?<attribute>[^\]]+)\]\]";
    private static readonly Regex Struct = new(@"(?m)^\s*struct\s+(?<type>\w+)\s*\{(?<body>[^{}]*)\}\s*;");
    private static readonly Regex Declaration = new(
        @"^\s*(?:(?:(?<modifier>inout|in|out|linear|nointerpolation|noperspective|centroid|sample|precise|const)|"
        + Attribute + @")\s+)*(?<type>\w+)");
    private static readonly Regex MetalAttributes = new(Attribute);
    private static readonly Regex MetalColor = new(@"\bcolor\s*\(\s*(?<index>[0-9]+)\s*\)");
    private static readonly Regex MetalInput = new(@"\buser\s*\(\s*TEXCOORD_?(?<index>[0-9]*)\s*\)", RegexOptions.IgnoreCase);
    private static readonly Regex HlslColor = new(@":\s*SV_Target(?<index>[0-9]*)\b", RegexOptions.IgnoreCase);
    private static readonly Regex HlslInput = new(@":\s*TEXCOORD(?<index>[0-9]*)\b", RegexOptions.IgnoreCase);
    private static readonly Regex IntegralInput = new(@"^(?:bool|u?char|u?short|u?int|u?long|min(?:12|16)int|min16uint)[1-4]?\z");

    internal static FragmentCarrierSignature Read(string entryPoint, string source, bool metal)
    {
        var entry = Regex.Match(source,
            @"(?m)^[ \t]*(?:" + Attribute + @"\s*)*(?<type>\w+)\s+" + Regex.Escape(entryPoint) + @"\s*\(");
        if (!entry.Success)
            throw new FormatException("The entry declaration is missing.");
        var (parameters, parameterEnd) = ReadParameters(source, entry.Index + entry.Length);
        int body = source.IndexOf('{', parameterEnd);
        if (body < 0)
            throw new FormatException("The entry body is missing.");

        var structs = Struct.Matches(source).ToDictionary(match => match.Groups["type"].Value,
            match => match.Groups["body"].Value.Split(';', StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);
        var signature = new FragmentCarrierSignature();
        ReadColors(entry.Groups["type"].Value + source[parameterEnd..body], metal, structs, signature);
        foreach (var parameter in parameters)
        {
            var modifiers = Declaration.Match(parameter).Groups["modifier"].Captures.Select(capture => capture.Value);
            if (!metal && modifiers.Any(modifier => modifier is "out" or "inout"))
                ReadColors(parameter, metal, structs, signature);
            if (!modifiers.Contains("out") && (!metal || parameter.Contains("[[stage_in]]", StringComparison.Ordinal)
                || MetalIndex(MetalInput, parameter) is not null))
                ReadInputs(parameter, metal, structs, signature, inherited: null);
        }
        return signature;
    }

    private static (List<string> Parameters, int End) ReadParameters(string source, int start)
    {
        var parameters = new List<string>();
        int nesting = 0;
        for (int cursor = start; cursor < source.Length; cursor++)
        {
            switch (source[cursor])
            {
                case '(' or '<' or '[':
                    nesting++;
                    break;
                case ')' when nesting == 0:
                    if (cursor > start)
                        parameters.Add(source[start..cursor]);
                    return (parameters, cursor + 1);
                case ')' or '>' or ']':
                    nesting--;
                    break;
                case ',' when nesting == 0:
                    parameters.Add(source[start..cursor]);
                    start = cursor + 1;
                    break;
            }
        }
        throw new FormatException("The entry parameter list is unterminated.");
    }

    private static void ReadColors(string declaration, bool metal, Dictionary<string, string[]> structs, FragmentCarrierSignature signature)
    {
        if ((metal ? MetalIndex(MetalColor, declaration) : Index(HlslColor.Match(declaration))) is { } color)
            signature.Colors.Add(color);
        else if (structs.TryGetValue(Declaration.Match(declaration).Groups["type"].Value, out var members))
            foreach (string member in members)
                ReadColors(member, metal, structs, signature);
    }

    private static void ReadInputs(string declaration, bool metal, Dictionary<string, string[]> structs,
        FragmentCarrierSignature signature, FragmentInterpolation? inherited)
    {
        var parsed = Declaration.Match(declaration);
        var type = parsed.Groups["type"].Value;
        var interpolation = inherited ?? ReadInterpolation(declaration, parsed, metal);
        if ((metal ? MetalIndex(MetalInput, declaration) : Index(HlslInput.Match(declaration))) is { } location)
        {
            // Integer user varyings are flat even when Slang leaves the target text unqualified.
            var fallback = IntegralInput.IsMatch(type) ? FragmentInterpolation.Flat : FragmentInterpolation.Default;
            signature.Inputs.Add(location, interpolation ?? fallback);
        }
        else if (structs.TryGetValue(type, out var members))
            foreach (string member in members)
                ReadInputs(member, metal, structs, signature, interpolation);
    }

    private static FragmentInterpolation? ReadInterpolation(string declaration, Match parsed, bool metal)
    {
        var qualifiers = metal
            ? MetalAttributes.Matches(declaration).SelectMany(attribute => attribute.Groups["attribute"].Value.Split(','))
                .Select(qualifier => qualifier.Trim())
            : parsed.Groups["modifier"].Captures.Select(modifier => modifier.Value);
        FragmentInterpolation? mode = null;
        foreach (string qualifier in qualifiers)
        {
            FragmentInterpolation? parsedMode = qualifier switch
            {
                "center_perspective" or "linear" => FragmentInterpolation.Default,
                "flat" or "nointerpolation" => FragmentInterpolation.Flat,
                "center_no_perspective" or "noperspective" => FragmentInterpolation.NoPerspective,
                "centroid_perspective" or "centroid" => FragmentInterpolation.Centroid,
                "sample_perspective" or "sample" => FragmentInterpolation.Sample,
                "centroid_no_perspective" => FragmentInterpolation.Centroid | FragmentInterpolation.NoPerspective,
                "sample_no_perspective" => FragmentInterpolation.Sample | FragmentInterpolation.NoPerspective,
                _ => null,
            };
            if (parsedMode is { } flag)
                mode = mode.GetValueOrDefault() | flag;
        }
        return mode;
    }

    private static uint? MetalIndex(Regex attributePattern, string declaration)
    {
        foreach (Match attribute in MetalAttributes.Matches(declaration))
            if (Index(attributePattern.Match(attribute.Groups["attribute"].Value)) is { } index)
                return index;
        return null;
    }

    private static uint? Index(Match match)
    {
        if (!match.Success)
            return null;
        var digits = match.Groups["index"].ValueSpan;
        return digits.IsEmpty ? 0u : uint.Parse(digits, NumberStyles.None, CultureInfo.InvariantCulture);
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace KhaozEngine.ShaderBuild;

internal static class TextShaderSignature
{
    private const string Attribute = @"\[\[(?<attribute>[^\]]+)\]\]";
    private const string TypeName = @"(?:metal::)?(?<type>\w+)";
    private const string DeclarationStart = @"(?m)(?:^[ \t]*|(?<=[;}])[ \t]*)";
    private static readonly Regex NonCode = new(
        """ /\*[\s\S]*?\*/ | //(?:\\\r?\n|[^\r\n])* | "(?:\\[\s\S]|[^"\\])*" | '(?:\\[\s\S]|[^'\\])*' """,
        RegexOptions.IgnorePatternWhitespace);
    private static readonly Regex Declaration = new(
        @"^\s*(?:(?:(?<modifier>inout|in|out|uniform|linear|nointerpolation|noperspective|centroid|sample|precise|const)|"
        + Attribute + @")\s+)*" + TypeName);
    private static readonly Regex Definition = new(@"\G(?:\s*(?::\s*\w+|" + Attribute + @"))*\s*\{");
    private static readonly Regex ArrayElement = new(@"\G\s*<\s*" + TypeName);
    private static readonly Regex MetalAttributeGroup = new(Attribute);
    private static readonly Regex MetalColor = new(@"^color\s*\(\s*(?<index>[0-9]+)\s*\)\z");
    private static readonly Regex MetalInput = new(@"^user\s*\(\s*(?i:TEXCOORD)_?(?<index>[0-9]*)\s*\)\z");
    private static readonly Regex HlslColor = new(@":\s*SV_Target(?<index>[0-9]*)\b", RegexOptions.IgnoreCase);
    private static readonly Regex HlslInput = new(@":\s*TEXCOORD(?<index>[0-9]*)\b", RegexOptions.IgnoreCase);
    private static readonly Regex HlslSemantic = new(@"(?<!:):\s*(?<semantic>[A-Za-z_]\w*)\s*\z");
    private static readonly Regex MetalVertexAttribute = new(@"^(?:attribute|color|user)\s*\(");
    private static readonly Regex VertexDeclarator = new(@"(?<name>[A-Za-z_]\w*)(?<array>\s*\[[^\]]+\])*\s*(?=\[\[|(?<!:):\s*\w+\s*\z)");
    private static readonly Regex FloatAttribute = new(@"^float[1-4]?\z");
    private static readonly Regex SlangNameSuffix = new(@"_[0-9]+\z");
    private static readonly Regex HlslValueType = new(
        @"^(?:(?:bool|dword|u?int|float|half|double|min10float|min16float|min12int|min16int|min16uint)(?:[1-4](?:x[1-4])?)?|vector|matrix)\z");
    private static readonly Regex IntegralInput = new(@"^(?:bool|u?char|u?short|u?int|u?long|min(?:12|16)int|min16uint)[1-4]?\z");

    internal static FragmentCarrierSignature ReadFragment(string entryPoint, string source, bool metal)
    {
        source = RemoveNonCode(source);

        var (result, parameters) = ReadEntry(source, entryPoint, metal, "fragment");
        var signature = new FragmentCarrierSignature();
        ReadColors(result, metal, source, signature);
        foreach (string parameter in parameters)
        {
            var modifiers = Declaration.Match(parameter).Groups["modifier"].Captures.Select(capture => capture.Value);
            if (!metal && modifiers.Any(modifier => modifier is "out" or "inout"))
                ReadColors(parameter, metal, source, signature);
            if (!modifiers.Contains("out") && (!metal || MetalAttributes(parameter).Contains("stage_in")
                || MetalIndex(MetalInput, parameter) is not null))
                ReadInputs(parameter, metal, source, signature, inherited: null);
        }
        return signature;
    }

    internal static string? FirstUnsupportedVertexInput(string entryPoint, string source, bool metal)
    {
        source = RemoveNonCode(source);
        var entry = ReadEntry(source, entryPoint, metal, "vertex");
        foreach (string parameter in entry.Parameters)
            if (UnsupportedVertexInput(parameter, metal, source) is { } input)
                return input;
        return null;
    }

    private static string? UnsupportedVertexInput(string declaration, bool metal, string source)
    {
        var match = Declaration.Match(declaration);
        var type = match.Groups["type"].Value;
        var modifiers = match.Groups["modifier"].Captures.Select(capture => capture.Value);
        if (modifiers.Any(modifier => modifier is "out" or "uniform"))
            return null;

        var semantic = HlslSemantic.Match(declaration);
        bool attribute = metal
            ? MetalAttributes(declaration).Any(attribute => MetalVertexAttribute.IsMatch(attribute))
            : semantic.Success && semantic.Groups["semantic"].Value.ToUpperInvariant() is not ("SV_VERTEXID" or "SV_INSTANCEID");
        if (attribute)
        {
            var name = VertexDeclarator.Match(declaration, match.Length);
            if (!name.Success)
                throw new FormatException("A vertex attribute has no emitted declarator.");
            return FloatAttribute.IsMatch(type) && !name.Groups["array"].Success
                ? null : SlangNameSuffix.Replace(name.Groups["name"].Value, "");
        }

        foreach (string member in StructMembers(source, type))
            if (UnsupportedVertexInput(member, metal, source) is { } input)
                return input;
        return null;
    }

    private static string RemoveNonCode(string source) =>
        NonCode.Replace(source, match => string.Create(match.Length, match.Value, (destination, text) =>
        {
            for (int index = 0; index < text.Length; index++)
                destination[index] = text[index] is '\n' or '\r' ? text[index] : ' ';
        }));

    private static EntryDefinition ReadEntry(string source, string entryPoint, bool metal, string stage)
    {
        var head = DeclarationStart + "(?:" + Attribute + @"\s*|\[[^\]\r\n]+\]\s*|(?:precise|const|inline|static|export)\s+)*"
            + TypeName + @"(?:[ \t]*<[^;\r\n{}]+>)?\s+" + Regex.Escape(entryPoint) + @"\s*\(";
        var definitions = new List<EntryDefinition>();
        foreach (var entry in GlobalMatches(source, head))
        {
            if (metal && !MetalAttributes(entry.Value).Contains(stage))
                continue;
            var (parameters, parameterEnd) = ReadCommaList(source, entry.Index + entry.Length, ')');
            var body = Definition.Match(source, parameterEnd);
            if (body.Success)
                definitions.Add(new EntryDefinition(entry.Groups["type"].Value + source[parameterEnd..(body.Index + body.Length - 1)], parameters));
        }
        if (!metal && definitions.Count > 1)
            definitions.RemoveAll(definition => !CouldBeHlslEntry(source, definition));
        if (definitions.Count == 0)
            throw new FormatException($"No {stage} entry definition could be identified.");
        if (definitions.Count > 1)
            throw new ShaderBuildException(stage == "fragment" ? ShaderBuildFailure.AmbiguousFragmentEntryPoint : ShaderBuildFailure.ManifestInvalid,
                $"Multiple {(metal ? "Metal" : "HLSL")} definitions could be the {stage} entry point '{entryPoint}'.")
            { EntryPoint = entryPoint };
        return definitions[0];
    }

    private static bool CouldBeHlslEntry(string source, EntryDefinition definition)
    {
        // SM5 HLSL has no stage marker. Ordinary scalar and vector shader I/O requires semantics.
        var visiting = new HashSet<string>(StringComparer.Ordinal);
        return CouldCarryHlslIo(source, definition.Result, visiting)
            && definition.Parameters.All(parameter => CouldCarryHlslIo(source, parameter, visiting));
    }

    private static bool CouldCarryHlslIo(string source, string declaration, HashSet<string> visiting)
    {
        var parsed = Declaration.Match(declaration);
        if (HlslSemantic.IsMatch(declaration) || parsed.Groups["modifier"].Captures.Any(modifier => modifier.Value == "uniform"))
            return true;
        var type = parsed.Groups["type"].Value;
        if (HlslValueType.IsMatch(type))
            return false;
        if (!visiting.Add(type))
            return true;
        var possible = StructMembers(source, type).All(member => CouldCarryHlslIo(source, member, visiting));
        visiting.Remove(type);
        return possible;
    }

    private static IEnumerable<Match> GlobalMatches(string source, string pattern)
    {
        int scope = 0;
        int cursor = 0;
        foreach (Match match in Regex.Matches(source, pattern))
        {
            for (; cursor < match.Index; cursor++)
            {
                if (source[cursor] == '{')
                    scope++;
                else if (source[cursor] == '}')
                    scope--;
            }
            if (scope == 0)
                yield return match;
        }
    }

    private static (List<string> Items, int End) ReadCommaList(string source, int start, char? terminator = null)
    {
        var items = new List<string>();
        int nesting = 0;
        for (int cursor = start; cursor < source.Length; cursor++)
        {
            char character = source[cursor];
            if (nesting == 0 && character == terminator)
            {
                if (cursor > start)
                    items.Add(source[start..cursor]);
                return (items, cursor + 1);
            }
            switch (character)
            {
                case '(' or '<' or '[':
                    nesting++;
                    break;
                case ')' or '>' or ']':
                    nesting--;
                    break;
                case ',' when nesting == 0:
                    items.Add(source[start..cursor]);
                    start = cursor + 1;
                    break;
            }
        }
        if (terminator is not null)
            throw new FormatException("The entry parameter list is unterminated.");
        if (start < source.Length)
            items.Add(source[start..]);
        return (items, source.Length);
    }

    private static IEnumerable<string> StructMembers(string source, string type)
    {
        if (type.Length == 0)
            return [];
        var pattern = DeclarationStart + @"struct\s+" + Regex.Escape(type) + @"\s*\{(?<body>[^{}]*)\}\s*;";
        var definitions = GlobalMatches(source, pattern).Take(2).ToArray();
        if (definitions.Length > 1)
            throw new FormatException($"The interface struct '{type}' has multiple definitions.");
        return definitions.FirstOrDefault()?.Groups["body"].Value.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) ?? [];
    }

    private static void ReadColors(string declaration, bool metal, string source, FragmentCarrierSignature signature)
    {
        if ((metal ? MetalIndex(MetalColor, declaration) : Index(HlslColor.Match(declaration))) is { } color)
            signature.Colors.Add(color);
        else
            foreach (string member in StructMembers(source, Declaration.Match(declaration).Groups["type"].Value))
                ReadColors(member, metal, source, signature);
    }

    private static void ReadInputs(string declaration, bool metal, string source,
        FragmentCarrierSignature signature, FragmentInterpolation? inherited)
    {
        var parsed = Declaration.Match(declaration);
        var type = InputElementType(declaration, parsed.Groups["type"], metal);
        var interpolation = inherited ?? ReadInterpolation(declaration, parsed, metal);
        if ((metal ? MetalIndex(MetalInput, declaration) : Index(HlslInput.Match(declaration))) is { } location)
        {
            // Integer user varyings are flat even when Slang leaves the target text unqualified.
            var fallback = IntegralInput.IsMatch(type) ? FragmentInterpolation.Flat : FragmentInterpolation.Default;
            signature.Inputs.Add(location, interpolation ?? fallback);
        }
        else
            foreach (string member in StructMembers(source, type))
                ReadInputs(member, metal, source, signature, interpolation);
    }

    private static string InputElementType(string declaration, Group type, bool metal)
    {
        // HLSL appends array extents to the declarator. Metal wraps the type in array<T, N>.
        while (metal && type.Value == "array")
        {
            var element = ArrayElement.Match(declaration, type.Index + type.Length);
            if (!element.Success)
                break;
            type = element.Groups["type"];
        }
        return type.Value;
    }

    private static FragmentInterpolation? ReadInterpolation(string declaration, Match parsed, bool metal)
    {
        var qualifiers = metal ? MetalAttributes(declaration) : parsed.Groups["modifier"].Captures.Select(modifier => modifier.Value);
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

    private static IEnumerable<string> MetalAttributes(string declaration)
    {
        foreach (Match group in MetalAttributeGroup.Matches(declaration))
            foreach (string attribute in ReadCommaList(group.Groups["attribute"].Value, 0).Items)
                yield return attribute.Trim();
    }

    private static uint? MetalIndex(Regex attributePattern, string declaration)
    {
        foreach (string attribute in MetalAttributes(declaration))
            if (Index(attributePattern.Match(attribute)) is { } index)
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

    private sealed record EntryDefinition(string Result, List<string> Parameters);
}

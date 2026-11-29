using System;
using System.Linq;
using System.Text.Json;

namespace KhaozEngine.ShaderBuild;

internal static class FragmentTargetReflection
{
    internal static void RequireSameResources(string entryPoint, SlangTarget target, string vertex, string fragment)
    {
        using var vertexReflection = JsonDocument.Parse(vertex);
        using var fragmentReflection = JsonDocument.Parse(fragment);
        var difference = FirstDifference(
            vertexReflection.RootElement.GetProperty("parameters").EnumerateArray().ToArray(),
            fragmentReflection.RootElement.GetProperty("parameters").EnumerateArray().ToArray());
        if (difference is not null)
            throw new ShaderBuildException(ShaderBuildFailure.ManifestInvalid,
                $"Fragment entry point '{entryPoint}' and its vertex stage disagree on the layout of '{difference}' for {target}.")
            { EntryPoint = entryPoint, Parameter = difference };
    }

    internal static void RequireSameVaryings(string entryPoint, string spirv, string metal, string hlsl)
    {
        using var spirvReflection = JsonDocument.Parse(spirv);
        using var metalReflection = JsonDocument.Parse(metal);
        using var hlslReflection = JsonDocument.Parse(hlsl);
        var reference = FindEntry(spirvReflection, entryPoint);
        RequireSameVaryings(entryPoint, SlangTarget.Metal, reference, FindEntry(metalReflection, entryPoint));
        RequireSameVaryings(entryPoint, SlangTarget.Hlsl, reference, FindEntry(hlslReflection, entryPoint));
    }

    private static JsonElement FindEntry(JsonDocument reflection, string entryPoint)
        => reflection.RootElement.GetProperty("entryPoints").EnumerateArray()
            .Single(entry => entry.GetProperty("name").ValueEquals(entryPoint) && entry.GetProperty("stage").ValueEquals("fragment"));

    private static void RequireSameVaryings(string entryPoint, SlangTarget target, JsonElement reference, JsonElement actual)
    {
        var difference = FirstDifference(ArrayProperty(reference, "parameters"), ArrayProperty(actual, "parameters"))
            ?? FirstDifference(Property(reference, "result"), Property(actual, "result"));
        if (difference is not null)
            throw new ShaderBuildException(ShaderBuildFailure.ManifestInvalid,
                $"Fragment entry point '{entryPoint}' varying '{difference}' has different signatures for SPIR-V and {target}.")
            { EntryPoint = entryPoint, Varying = difference };
    }

    private static string? FirstDifference(JsonElement[] reference, JsonElement[] actual)
    {
        for (var i = 0; i < Math.Min(reference.Length, actual.Length); i++)
            if (FirstDifference(reference[i], actual[i]) is { } difference)
                return difference;
        return reference.Length > actual.Length ? Name(reference[actual.Length])
            : actual.Length > reference.Length ? Name(actual[reference.Length])
            : null;
    }

    private static string? FirstDifference(JsonElement reference, JsonElement actual)
    {
        if (reference.ValueKind == JsonValueKind.Undefined)
            return actual.ValueKind == JsonValueKind.Undefined ? null : Name(actual);
        if (actual.ValueKind == JsonValueKind.Undefined)
            return Name(reference);
        if (JsonElement.DeepEquals(reference, actual))
            return null;

        // Slang stores the relative locations, types and semantics of a varying struct in its fields.
        var field = FirstDifference(ArrayProperty(reference.GetProperty("type"), "fields"), ArrayProperty(actual.GetProperty("type"), "fields"));
        return field ?? Name(actual);
    }

    private static string Name(JsonElement element)
        => element.TryGetProperty("name", out var name) ? name.GetString()! : "return value";

    private static JsonElement Property(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) ? value : default;

    private static JsonElement[] ArrayProperty(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) ? value.EnumerateArray().ToArray() : [];
}

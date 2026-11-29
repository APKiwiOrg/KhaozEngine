using System;
using System.Text.Json;

namespace KhaozEngine.ShaderBuild;

internal static class ComputeWorkgroupReflection
{
    internal static (uint X, uint Y, uint Z) Read(string entryPoint, string reflection)
    {
        try
        {
            using var document = JsonDocument.Parse(reflection);
            JsonElement? match = null;
            foreach (var entry in RequiredUniqueProperty(document.RootElement, "entryPoints").EnumerateArray())
            {
                var name = RequiredUniqueProperty(entry, "name");
                var stage = RequiredUniqueProperty(entry, "stage");
                if (!name.ValueEquals(entryPoint) || !stage.ValueEquals("compute"))
                    continue;
                if (match.HasValue)
                    throw new FormatException("The compute entry appears more than once.");
                match = entry;
            }
            if (match is not { } compute)
                throw new FormatException("The compute entry is missing.");
            var size = RequiredUniqueProperty(compute, "threadGroupSize");
            if (size.GetArrayLength() != 3)
                throw new FormatException("'threadGroupSize' must list three dimensions.");
            return (Dimension(size[0]), Dimension(size[1]), Dimension(size[2]));
        }
        catch (Exception problem) when (problem is JsonException or FormatException or InvalidOperationException)
        {
            throw new ShaderBuildException(ShaderBuildFailure.ManifestInvalid,
                $"Invalid workgroup reflection for '{entryPoint}': {problem.Message}", innerException: problem)
            { EntryPoint = entryPoint };
        }
    }

    private static JsonElement RequiredUniqueProperty(JsonElement element, string name)
    {
        JsonElement? value = null;
        foreach (var property in element.EnumerateObject())
        {
            if (!property.NameEquals(name))
                continue;
            if (value.HasValue)
                throw new FormatException($"'{name}' appears more than once.");
            value = property.Value;
        }
        return value ?? throw new FormatException($"'{name}' is missing.");
    }

    internal static (uint X, uint Y, uint Z) RequireAgreement(string entryPoint, string spirv, string metal, string hlsl)
    {
        var size = Read(entryPoint, spirv);
        var metalSize = Read(entryPoint, metal);
        var hlslSize = Read(entryPoint, hlsl);
        if (size != metalSize || size != hlslSize)
            throw new ShaderBuildException(ShaderBuildFailure.ManifestInvalid,
                $"Workgroup reflection for '{entryPoint}' disagrees: SPIR-V {size}, Metal {metalSize}, HLSL {hlslSize}.")
            { EntryPoint = entryPoint };
        return size;
    }

    private static uint Dimension(JsonElement value)
        => value.ValueKind == JsonValueKind.Number && value.TryGetUInt32(out var dimension) && dimension > 0
            ? dimension
            : throw new FormatException("Each workgroup dimension must be a positive 32-bit unsigned integer.");
}

using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace KhaozEngine.ShaderBuild;

internal static class SlangResourcePlacement
{
    internal static void RequireBindable(string programId, string? entryPoint, params JsonElement[] targets)
    {
        Placement? unsupported = null;
        foreach (var (parameter, entry) in targets.SelectMany(target => Parameters(target, entryPoint)))
        {
            var name = Name(parameter);
            if (string.IsNullOrWhiteSpace(name) || !parameter.TryGetProperty("type", out var type))
                continue;

            bool descriptorArray = type.TryGetProperty("kind", out var kind) && kind.ValueEquals("array");
            bool hasResourceType = false;
            foreach (var resource in Resources(type, name, nested: false))
            {
                hasResourceType = true;
                if (resource.Structured)
                    throw new ShaderBuildException(ShaderBuildFailure.StructuredStorageUnsupported,
                        $"Shader program '{programId}' parameter '{resource.Path}' uses structured storage. Direct3D 11 binds raw storage views, so declare a ByteAddressBuffer or RWByteAddressBuffer.")
                    { ProgramId = programId, Parameter = resource.Path, EntryPoint = entry };
                if (entry is not null || (resource.Nested && !descriptorArray))
                    unsupported ??= new Placement(name, resource.Path, entry);
            }

            if (entry is not null && !hasResourceType && HasResourceBinding(parameter))
                unsupported ??= new Placement(name, name, entry);
        }

        if (unsupported is { EntryPoint: { } entryPointName } entryPlacement)
            throw new ShaderBuildException(ShaderBuildFailure.ResourcePlacementUnsupported,
                $"Shader program '{programId}' entry point '{entryPointName}' places resource '{entryPlacement.Path}' in a parameter. Declare it as a global shader resource.")
            { ProgramId = programId, Parameter = entryPlacement.Path, EntryPoint = entryPointName };
        if (unsupported is { } nestedPlacement)
            throw new ShaderBuildException(ShaderBuildFailure.ManifestInvalid,
                $"Shader program '{programId}' parameter '{nestedPlacement.Root}' contains resource '{nestedPlacement.Path}'. The bundle binding table requires a separate global parameter for each resource.")
            { ProgramId = programId, Parameter = nestedPlacement.Root };
    }

    private static IEnumerable<(JsonElement Parameter, string? EntryPoint)> Parameters(JsonElement target, string? selected)
    {
        foreach (var parameter in Members(target, "parameters"))
            yield return (parameter, null);
        foreach (var entry in Members(target, "entryPoints"))
        {
            var name = Name(entry);
            if (name is null || (selected is not null && name != selected))
                continue;
            foreach (var parameter in Members(entry, "parameters"))
                yield return (parameter, name);
            if (entry.TryGetProperty("scope", out var scope))
                foreach (var parameter in Members(scope, "parameters"))
                    yield return (parameter, name);
        }
    }

    private static IEnumerable<Resource> Resources(JsonElement type, string path, bool nested)
    {
        var kind = type.TryGetProperty("kind", out var reflectedKind) ? reflectedKind.GetString() : null;
        if (kind is "resource" or "samplerState" or "constantBuffer" or "parameterBlock" or "textureBuffer" or "shaderStorageBuffer")
        {
            bool structured = kind == "resource" && type.TryGetProperty("baseShape", out var shape) && shape.ValueEquals("structuredBuffer");
            yield return new Resource(path, nested, structured);
        }

        foreach (var field in Members(type, "fields"))
            if (Name(field) is { Length: > 0 } member && field.TryGetProperty("type", out var fieldType))
                foreach (var resource in Resources(fieldType, $"{path}.{member}", nested: true))
                    yield return resource;

        if (kind is ("array" or "constantBuffer" or "parameterBlock" or "textureBuffer" or "shaderStorageBuffer")
            && type.TryGetProperty("elementType", out var elementType))
            foreach (var resource in Resources(elementType, path, nested: true))
                yield return resource;
    }

    private static bool HasResourceBinding(JsonElement parameter)
        => (parameter.TryGetProperty("binding", out var binding) && IsResourceBinding(binding))
            || Members(parameter, "bindings").Any(IsResourceBinding);

    private static bool IsResourceBinding(JsonElement binding)
        => binding.GetProperty("kind").GetString() is not (null or "none" or "varyingInput" or "varyingOutput");

    private static string? Name(JsonElement node) => node.TryGetProperty("name", out var name) ? name.GetString() : null;

    private static IEnumerable<JsonElement> Members(JsonElement node, string member)
        => node.TryGetProperty(member, out var array) ? array.EnumerateArray() : [];

    private readonly record struct Resource(string Path, bool Nested, bool Structured);

    private readonly record struct Placement(string Root, string Path, string? EntryPoint);
}

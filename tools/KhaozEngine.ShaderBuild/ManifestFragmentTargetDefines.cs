using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Text.Json;

namespace KhaozEngine.ShaderBuild;

internal static class ManifestFragmentTargetDefines
{
    private const string Property = "fragmentTargetDefines";

    internal static IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Read(
        JsonElement variant, ManifestProgramStages stages, IReadOnlyDictionary<string, string> shared, string path, string id)
    {
        JsonElement? map = null;
        foreach (var property in variant.EnumerateObject())
        {
            if (!property.NameEquals(Property))
                continue;
            if (stages is ManifestComputeStage)
                throw Invalid($"'{Property}' is only supported for graphics variants", Property);
            if (map.HasValue)
                throw Invalid($"'{Property}' appears twice", Property);
            if (property.Value.ValueKind != JsonValueKind.Object)
                throw Invalid($"'{Property}' must be a JSON object", Property);
            map = property.Value;
        }
        if (map is null)
            return ReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>.Empty;

        var targets = new SortedDictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);
        foreach (var target in map.Value.EnumerateObject())
        {
            if (target.Name is not ("spirv" or "metal" or "hlsl"))
                throw Invalid($"unknown fragment target '{target.Name}'", target.Name);
            if (targets.ContainsKey(target.Name))
                throw Invalid($"fragment target '{target.Name}' appears twice", target.Name);
            if (target.Value.ValueKind != JsonValueKind.Object)
                throw Invalid($"fragment target '{target.Name}' must contain a JSON object of defines", target.Name);

            var defines = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var define in target.Value.EnumerateObject())
            {
                if (!ShaderManifest.IsIdentifier(define.Name))
                    throw Invalid($"define '{define.Name}' for '{target.Name}' must be an identifier", define.Name);
                if (define.Value.ValueKind != JsonValueKind.String)
                    throw Invalid($"define '{define.Name}' for '{target.Name}' must have a string value", define.Name);
                if (shared.ContainsKey(define.Name))
                    throw Invalid($"define '{define.Name}' for '{target.Name}' also appears in the shared defines", define.Name);
                if (!defines.TryAdd(define.Name, define.Value.GetString()!))
                    throw Invalid($"define '{define.Name}' for '{target.Name}' appears twice", define.Name);
            }
            targets.Add(target.Name, new ReadOnlyDictionary<string, string>(defines));
        }
        return new ReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>(targets);

        ShaderBuildException Invalid(string reason, string key) => ShaderManifest.InvalidManifest(path, reason, id, key);
    }
}

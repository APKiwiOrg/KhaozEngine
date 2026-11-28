using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace KhaozEngine.ShaderBuild;

/// <summary>Refuses programs whose bundled HLSL Direct3D 11 would link or bind differently from Vulkan and Metal.</summary>
public static class D3D11LinkageRules
{
    private const string PositionSemantic = "SV_POSITION";

    /// <summary>Every user varying carries TEXCOORD at its location, and the vertex output declares SV_Position last.</summary>
    public static void RequireVaryings(string entryPoint, string stage, string spirvReflectionJson)
    {
        using var reflection = JsonDocument.Parse(spirvReflectionJson);
        var point = reflection.RootElement.GetProperty("entryPoints").EnumerateArray()
            .Single(e => e.GetProperty("name").GetString() == entryPoint);
        var leaves = new List<Leaf>();
        if (point.TryGetProperty("parameters", out var parameters))
            foreach (var parameter in parameters.EnumerateArray())
                Collect(parameter, 0, null, leaves);
        if (point.TryGetProperty("result", out var result))
            Collect(result, 0, null, leaves);

        var vertex = stage == "vertex";
        foreach (var leaf in leaves.Where(l => l.IsUserVarying && (vertex || !l.IsOutput)))
            if (leaf.Semantic != "TEXCOORD" || leaf.SemanticIndex != leaf.Location)
                throw Refusal(entryPoint, leaf.Name, leaf.Semantic is null
                    ? $"has no semantic, so Direct3D 11 cannot match it to location {leaf.Location}. Declare it TEXCOORD{leaf.Location}"
                    : $"has semantic {leaf.Semantic}{leaf.SemanticIndex} at location {leaf.Location}. Declare it TEXCOORD{leaf.Location}");
        if (!vertex)
            return;
        var outputs = leaves.Where(l => l.IsOutput).ToList();
        var position = outputs.FindIndex(l => l.Semantic == PositionSemantic);
        var late = position < 0 ? null : outputs.Skip(position + 1).FirstOrDefault(l => l.IsUserVarying);
        if (late is not null)
            throw Refusal(entryPoint, late.Name,
                "follows SV_Position in the vertex output. Direct3D 11 links the stages by register, so declare the position last");
    }

    /// <summary>Within each register file a binding's register is its rank in set then binding order.</summary>
    public static void RequireRegisters(IReadOnlyList<BundleBinding> bindingsBySetThenBinding)
    {
        var next = new Dictionary<BundleResourceKind, int>();
        foreach (var binding in bindingsBySetThenBinding)
        {
            var expected = next.GetValueOrDefault(binding.Kind);
            if (binding.HlslRegister != expected)
            {
                var file = binding.Kind switch
                {
                    BundleResourceKind.UniformBuffer => 'b',
                    BundleResourceKind.TextureReadOnly => 't',
                    _ => 's',
                };
                throw new ShaderBuildException(
                    ShaderBuildFailure.ManifestInvalid,
                    $"Shader parameter '{binding.Name}' takes HLSL register {file}{binding.HlslRegister} where the Direct3D 11 layout rule gives {file}{expected}. "
                    + "Within each register file (b, t, s), declare the parameters in set then binding order.")
                { Parameter = binding.Name };
            }
            next[binding.Kind] = expected + 1;
        }
    }

    // Slang reports a struct field's location relative to its parent, so the location sums down the path.
    private static void Collect(JsonElement node, int parentLocation, bool? parentIsOutput, List<Leaf> into)
    {
        var location = parentLocation;
        var isOutput = parentIsOutput;
        var ownVarying = false;
        if (node.TryGetProperty("binding", out var binding)
            && binding.GetProperty("kind").GetString() is "varyingInput" or "varyingOutput")
        {
            ownVarying = true;
            isOutput = binding.GetProperty("kind").GetString() == "varyingOutput";
            location += binding.GetProperty("index").GetInt32();
        }
        var type = node.GetProperty("type");
        if (type.TryGetProperty("kind", out var kind) && kind.GetString() == "struct")
        {
            foreach (var field in type.GetProperty("fields").EnumerateArray())
                Collect(field, location, isOutput, into);
            return;
        }
        if (isOutput is null)
            return;
        var semantic = node.TryGetProperty("semanticName", out var name) ? name.GetString()!.ToUpperInvariant() : null;
        var semanticIndex = node.TryGetProperty("semanticIndex", out var index) ? index.GetInt32() : 0;
        var systemValue = semantic is not null && semantic.StartsWith("SV_", StringComparison.Ordinal);
        var leafName = node.TryGetProperty("name", out var named) ? named.GetString()! : "return value";
        into.Add(new Leaf(leafName, location, semantic, semanticIndex, isOutput.Value, ownVarying && !systemValue));
    }

    private static ShaderBuildException Refusal(string entryPoint, string varying, string reason)
        => new(ShaderBuildFailure.ManifestInvalid, $"Entry point '{entryPoint}' varying '{varying}' {reason}.")
        {
            EntryPoint = entryPoint,
            Varying = varying,
        };

    private sealed record Leaf(string Name, int Location, string? Semantic, int SemanticIndex, bool IsOutput, bool IsUserVarying);
}

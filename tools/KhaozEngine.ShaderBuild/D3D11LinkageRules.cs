using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace KhaozEngine.ShaderBuild;

/// <summary>Refuses programs whose bundled HLSL Direct3D 11 would link or bind differently from Vulkan and Metal.</summary>
public static class D3D11LinkageRules
{
    private const string PositionSemantic = "SV_POSITION";

    /// <summary>Refuses an entry point whose user varyings Direct3D 11 would match or link differently from Vulkan and Metal.</summary>
    public static void RequireVaryings(string entryPoint, string stage, string spirvReflectionJson)
        => RequireVaryings(entryPoint, stage, spirvReflectionJson, programId: null, variant: "");

    internal static void RequireVaryings(
        string entryPoint, string stage, string spirvReflectionJson, string? programId, string variant)
    {
        using var reflection = JsonDocument.Parse(spirvReflectionJson);
        var point = reflection.RootElement.GetProperty("entryPoints").EnumerateArray()
            .Single(e => e.GetProperty("name").GetString() == entryPoint);
        var vertex = stage == "vertex";
        var leaves = new List<Leaf>();
        if (point.TryGetProperty("parameters", out var parameters))
            foreach (var parameter in parameters.EnumerateArray())
                Collect(parameter, 0, null, fromResult: false, vertex, topLevel: true, leaves);
        if (point.TryGetProperty("result", out var result))
            Collect(result, 0, true, fromResult: true, vertex, topLevel: true, leaves);

        var inputs = leaves.Where(l => !l.IsOutput).ToList();
        var outputs = leaves.Where(l => l.IsOutput).ToList();
        if (vertex && programId is not null)
            foreach (var input in inputs.Where(l => l.IsUserVarying))
                RequireVertexInputFormat(programId, variant, entryPoint, input);
        foreach (var leaf in (vertex ? inputs.Concat(outputs) : inputs).Where(l => l.IsUserVarying))
            if (leaf.Semantic != "TEXCOORD" || leaf.SemanticIndex != leaf.Location)
                throw Refusal(entryPoint, leaf.Name, leaf.Semantic is null
                    ? $"has no semantic, so Direct3D 11 cannot match it to location {leaf.Location}. Declare it TEXCOORD{leaf.Location}"
                    : $"has semantic {leaf.Semantic}{leaf.SemanticIndex} at location {leaf.Location}. Declare it TEXCOORD{leaf.Location}");
        if (vertex)
        {
            RequireOutputsInReturnValue(entryPoint, outputs);
            RequireLinkOrder(entryPoint, outputs, "vertex output");
        }
        else
            RequireLinkOrder(entryPoint, inputs, "fragment input");
    }

    private static void RequireVertexInputFormat(string programId, string variant, string entryPoint, Leaf input)
    {
        var type = input.Type;
        var kind = type.GetProperty("kind").GetString();
        if (kind == "vector" && type.GetProperty("elementCount").GetInt32() is >= 1 and <= 4)
            type = type.GetProperty("elementType");
        if (type.GetProperty("kind").ValueEquals("scalar") && type.GetProperty("scalarType").ValueEquals("float32"))
            return;

        throw new ShaderBuildException(ShaderBuildFailure.VertexInputFormatUnsupported,
            $"Entry point '{entryPoint}' input '{input.Name}' must be a 32-bit float scalar or a vector of up to four 32-bit floats.")
        { ProgramId = programId, Variant = variant, EntryPoint = entryPoint, Varying = input.Name };
    }

    // FXC's register order for vertex outputs split between out parameters and the return value is unverified.
    private static void RequireOutputsInReturnValue(string entryPoint, List<Leaf> outputs)
    {
        if (!outputs.Any(l => l.IsUserVarying))
            return;
        var position = outputs.FirstOrDefault(l => l.Semantic == PositionSemantic && !l.FromResult);
        if (position is not null)
            throw Refusal(entryPoint, position.Name,
                "is an out parameter beside user varying outputs. Return the position as the last field of the vertex output struct");
        var split = outputs.Any(l => l.FromResult) ? outputs.FirstOrDefault(l => !l.FromResult) : null;
        if (split is not null)
            throw Refusal(entryPoint, split.Name,
                "is an out parameter while other vertex outputs are in the return value. Declare every vertex output in the return value");
    }

    // FXC assigns each stage's registers in declaration order, and Direct3D 11 links the stages by register.
    private static void RequireLinkOrder(string entryPoint, List<Leaf> declared, string role)
    {
        var position = declared.FindIndex(l => l.Semantic == PositionSemantic);
        var late = position < 0 ? null : declared.Skip(position + 1).FirstOrDefault(l => l.IsUserVarying);
        if (late is not null)
            throw Refusal(entryPoint, late.Name, $"follows SV_Position in the {role}. Declare the position last");
        var previous = -1;
        foreach (var leaf in declared.Where(l => l.IsUserVarying))
        {
            if (leaf.Location <= previous)
                throw Refusal(entryPoint, leaf.Name,
                    $"at location {leaf.Location} follows location {previous} in the {role}. Declare the varyings in location order");
            previous = leaf.Location;
        }
    }

    /// <summary>Within each register file a binding's register is its rank in set then binding order.</summary>
    public static void RequireRegisters(IReadOnlyList<BundleBinding> bindingsBySetThenBinding)
    {
        var next = new Dictionary<char, int>();
        foreach (var binding in bindingsBySetThenBinding)
        {
            var file = RegisterFileFor(binding.Kind).Letter;
            var expected = next.GetValueOrDefault(file);
            if (binding.HlslRegister != expected)
            {
                throw new ShaderBuildException(
                    ShaderBuildFailure.ManifestInvalid,
                    $"Shader parameter '{binding.Name}' takes HLSL register {file}{binding.HlslRegister} where the Direct3D 11 layout rule gives {file}{expected}. "
                    + "Within each register file (b, t, s, u), declare the parameters in set then binding order.")
                { Parameter = binding.Name };
            }
            next[file] = expected + 1;
        }
    }

    internal static void RequireGraphicsBindings(IReadOnlyList<BundleBinding> bindings)
    {
        foreach (var binding in bindings)
        {
            if (RegisterFileFor(binding.Kind).Letter != 'u') continue;
            throw new ShaderBuildException(ShaderBuildFailure.ManifestInvalid,
                $"Graphics shader parameter '{binding.Name}' requires a UAV, which the Direct3D 11 backend binds only for compute.")
            { Parameter = binding.Name };
        }
    }

    internal static (char Letter, string Category) RegisterFileFor(BundleResourceKind kind) => kind switch
    {
        BundleResourceKind.UniformBuffer => ('b', "constantBuffer"),
        BundleResourceKind.TextureReadOnly or BundleResourceKind.StructuredBufferReadOnly => ('t', "shaderResource"),
        BundleResourceKind.Sampler => ('s', "samplerState"),
        BundleResourceKind.TextureReadWrite or BundleResourceKind.StructuredBufferReadWrite => ('u', "unorderedAccess"),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "The resource kind has no HLSL register file."),
    };

    // Slang reports a struct field's location relative to its parent, so the location sums down the path. An
    // inout varying lists one binding per direction.
    private static void Collect(
        JsonElement node, int parentLocation, bool? parentIsOutput, bool fromResult, bool vertex, bool topLevel, List<Leaf> into)
    {
        var own = VaryingBindings(node).Where(b => parentIsOutput is null || b.IsOutput == parentIsOutput).ToList();
        if (own.Count == 0)
            Visit(node, parentLocation, parentIsOutput, ownVarying: false, fromResult, vertex, topLevel, into);
        foreach (var (isOutput, index) in own)
            Visit(node, parentLocation + index, isOutput, ownVarying: true, fromResult, vertex, topLevel, into);
    }

    private static void Visit(
        JsonElement node, int location, bool? isOutput, bool ownVarying, bool fromResult, bool vertex, bool topLevel, List<Leaf> into)
    {
        var type = node.GetProperty("type");
        if (type.TryGetProperty("kind", out var kind) && kind.GetString() == "struct")
        {
            foreach (var field in type.GetProperty("fields").EnumerateArray())
                Collect(field, location, isOutput, fromResult, vertex, topLevel: false, into);
            return;
        }
        var semantic = node.TryGetProperty("semanticName", out var name) ? name.GetString()!.ToUpperInvariant() : null;
        if (isOutput is null)
        {
            // slangc gives a system-value parameter no binding, and SV_Position is only a vertex output or a fragment input.
            if (!topLevel || semantic != PositionSemantic)
                return;
            isOutput = vertex;
        }
        var semanticIndex = node.TryGetProperty("semanticIndex", out var index) ? index.GetInt32() : 0;
        var systemValue = semantic is not null && semantic.StartsWith("SV_", StringComparison.Ordinal);
        var leafName = node.TryGetProperty("name", out var named) ? named.GetString()! : "return value";
        into.Add(new Leaf(leafName, location, semantic, semanticIndex, isOutput.Value, ownVarying && !systemValue, fromResult, type));
    }

    private static IEnumerable<(bool IsOutput, int Index)> VaryingBindings(JsonElement node)
    {
        var bindings = node.TryGetProperty("bindings", out var many) ? many.EnumerateArray().ToList()
            : node.TryGetProperty("binding", out var one) ? [one] : [];
        foreach (var binding in bindings)
            if (binding.GetProperty("kind").GetString() is "varyingInput" or "varyingOutput")
                yield return (binding.GetProperty("kind").GetString() == "varyingOutput", binding.GetProperty("index").GetInt32());
    }

    private static ShaderBuildException Refusal(string entryPoint, string varying, string reason)
        => new(ShaderBuildFailure.ManifestInvalid, $"Entry point '{entryPoint}' varying '{varying}' {reason}.")
        {
            EntryPoint = entryPoint,
            Varying = varying,
        };

    private sealed record Leaf(string Name, int Location, string? Semantic, int SemanticIndex,
        bool IsOutput, bool IsUserVarying, bool FromResult, JsonElement Type);
}

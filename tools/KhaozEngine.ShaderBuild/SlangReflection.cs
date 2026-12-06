using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace KhaozEngine.ShaderBuild;

/// <summary>Joins slangc's SPIR-V, Metal and HLSL reflection into one binding list keyed by parameter name.</summary>
public static class SlangReflection
{
    /// <summary>The highest Metal buffer index a resource may take, because vertex streams count down from buffer 30.</summary>
    public const int MaxMetalBufferIndex = 15;

    /// <summary>Validates the named program's resources and returns bindings sorted by set, then binding.</summary>
    public static IReadOnlyList<BundleBinding> Join(
        string programId, string spirvJson, string metalJson, string hlslJson)
        => Join(programId, spirvJson, metalJson, hlslJson, entryPoint: null, variant: "");

    internal static IReadOnlyList<BundleBinding> Join(
        string programId, string spirvJson, string metalJson, string hlslJson, string? entryPoint, string variant)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(programId);
        string? current = null;
        try
        {
            using var spirv = JsonDocument.Parse(spirvJson);
            using var metal = JsonDocument.Parse(metalJson);
            using var hlsl = JsonDocument.Parse(hlslJson);
            SlangResourcePlacement.RequireBindable(programId, entryPoint, spirv.RootElement, metal.RootElement, hlsl.RootElement);
            var spirvByName = ClassifyParameters(spirv, programId, variant, entryPoint, ref current);
            var metalByName = ClassifyParameters(metal, programId, variant, entryPoint, ref current);
            var hlslByName = ClassifyParameters(hlsl, programId, variant, entryPoint, ref current);
            var bindings = new List<BundleBinding>();
            foreach (var (name, parameter) in spirvByName)
            {
                current = name;
                if (!metalByName.Remove(name, out var metalParameter) || !hlslByName.Remove(name, out var hlslParameter))
                    throw new FormatException("it is missing from the Metal or HLSL reflection");
                bindings.Add(JoinOne(name, parameter, metalParameter, hlslParameter));
            }
            current = metalByName.Keys.Concat(hlslByName.Keys).FirstOrDefault();
            if (current is not null)
                throw new FormatException("it is missing from the SPIR-V reflection");
            var sorted = bindings.OrderBy(b => b.Set).ThenBy(b => b.Binding).ToList();
            RequireUniqueSlots(sorted, ref current);
            return sorted;
        }
        catch (Exception problem) when (problem is FormatException or JsonException or InvalidOperationException or KeyNotFoundException)
        {
            throw Refusal(ShaderBuildFailure.ManifestInvalid, current, problem.Message, problem);
        }
    }

    private static void RequireUniqueSlots(IReadOnlyList<BundleBinding> sorted, ref string? current)
    {
        var next = new Dictionary<int, int>();
        var metalSlots = new HashSet<(string Table, int Index)>();
        var hlslSlots = new HashSet<(char File, int Index)>();
        foreach (var binding in sorted)
        {
            current = binding.Name;
            int expected = next.GetValueOrDefault(binding.Set);
            if (binding.Binding < expected)
                throw new FormatException($"it shares set {binding.Set} binding {binding.Binding} with another parameter");
            if (binding.Binding > expected)
                throw new FormatException($"it takes set {binding.Set} binding {binding.Binding} where binding {expected} comes next, so the set's bindings do not start at 0 without gaps");
            next[binding.Set] = expected + 1;

            var metalTable = MetalTableFor(binding.Kind);
            if (!metalSlots.Add((metalTable, binding.MetalIndex)))
                throw new FormatException($"it shares Metal {metalTable} index {binding.MetalIndex} with another parameter");
            var hlslFile = D3D11LinkageRules.RegisterFileFor(binding.Kind).Letter;
            if (!hlslSlots.Add((hlslFile, binding.HlslRegister)))
                throw new FormatException($"it shares HLSL register {hlslFile}{binding.HlslRegister} with another parameter");
        }
    }

    private static BundleBinding JoinOne(string name, TargetParameter spirv, TargetParameter metal, TargetParameter hlsl)
    {
        var resource = spirv.Shape;
        if (resource != metal.Shape || resource != hlsl.Shape)
            throw new FormatException("its reflected resource kind or shape differs across targets");

        var (set, binding) = ReadSlot(spirv.Reflection, "SPIR-V", "descriptorTableSlot", allowSets: true);
        var metalTable = MetalTableFor(resource.Kind);
        var (_, metalIndex) = ReadSlot(metal.Reflection, "Metal", metalTable);
        var (_, hlslIndex) = ReadSlot(hlsl.Reflection, "HLSL", D3D11LinkageRules.RegisterFileFor(resource.Kind).Category);
        if (metalTable == "constantBuffer" && metalIndex > MaxMetalBufferIndex)
            throw Refusal(
                ShaderBuildFailure.MetalIndexInStreamRange,
                name,
                $"its Metal buffer index {metalIndex} is above {MaxMetalBufferIndex}, inside the vertex stream range",
                null);
        return new BundleBinding(name, set, binding, resource.Kind, metalIndex, hlslIndex);
    }

    private static (int Space, int Index) ReadSlot(
        JsonElement parameter, string target, string expectedCategory, bool allowSets = false)
    {
        if (parameter.TryGetProperty("bindings", out _) || !parameter.TryGetProperty("binding", out var binding))
            throw new FormatException($"its {target} reflection must describe one binding");

        var members = new HashSet<string>(StringComparer.Ordinal);
        foreach (var member in binding.EnumerateObject())
            if (!members.Add(member.Name))
                throw new FormatException($"its {target} binding repeats member '{member.Name}'");

        var category = binding.GetProperty("kind").GetString();
        if (category != expectedCategory)
            throw new FormatException($"its {target} binding category is '{category}', expected '{expectedCategory}'");
        if (binding.TryGetProperty("count", out var count) && count.GetInt32() != 1)
            throw new FormatException($"its {target} binding takes more or fewer than one slot");

        var space = binding.TryGetProperty("space", out var reflectedSpace) ? reflectedSpace.GetInt32() : 0;
        var index = binding.GetProperty("index").GetInt32();
        if (space < 0 || index < 0)
            throw new FormatException($"its {target} binding has a negative space or index");
        if (!allowSets && space != 0)
            throw new FormatException($"its {target} binding must be in space zero");
        return (space, index);
    }

    private static ResourceShape Classify(ReflectedParameter parameter, JsonElement type) => type.GetProperty("kind").GetString() switch
    {
        "constantBuffer" => new(BundleResourceKind.UniformBuffer),
        "samplerState" => new(BundleResourceKind.Sampler),
        "resource" => ClassifyResource(parameter, type),
        var kind => throw parameter.Unsupported($"reflected type '{kind}'"),
    };

    private static ResourceShape ClassifyResource(ReflectedParameter parameter, JsonElement type)
    {
        var shape = type.GetProperty("baseShape").GetString();
        var access = type.TryGetProperty("access", out var reflectedAccess) ? reflectedAccess.GetString() : "read";
        var array = HasFlag(type, "array");
        var multisample = HasFlag(type, "multisample");
        if (HasFlag(type, "combined"))
            throw parameter.Unsupported("combined texture sampler");
        if (HasFlag(type, "feedback"))
            throw parameter.Unsupported("feedback texture");

        var kind = (shape, access) switch
        {
            ("byteAddressBuffer", "read") when !array && !multisample => BundleResourceKind.StructuredBufferReadOnly,
            ("byteAddressBuffer", "readWrite") when !array && !multisample => BundleResourceKind.StructuredBufferReadWrite,
            ("texture1D" or "texture2D" or "texture3D" or "textureCube", "read") => BundleResourceKind.TextureReadOnly,
            ("texture1D" or "texture2D" or "texture3D", "write" or "readWrite")
                when !multisample && (!array || shape != "texture3D") => BundleResourceKind.TextureReadWrite,
            _ => throw parameter.Unsupported($"reflected resource shape '{shape}' with access '{access}'"),
        };
        return new ResourceShape(kind, shape, array, multisample);
    }

    private static bool HasFlag(JsonElement type, string name)
        => type.TryGetProperty(name, out var flag) && flag.GetBoolean();

    // Slang's Metal categories name physical argument tables shared by read-only and writable resources.
    private static string MetalTableFor(BundleResourceKind kind) => kind switch
    {
        BundleResourceKind.UniformBuffer or BundleResourceKind.StructuredBufferReadOnly or BundleResourceKind.StructuredBufferReadWrite => "constantBuffer",
        BundleResourceKind.TextureReadOnly or BundleResourceKind.TextureReadWrite => "shaderResource",
        BundleResourceKind.Sampler => "samplerState",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "The resource kind has no Metal argument table."),
    };

    private static Dictionary<string, TargetParameter> ClassifyParameters(
        JsonDocument reflection, string programId, string variant, string? entryPoint, ref string? current)
    {
        current = null;
        var byName = new Dictionary<string, TargetParameter>(StringComparer.Ordinal);
        foreach (var parameter in reflection.RootElement.GetProperty("parameters").EnumerateArray())
        {
            var name = parameter.GetProperty("name").GetString();
            if (string.IsNullOrWhiteSpace(name))
                throw new FormatException("a reflected parameter has no name");
            current = name;
            var shape = Classify(new(programId, variant, name, entryPoint), parameter.GetProperty("type"));
            if (!byName.TryAdd(name, new(parameter, shape)))
                throw Refusal(ShaderBuildFailure.ManifestInvalid, name, "its name appears more than once in a target reflection", null);
        }
        return byName;
    }

    private static ShaderBuildException Refusal(ShaderBuildFailure failure, string? parameter, string reason, Exception? inner)
        => new(failure, parameter is null ? $"The shader reflection cannot be read: {reason}." : $"Shader parameter '{parameter}' cannot be bound: {reason}.", innerException: inner)
        { Parameter = parameter };

    private readonly record struct ResourceShape(BundleResourceKind Kind, string? BaseShape = null, bool Array = false, bool Multisample = false);
    private readonly record struct TargetParameter(JsonElement Reflection, ResourceShape Shape);

    private readonly record struct ReflectedParameter(string ProgramId, string Variant, string Name, string? EntryPoint)
    {
        internal ShaderBuildException Unsupported(string type)
            => new(ShaderBuildFailure.ResourceKindUnsupported,
                $"Shader program '{ProgramId}' variant '{Variant}' parameter '{Name}' has no bundle resource kind for {type}.")
            { ProgramId = ProgramId, Variant = Variant, Parameter = Name, EntryPoint = EntryPoint };
    }
}

/// <summary>The resource kinds a bundle binding takes, named as the engine's GpuResourceKind members.</summary>
public enum BundleResourceKind
{
    UniformBuffer,
    TextureReadOnly,
    Sampler,
    StructuredBufferReadOnly,
    StructuredBufferReadWrite,
    TextureReadWrite,
}

/// <summary>One shader parameter's Vulkan set and binding, resource kind, Metal index and HLSL register.</summary>
public sealed record BundleBinding(string Name, int Set, int Binding, BundleResourceKind Kind, int MetalIndex, int HlslRegister);

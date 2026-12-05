using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using KhaozEngine.Gpu.Internal;

namespace KhaozEngine.Gpu;

/// <summary>The compiled shader programs one assembly embeds as a JSON bundle.</summary>
public sealed class GpuShaderBundle : IGpuShaderProgramSource
{
    /// <summary>The bundle's format name.</summary>
    public const string Format = "khaoz-shader-bundle";

    /// <summary>The only bundle format version this reader accepts.</summary>
    public const int FormatVersion = 3;

    const GpuShaderStages GraphicsStages = GpuShaderStages.Vertex | GpuShaderStages.Fragment;
    readonly Dictionary<string, ProgramVariants> _byId;

    GpuShaderBundle(string slangVersion, ImmutableArray<GpuShaderProgram> programs,
        ImmutableArray<GpuComputeProgram> computePrograms, Dictionary<string, ProgramVariants> byId)
    {
        SlangVersion = slangVersion;
        Programs = programs;
        ComputePrograms = computePrograms;
        _byId = byId;
    }

    /// <summary>The slangc version that compiled the bundle.</summary>
    public string SlangVersion { get; }

    /// <summary>Every graphics program in the bundle.</summary>
    public IReadOnlyList<GpuShaderProgram> Programs { get; }

    /// <summary>Every compute program in the bundle.</summary>
    public IReadOnlyList<GpuComputeProgram> ComputePrograms { get; }

    /// <summary>Reads the bundle an assembly embeds as its <c>&lt;AssemblyName&gt;.khaoz.shaders.json</c> resource.</summary>
    public static GpuShaderBundle FromAssembly(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        var resource = assembly.GetName().Name + ".khaoz.shaders.json";
        using var stream = assembly.GetManifestResourceStream(resource)
            ?? throw new ShaderValidationException(ShaderValidationRefusal.BundleMissing,
                $"Assembly '{assembly.GetName().Name}' embeds no shader bundle resource '{resource}'.")
            { Label = resource };
        return Load(stream, resource);
    }

    /// <summary>Reads a UTF-8 JSON bundle, refusing another format or version, any malformed field and bindings that do not form a layout.</summary>
    public static GpuShaderBundle Load(Stream utf8Json, string origin)
    {
        ArgumentNullException.ThrowIfNull(utf8Json);
        ArgumentNullException.ThrowIfNull(origin);
        try
        {
            using var document = JsonDocument.Parse(utf8Json, new JsonDocumentOptions { AllowDuplicateProperties = false });
            var root = document.RootElement;
            RequireFormat(root, origin);
            var programs = ImmutableArray.CreateBuilder<GpuShaderProgram>();
            var computePrograms = ImmutableArray.CreateBuilder<GpuComputeProgram>();
            var byId = new Dictionary<string, ProgramVariants>(StringComparer.Ordinal);
            foreach (var element in Field(root, "programs", JsonValueKind.Array).EnumerateArray())
            {
                var id = Text(element, "id");
                var variant = Text(element, "variant");
                var stages = Text(element, "kind") switch
                {
                    "graphics" => GraphicsStages,
                    "compute" => GpuShaderStages.Compute,
                    var kind => throw new FormatException($"Program '{id}' has unknown kind '{kind}'."),
                };
                RequireProgramFields(element, stages);
                if (!byId.TryGetValue(id, out var variants))
                    byId[id] = variants = new ProgramVariants(stages);
                if (variants.Stages != stages)
                    throw new FormatException($"Program '{id}' mixes graphics and compute variants.");

                var bindings = ReadBindings(element, id);
                ProgramVariant program;
                if (stages == GraphicsStages)
                {
                    var graphics = ReadGraphics(element, id, variant, bindings);
                    programs.Add(graphics);
                    program = new ProgramVariant(graphics, null);
                }
                else
                {
                    var compute = ReadCompute(element, id, variant, bindings, origin);
                    computePrograms.Add(compute);
                    program = new ProgramVariant(null, compute);
                }
                if (!variants.Entries.TryAdd(variant, program))
                    throw new FormatException($"Program '{id}' variant '{variant}' appears twice.");
            }
            return new GpuShaderBundle(Text(root, "slangc"), programs.ToImmutable(), computePrograms.ToImmutable(), byId);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException)
        {
            throw Corrupt(origin, ex);
        }
    }

    /// <inheritdoc/>
    public GpuShaderProgram Get(string id, string variant = "")
        => RequireVariant(id, variant, GraphicsStages).Graphics!;

    /// <inheritdoc/>
    public GpuComputeProgram GetCompute(string id, string variant = "")
        => RequireVariant(id, variant, GpuShaderStages.Compute).Compute!;

    ProgramVariant RequireVariant(string id, string variant, GpuShaderStages stages)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(variant);
        if (!_byId.TryGetValue(id, out var variants))
            throw new ShaderValidationException(ShaderValidationRefusal.BundleProgramUnknown,
                $"The shader bundle has no program '{id}'.") { Label = id };
        if (!variants.Entries.TryGetValue(variant, out var program))
            throw new ShaderValidationException(ShaderValidationRefusal.BundleVariantUnknown,
                $"Shader program '{id}' has no variant '{variant}'.") { Label = id };
        if (variants.Stages != stages)
            throw new ShaderValidationException(ShaderValidationRefusal.BundleProgramKindMismatch,
                $"Shader program '{id}' variant '{variant}' has stages {variants.Stages}, but the lookup requires {stages}.")
            { Label = id, Stages = variants.Stages };
        return program;
    }

    static ShaderValidationException Corrupt(string origin, Exception problem)
        => new(ShaderValidationRefusal.BundleCorrupt, $"Shader bundle '{origin}' is malformed: {problem.Message}", problem)
        { Label = origin };

    static void RequireFormat(JsonElement root, string origin)
    {
        if (root.ValueKind != JsonValueKind.Object)
            throw new FormatException("The bundle root is not an object.");
        var format = root.TryGetProperty("format", out var f) && f.ValueKind == JsonValueKind.String ? f.GetString() : null;
        var version = root.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : (int?)null;
        if (format != Format || version != FormatVersion)
            throw new ShaderValidationException(ShaderValidationRefusal.BundleFormatUnsupported,
                $"Shader bundle '{origin}' is format '{format}' version {version?.ToString() ?? "unknown"}, but this reader accepts only '{Format}' version {FormatVersion}.")
            { Label = origin, FormatVersion = version };
    }

    static void RequireProgramFields(JsonElement element, GpuShaderStages stages)
    {
        foreach (var property in element.EnumerateObject())
        {
            var name = property.Name;
            var known = name is "id" or "variant" or "kind" or "bindings"
                || (stages == GraphicsStages
                    ? name is "vertexPreciseMath" or "vertex" or "fragment"
                    : name is "computePreciseMath" or "workgroupSize" or "compute");
            if (!known)
                throw new FormatException($"Program field '{name}' is unexpected.");
        }
    }

    static List<GpuShaderBinding> ReadBindings(JsonElement element, string id)
    {
        var bindings = new List<GpuShaderBinding>();
        foreach (var b in Field(element, "bindings", JsonValueKind.Array).EnumerateArray())
            bindings.Add(new GpuShaderBinding(Text(b, "name"), Index(b, "set"), Index(b, "binding"),
                Kind(Text(b, "kind")), Index(b, "metal"), Index(b, "hlsl")));
        RequireContiguous(id, bindings);
        return bindings;
    }

    static GpuShaderProgram ReadGraphics(JsonElement element, string id, string variant, List<GpuShaderBinding> bindings)
    {
        var precise = Field(element, "vertexPreciseMath", JsonValueKind.True, JsonValueKind.False).GetBoolean();
        return new GpuShaderProgram(id, variant, precise,
            ReadStage(Field(element, "vertex", JsonValueKind.Object)),
            ReadStage(Field(element, "fragment", JsonValueKind.Object)), bindings);
    }

    static GpuComputeProgram ReadCompute(JsonElement element, string id, string variant, List<GpuShaderBinding> bindings, string origin)
    {
        var precise = Field(element, "computePreciseMath", JsonValueKind.True, JsonValueKind.False).GetBoolean();
        var dimensions = Field(element, "workgroupSize", JsonValueKind.Array);
        if (dimensions.GetArrayLength() != 3)
            throw new FormatException("Field 'workgroupSize' must list three positive integers.");
        var size = (Dimension(dimensions[0]), Dimension(dimensions[1]), Dimension(dimensions[2]));
        var compute = ReadStage(Field(element, "compute", JsonValueKind.Object));
        try
        {
            if (SpirvLocalSize.ParseBundle(compute.Spirv.Span, id) != size)
                throw new FormatException($"Program '{id}' workgroupSize disagrees with its SPIR-V LocalSize.");
        }
        catch (ShaderValidationException problem)
        {
            throw Corrupt(origin, problem);
        }
        return new GpuComputeProgram(id, variant, compute, bindings, size.Item1, size.Item2, size.Item3, precise);
    }

    static uint Dimension(JsonElement value)
        => value.ValueKind == JsonValueKind.Number && value.TryGetUInt32(out var dimension) && dimension > 0
            ? dimension
            : throw new FormatException("Each workgroup dimension must be a positive 32-bit unsigned integer.");

    // A layout element's position is its binding on every backend, so a gap or a repeat has no layout to match.
    static void RequireContiguous(string id, List<GpuShaderBinding> bindings)
    {
        var next = new Dictionary<int, int>();
        foreach (var binding in bindings.OrderBy(b => b.Set).ThenBy(b => b.Binding))
        {
            int expected = next.GetValueOrDefault(binding.Set);
            if (binding.Binding != expected)
                throw new ShaderValidationException(ShaderValidationRefusal.BundleCorrupt,
                    $"Shader program '{id}' declares set {binding.Set} binding {binding.Binding} where binding {expected} comes next, so its bindings do not form a layout.")
                { Label = id, Set = binding.Set, Binding = binding.Binding };
            next[binding.Set] = expected + 1;
        }
    }

    static GpuShaderStageCode ReadStage(JsonElement element)
        => new(Text(element, "entryPoint"), Convert.FromBase64String(Text(element, "spirv")),
            Text(element, "msl"), Text(element, "hlsl"));

    static GpuResourceKind Kind(string name)
        => Enum.IsDefined(typeof(GpuResourceKind), name)
            ? Enum.Parse<GpuResourceKind>(name)
            : throw new FormatException($"Resource kind '{name}' is not a GpuResourceKind member name.");

    static int Index(JsonElement element, string name)
        => Field(element, name, JsonValueKind.Number).TryGetInt32(out var value) && value >= 0
            ? value
            : throw new FormatException($"Field '{name}' is not a non-negative 32-bit integer.");

    static string Text(JsonElement element, string name) => Field(element, name, JsonValueKind.String).GetString()!;

    static JsonElement Field(JsonElement element, string name, params JsonValueKind[] kinds)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value))
            throw new FormatException($"Field '{name}' is missing.");
        return Array.IndexOf(kinds, value.ValueKind) >= 0
            ? value
            : throw new FormatException($"Field '{name}' is {value.ValueKind}, not {string.Join(" or ", kinds)}.");
    }

    sealed class ProgramVariants(GpuShaderStages stages)
    {
        public GpuShaderStages Stages { get; } = stages;
        public Dictionary<string, ProgramVariant> Entries { get; } = new(StringComparer.Ordinal);
    }

    readonly record struct ProgramVariant(GpuShaderProgram? Graphics, GpuComputeProgram? Compute);
}

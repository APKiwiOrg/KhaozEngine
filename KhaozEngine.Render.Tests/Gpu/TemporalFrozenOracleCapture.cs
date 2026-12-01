using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Gpu.Metal.Internal;

namespace KhaozEngine.Tests.Gpu;

internal static class TemporalFrozenOracleCapture
{
    internal static void Write(string destination)
    {
        byte[] vertex = SpirvFrontEnd.ToSpirv(TemporalVisibilityFrozenDClosure.FullscreenVertex, GpuShaderStages.Vertex);
        var programs = TemporalFrozenOraclePrograms.Inputs().Select(input => Translate(vertex, input)).ToArray();
        using var file = File.Create(destination);
        using var compressed = new GZipStream(file, CompressionLevel.SmallestSize);
        JsonSerializer.Serialize(compressed, new
        {
            format = GpuShaderBundle.Format,
            version = GpuShaderBundle.FormatVersion,
            slangc = "legacy shaderc and SPIRV-Cross",
            programs,
        });
    }

    static object Translate(byte[] vertex, TemporalFrozenOraclePrograms.Input input)
    {
        string label = input.Id + "/" + input.Variant;
        byte[] fragment = SpirvFrontEnd.ToSpirv(input.Fragment, GpuShaderStages.Fragment, label);
        byte[] metalFragment = input.MetalFragment is { } metalSource
            ? SpirvFrontEnd.ToSpirv(metalSource, GpuShaderStages.Fragment, label)
            : fragment;
        CrossCompiledPair metal = SpirvCrossCompile.VertexFragmentToMsl(vertex, metalFragment, label);
        CrossCompiledPair hlsl = SpirvCrossCompile.VertexFragmentToHlsl(vertex, fragment, label);
        var resources = hlsl.Reflection.ResourceLayouts
            .SelectMany((layout, set) => layout.Elements.Select((element, binding) => ((uint)set, (uint)binding, element)))
            .ToDictionary(item => (item.Item1, item.Item2), item => item.element);
        var kinds = resources.ToDictionary(item => item.Key, item => item.Value.Kind);
        var registers = HlslRegisterRemap.Assign(kinds).ToDictionary(item => (item.Set, item.Binding), item => item.Index);
        var bindings = MslIndexRemap.Assign(kinds).Select(item =>
        {
            var key = (item.Set, item.Binding);
            return new
            {
                name = resources[key].Name,
                set = item.Set,
                binding = item.Binding,
                kind = kinds[key].ToString(),
                metal = item.Index,
                hlsl = registers[key],
            };
        }).ToArray();
        return new
        {
            id = input.Id,
            variant = input.Variant,
            kind = "graphics",
            vertexPreciseMath = false,
            vertex = Stage(vertex, metal.VertexSource, hlsl.VertexSource, MetalShaderStage.Vertex, label),
            fragment = Stage(fragment, metal.FragmentSource, hlsl.FragmentSource, MetalShaderStage.Fragment, label),
            bindings,
        };
    }

    static object Stage(byte[] spirv, string msl, string hlsl, MetalShaderStage stage, string label)
    {
        string entryPoint = MetalMslEntryPoint.NameOf(msl, stage, label);
        // The bundle shares one entry name across MSL and HLSL. SPIRV-Cross emits HLSL's entry as main.
        return new { entryPoint, spirv, msl, hlsl = Regex.Replace(hlsl, @"\bmain(?=\s*\()", entryPoint) };
    }
}

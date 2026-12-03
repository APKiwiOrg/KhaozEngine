using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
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
        string vertexSource = TemporalVisibilityFrozenDClosure.FullscreenVertex;
        byte[] vertex = SpirvFrontEnd.ToSpirv(vertexSource, GpuShaderStages.Vertex);
        var inputs = TemporalFrozenOraclePrograms.Inputs().ToArray();
        var programs = inputs.Select(input => Translate(vertex, input)).ToArray();
        var compiler = new TemporalFrozenOracleProvenance.CompilerIdentity(SpirvToolchainVersion.Identity,
            RuntimeInformation.RuntimeIdentifier, NativeCompilerSha256("shaderc_shared"), NativeCompilerSha256("spirv-cross"),
            SpirvFrontEndPin.Identity, MslCrossCompilePin.Identity, HlslCrossCompilePin.Identity);
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            format = GpuShaderBundle.Format,
            version = TemporalFrozenOracleCarrier.ArchiveVersion,
            slangc = compiler.Toolchain,
            programs,
        });
        var provenance = new TemporalFrozenOracleProvenance(compiler, TemporalFrozenOracleProvenance.Sha256(payload),
            TemporalFrozenOracleProvenance.Sha256(vertexSource),
            inputs.Select(TemporalFrozenOracleProvenance.FragmentInput.From).ToArray());
        using (var file = File.Create(destination))
        using (var compressed = new GZipStream(file, CompressionLevel.SmallestSize))
            compressed.Write(payload);
        File.WriteAllText(Path.ChangeExtension(Path.ChangeExtension(destination, null), ".provenance.json"),
            JsonSerializer.Serialize(provenance, new JsonSerializerOptions { WriteIndented = true }) + "\n");
    }

    static string NativeCompilerSha256(string library)
    {
        string file = OperatingSystem.IsWindows() ? library + ".dll"
            : "lib" + library + (OperatingSystem.IsMacOS() ? ".dylib" : ".so");
        string path = Path.Combine(AppContext.BaseDirectory, "runtimes", RuntimeInformation.RuntimeIdentifier, "native", file);
        return TemporalFrozenOracleProvenance.Sha256(File.ReadAllBytes(path));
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

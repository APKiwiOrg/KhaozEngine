using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using KhaozEngine.Gpu;

namespace KhaozEngine.Tests.Gpu.RendererPerf;

internal sealed record RendererPerfControlShaderArtifact(string Name, string SourceSha256, string SpirvSha256,
    string HlslSha256, string MslSha256, uint LocalX, int FmaInstructions, int Divides, int Roots, int Stores);

internal static class RendererPerfControlShaders
{
    static readonly Lazy<ImmutableArray<RendererPerfControlShaderArtifact>> Artifacts = new(Describe);
    static readonly Lazy<string> CorpusDigest = new(() => RendererPerfRecipe.Digest(Corpus));
    internal static ImmutableArray<RendererPerfControlShaderArtifact> Corpus => Artifacts.Value;
    internal static string Digest => CorpusDigest.Value;

    internal static GpuComputeProgram Compute(int id) => Compute(id switch
    {
        4 or 5 or 6 => "chain",
        7 or 8 => "stream",
        9 => "fma",
        10 => "dependent",
        _ => throw new ArgumentOutOfRangeException(nameof(id))
    });

    internal static GpuComputeProgram Compute(string name) => RendererPerfToolPrograms.Bundle.GetCompute("perf.control-" + name);
    internal static GpuShaderProgram Graphics(string name) => RendererPerfToolPrograms.Bundle.Get("perf.control-" + name);

    internal static GpuResourceLayoutDescription ComputeLayout() => new(
        new GpuResourceLayoutElement("Input", GpuResourceKind.StructuredBufferReadOnly, GpuShaderStages.Compute),
        new GpuResourceLayoutElement("Output", GpuResourceKind.StructuredBufferReadWrite, GpuShaderStages.Compute));

    internal static IEnumerable<KeyValuePair<string, string>> Sources()
    {
        foreach (string name in new[] { "chain", "stream", "fma", "dependent", "fullscreen", "depth-read" })
            yield return new("control." + name + ".slang", Source("control-" + name));
        yield return new("control.vertex.slang", Source("control_vertex"));
    }

    static string Source(string name)
    {
        using var stream = RendererPerfToolPrograms.OpenResource("Shaders." + name + ".slang");
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true), false);
        return reader.ReadToEnd();
    }

    static ImmutableArray<RendererPerfControlShaderArtifact> Describe() =>
    [
        DescribeCompute("chain", 1, 1),
        DescribeCompute("stream", 256, 1),
        DescribeCompute("fma", 64, 8, fma: 128),
        DescribeCompute("dependent", 64, 1, divides: 64, roots: 64),
        DescribeGraphics("fullscreen", 4),
        DescribeGraphics("depth-read", 1)
    ];

    static RendererPerfControlShaderArtifact DescribeCompute(string name, uint localX, int stores, int fma = 0, int divides = 0, int roots = 0)
    {
        var program = Compute(name);
        var stage = program.Compute;
        var spirv = stage.Spirv.Span;
        if ((program.ThreadGroupSizeX, program.ThreadGroupSizeY, program.ThreadGroupSizeZ) != (localX, 1u, 1u)
            || Count(spirv, 12, 50) != fma || Count(spirv, 136) != divides || Count(spirv, 12, 31) != roots || Count(spirv, 62) != stores)
            throw new InvalidOperationException(name + " lost its declared emitted work or local size.");

        return new(name + ".comp", Hash(Source("control-" + name)), RendererPerfRecipe.Hash(spirv),
            Hash(stage.Hlsl), Hash(stage.Msl), localX, fma, divides, roots, stores);
    }

    static RendererPerfControlShaderArtifact DescribeGraphics(string name, int stores)
    {
        var program = Graphics(name);
        var vertex = program.Vertex;
        var fragment = program.Fragment;
        if (Count(fragment.Spirv.Span, 62) != stores || Count(vertex.Spirv.Span, 71, 30, 2) != 0)
            throw new InvalidOperationException(name + " lost its MRT outputs or gained vertex inputs.");

        return new(name, Hash(Source("control_vertex") + Source("control-" + name)),
            RendererPerfRecipe.Hash([.. vertex.Spirv.Span, .. fragment.Spirv.Span]),
            Hash(vertex.Hlsl + fragment.Hlsl), Hash(vertex.Msl + fragment.Msl), 0, 0, 0, 0, stores);
    }

    internal static int Count(ReadOnlySpan<byte> spirv, uint opcode, uint? operand = null, int operandIndex = 4)
    {
        ReadOnlySpan<uint> words = MemoryMarshal.Cast<byte, uint>(spirv);
        int count = 0;
        for (int i = 5; i < words.Length;)
        {
            int length = (int)(words[i] >> 16);
            if (length == 0 || i + length > words.Length) throw new InvalidOperationException("Malformed control SPIR-V.");
            if ((words[i] & 65535) == opcode && (operand is null || length > operandIndex && words[i + operandIndex] == operand)) count++;
            i += length;
        }
        return count;
    }

    internal static string Hash(string text) => RendererPerfRecipe.Hash(Encoding.UTF8.GetBytes(text));
}

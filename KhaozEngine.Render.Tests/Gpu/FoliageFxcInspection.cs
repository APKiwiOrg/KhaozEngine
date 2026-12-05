using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using KhaozEngine.Gpu.D3D11.Internal;
using Vortice.Direct3D;
using Vortice.D3DCompiler;
using Vortice.Direct3D11.Shader;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

internal sealed class FoliageFxcInspection
{
    static readonly int[] VertexWidths = [3, 3, 4, 2, 4, 4, 4, 4, 4, 4, 4];

    readonly Signature[] _vertexInputs, _vertexOutputs, _pixelInputs, _pixelOutputs;
    internal int Instructions { get; }
    internal int GradientSamples { get; }
    internal int BoundResources { get; }

    [SupportedOSPlatform("windows")]
    FoliageFxcInspection(ID3D11ShaderReflection vertex, ID3D11ShaderReflection pixel)
    {
        _vertexInputs = vertex.InputParameters.Select(Signature.From).ToArray();
        _vertexOutputs = vertex.OutputParameters.Select(Signature.From).ToArray();
        _pixelInputs = pixel.InputParameters.Select(Signature.From).ToArray();
        _pixelOutputs = pixel.OutputParameters.Select(Signature.From).ToArray();
        ShaderDescription cost = pixel.Description;
        Instructions = cost.InstructionCount;
        GradientSamples = cost.TextureGradientInstructions;
        BoundResources = cost.BoundResources;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    [SupportedOSPlatform("windows")]
    internal static FoliageFxcInspection Read(D3D11CompiledPair pair)
    {
        using var vertex = Compiler.Reflect<ID3D11ShaderReflection>(pair.VertexDxbc);
        using var pixel = Compiler.Reflect<ID3D11ShaderReflection>(pair.FragmentDxbc);
        return new(vertex, pixel);
    }

    internal void AssertLinkage(FoliageFxcKey key)
    {
        int[] varyings = key.Id switch
        {
            "foliage.cascade" or "foliage.prepared-cascade" => [1],
            "foliage.cascade-cutout" or "foliage.prepared-cascade-cutout" => [1, 2, 1],
            "foliage.prepared-point" => [3],
            _ when key.IsOpaque => [4, 4, 3],
            _ => [3, 4, 3, 2, 4, 4, 4, 4, 1, 2, 1],
        };
        if (key.HasMotion) varyings = [.. varyings, 4, 4];
        var userVaryings = Expected("TEXCOORD", varyings);
        var withPosition = userVaryings.Append(("SV_POSITION", 0, 4));

        AssertEndpoint("TEXCOORD", VertexWidths, _vertexInputs);
        Assert.Equal(withPosition, VaryingShapes(_vertexOutputs));
        var expectedPixel = key.IsCaster && _pixelInputs.Length == varyings.Length ? userVaryings : withPosition;
        Assert.Equal(expectedPixel, VaryingShapes(_pixelInputs));
        Assert.Equal(_vertexOutputs.Take(_pixelInputs.Length), _pixelInputs);

        int[] targets = key.IsCaster ? [4] : [4, 4, 4];
        if (key.HasMotion) targets = [.. targets, 4];
        if (key.Variant.StartsWith("visibility", StringComparison.Ordinal)) targets = [.. targets, 1];
        if (key.Variant.Contains("ambient", StringComparison.Ordinal)) targets = [.. targets, 4];
        AssertEndpoint("SV_TARGET", targets, _pixelOutputs);
        Assert.Equal(Enumerable.Range(0, targets.Length), _pixelOutputs.Select(row => row.Register));
    }

    internal void Write(TextWriter writer, string name)
    {
        WriteSignature("vertex-input", _vertexInputs);
        WriteSignature("vertex-output", _vertexOutputs);
        WriteSignature("pixel-input", _pixelInputs);
        WriteSignature("pixel-output", _pixelOutputs);
        writer.WriteLine($"FOLIAGEFXCCOST|{name}|{Instructions}|{GradientSamples}|{BoundResources}");

        void WriteSignature(string stage, Signature[] rows)
        {
            string values = string.Join(";", rows.Select(row =>
                $"{row.Semantic},{row.Index},{row.Register},{row.Mask:X},{row.ComponentType}"));
            writer.WriteLine($"FOLIAGEFXCSIGNATURE|{name}|{stage}|{values}");
        }
    }

    static (string Semantic, int Index, int Width)[] Expected(string semantic, int[] widths) =>
        widths.Select((width, index) => (semantic, index, width)).ToArray();

    static void AssertEndpoint(string semantic, int[] widths, Signature[] reflected) =>
        Assert.Equal(Expected(semantic, widths).Select(shape => (shape, (int)RegisterComponentType.Float32)),
            reflected.Select(row => (row.Shape, row.ComponentType)));

    // FXC enumerates packed rows in register order, which can place TEXCOORD8 in register 3.
    static IEnumerable<(string Semantic, int Index, int Width)> VaryingShapes(Signature[] rows) =>
        rows.OrderBy(row => row.Semantic == "SV_POSITION").ThenBy(row => row.Index).Select(row => row.Shape);

    // A Vortice enum field can load Direct3D interop during test discovery off Windows.
    readonly record struct Signature(string Semantic, int Index, int Register, uint Mask, int ComponentType)
    {
        internal (string Semantic, int Index, int Width) Shape => (Semantic, Index, BitOperations.PopCount(Mask));

        [SupportedOSPlatform("windows")]
        internal static Signature From(ShaderParameterDescription row) =>
            new(row.SemanticName.ToUpperInvariant(), (int)row.SemanticIndex, (int)row.Register,
                (uint)row.UsageMask, (int)row.ComponentType);
    }
}

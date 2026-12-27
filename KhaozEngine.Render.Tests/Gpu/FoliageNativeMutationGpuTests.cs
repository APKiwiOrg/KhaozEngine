using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class FoliageNativeMutationGpuTests
{
    [GpuTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void ExactReadbackDetectsChangedFoliageVertexInputsOrShiver(bool swapInputs)
    {
        using var context = GpuDeviceContext.CreateHeadless();
        IGpuDevice device = context.GpuDevice;
        using var changed = new ShaderOverrideGpuDevice(device, programRewrite: program =>
        {
            if (program.Id is not ("foliage.opaque" or "foliage.opaque-motion")) return program;

            GpuShaderStageCode source = program.Vertex;
            var vertex = device.Backend switch
            {
                GpuBackendKind.VulkanNative => new GpuShaderStageCode(source.EntryPoint,
                    MutateSpirv(source.Spirv.Span, swapInputs), source.Msl, source.Hlsl),
                GpuBackendKind.MetalNative => new GpuShaderStageCode(source.EntryPoint,
                    source.Spirv, MutateMetal(source.Msl, swapInputs), source.Hlsl),
                _ => throw new NotSupportedException($"Foliage mutation has no shader for {device.Backend}."),
            };
            return new GpuShaderProgram(program.Id, program.Variant, program.VertexPreciseMath,
                vertex, program.Fragment, program.Bindings);
        });

        byte[][] original = FoliageCutPixelIdentityGpuTests.Render(device, renderer: RendererKind.Managed);
        byte[][] mutated = FoliageCutPixelIdentityGpuTests.Render(changed, requireCoverage: !swapInputs,
            renderer: RendererKind.Managed);
        int slot = swapInputs ? 2 : 3;
        Assert.Contains(Enumerable.Range(1, 3), frame =>
        {
            int image = frame * 11 + slot;
            return !original[image].AsSpan().SequenceEqual(mutated[image]);
        });
    }

    static byte[] MutateSpirv(ReadOnlySpan<byte> source, bool swapInputs)
    {
        const uint opDecorate = 71, location = 30, opConstant = 43, opVariable = 59, input = 1;
        uint shiverFrequency = BitConverter.SingleToUInt32Bits(14f);
        byte[] mutated = source.ToArray();
        var instructions = new SpirvLocalSize.Instructions(source, "foliage vertex mutation");
        var inputIds = new HashSet<uint>();
        while (swapInputs && instructions.MoveNext())
        {
            ReadOnlySpan<uint> words = instructions.Current;
            if (instructions.Opcode == opVariable && words[3] == input)
                inputIds.Add(words[2]);
        }

        instructions = new SpirvLocalSize.Instructions(source, "foliage vertex mutation");
        int offset = 5 * sizeof(uint);
        while (instructions.MoveNext())
        {
            ReadOnlySpan<uint> words = instructions.Current;
            if (words.Length == 4)
            {
                Span<byte> operand = mutated.AsSpan(offset + 3 * sizeof(uint), sizeof(uint));
                if (swapInputs && instructions.Opcode == opDecorate && inputIds.Contains(words[1])
                    && words[2] == location && words[3] <= 1)
                    BinaryPrimitives.WriteUInt32LittleEndian(operand, 1 - words[3]);
                if (!swapInputs && instructions.Opcode == opConstant && words[3] == shiverFrequency)
                    BinaryPrimitives.WriteUInt32LittleEndian(operand, BitConverter.SingleToUInt32Bits(41f));
            }
            offset += words.Length * sizeof(uint);
        }
        return mutated;
    }

    static string MutateMetal(string source, bool swapInputs)
        => swapInputs
            ? Regex.Replace(source, @"\battribute\s*\(\s*([01])\s*\)",
                match => match.Groups[1].Value == "0" ? "attribute(1)" : "attribute(0)")
            : Regex.Replace(source, @"\b14\.0+(f?)\b", "41.0$1");
}

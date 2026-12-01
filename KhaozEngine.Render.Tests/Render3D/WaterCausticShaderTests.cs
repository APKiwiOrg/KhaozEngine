using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;
using Silk.NET.SPIRV;
using Silk.NET.SPIRV.Cross;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed class WaterCausticShaderTests
{
    [Theory]
    [InlineData("water.caustic-field", 1, 1, false)]
    [InlineData("water.caustic-subtract", 1, 0, false)]
    [InlineData("water.caustic-sheet", 3, 0, true)]
    public void BundledCausticStagesMatchTheirPipelineInputs(string id, int vertexBindings, int fragmentBindings, bool instanced)
    {
        GpuShaderProgram program = Render3DShaderBundle.Get(id);
        var vertex = ActiveInterface(program.Vertex.Spirv.Span);
        var fragment = ActiveInterface(program.Fragment.Spirv.Span);
        Assert.Equal(Enumerable.Range(0, vertexBindings).Select(binding => (0u, (uint)binding)), vertex.Bindings);
        Assert.Equal(Enumerable.Range(0, fragmentBindings).Select(binding => (0u, (uint)binding)), fragment.Bindings);
        if (instanced)
            Assert.Equal((0u, Basetype.FP32, 3u), Assert.Single(vertex.Inputs));
        else
            Assert.Empty(vertex.Inputs);
    }

    [Theory]
    [InlineData("water.caustic-field")]
    [InlineData("water.caustic-subtract")]
    [InlineData("water.caustic-sheet")]
    public void BundledCausticHlslDeclaresNoStorage(string id)
    {
        GpuShaderProgram program = Render3DShaderBundle.Get(id);
        const string storage = @"\b(?:RW|Append|Consume)?(?:Structured|ByteAddress)Buffer\b";
        Assert.DoesNotMatch(storage, program.Vertex.Hlsl);
        Assert.DoesNotMatch(storage, program.Fragment.Hlsl);
    }

    static unsafe ShaderInterface ActiveInterface(ReadOnlySpan<byte> spirv)
    {
        using var cross = Cross.GetApi();
        Context* context;
        Assert.Equal(Result.Success, cross.ContextCreate(&context));
        try
        {
            ParsedIr* ir;
            fixed (byte* bytes = spirv)
                Assert.Equal(Result.Success, cross.ContextParseSpirv(context, (uint*)bytes, (nuint)(spirv.Length / 4), &ir));
            Compiler* compiler;
            Assert.Equal(Result.Success, cross.ContextCreateCompiler(context, Backend.None, ir, CaptureMode.TakeOwnership, &compiler));
            Set* active;
            Assert.Equal(Result.Success, cross.CompilerGetActiveInterfaceVariables(compiler, &active));
            Resources* resources;
            Assert.Equal(Result.Success, cross.CompilerCreateShaderResourcesForActiveVariables(compiler, &resources, active));
            var bindings = new List<(uint Set, uint Binding)>();
            ResourceType[] types =
            [
                ResourceType.UniformBuffer, ResourceType.SeparateImage, ResourceType.SeparateSamplers,
                ResourceType.StorageBuffer, ResourceType.StorageImage,
            ];
            foreach (ResourceType type in types)
            {
                ReflectedResource* entries;
                nuint count;
                Assert.Equal(Result.Success, cross.ResourcesGetResourceListForType(resources, type, &entries, &count));
                foreach (var entry in new ReadOnlySpan<ReflectedResource>(entries, (int)count))
                    bindings.Add((cross.CompilerGetDecoration(compiler, entry.Id, Decoration.DescriptorSet),
                        cross.CompilerGetDecoration(compiler, entry.Id, Decoration.Binding)));
            }
            ReflectedResource* inputs;
            nuint inputCount;
            Assert.Equal(Result.Success, cross.ResourcesGetResourceListForType(resources, ResourceType.StageInput,
                &inputs, &inputCount));
            var formats = new (uint Location, Basetype Type, uint Components)[(int)inputCount];
            for (int i = 0; i < formats.Length; i++)
            {
                CrossType* type = cross.CompilerGetTypeHandle(compiler, inputs[i].BaseTypeId);
                formats[i] = (cross.CompilerGetDecoration(compiler, inputs[i].Id, Decoration.Location),
                    cross.TypeGetBasetype(type), cross.TypeGetVectorSize(type));
            }
            return new(bindings.OrderBy(binding => binding.Set).ThenBy(binding => binding.Binding).ToArray(), formats);
        }
        finally { cross.ContextDestroy(context); }
    }

    readonly record struct ShaderInterface((uint Set, uint Binding)[] Bindings,
        (uint Location, Basetype Type, uint Components)[] Inputs);
}

using System;
using System.Linq;
using KhaozEngine.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class Landing12ReaderBundleTests
{
    static readonly Lazy<GpuShaderBundle> Bundle = new(() =>
        GpuShaderBundle.FromAssembly(typeof(Landing12ReaderBundleTests).Assembly));

    [Fact]
    public void ShuffledDeclarationsKeepTheirLocationsKindsAndStageUsage()
    {
        var program = Bundle.Value.Get("landing12Readers.shuffled-layout");
        var vertex = new SpirvStageLayout(program.Vertex.Spirv.Span);
        Assert.Equal([(0u, 32u, 3u), (1u, 32u, 2u), (2u, 32u, 4u)], vertex.ActiveInputs());
        Assert.Equal(
            [(0, 0, GpuResourceKind.UniformBuffer), (1, 0, GpuResourceKind.Sampler),
                (1, 1, GpuResourceKind.UniformBuffer), (1, 2, GpuResourceKind.TextureReadOnly)],
            program.Bindings.Select(binding => (binding.Set, binding.Binding, binding.Kind)));
        Assert.Equal([(0u, 0u)], vertex.ActiveBindings());
        Assert.Equal([(1u, 0u), (1u, 1u), (1u, 2u)], new SpirvStageLayout(program.Fragment.Spirv.Span).ActiveBindings());
    }

    [Fact]
    public void AnInputSignatureDoesNotCreateAnEmptyResourceSet()
    {
        var program = Bundle.Value.Get("landing12Readers.signature");

        Assert.NotEmpty(new SpirvStageLayout(program.Vertex.Spirv.Span).ActiveInputs());
        Assert.Empty(program.Bindings);
        GpuShaderBindingCheck.RequireMatches(program, []);
    }
}

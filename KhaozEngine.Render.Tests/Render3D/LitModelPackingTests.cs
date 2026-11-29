using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

[Collection("NativeDeviceLifecycle")]
public sealed partial class LitModelPackingTests
{
    static GpuShaderBundle Bundle() => GpuShaderBundle.FromAssembly(typeof(LitModelPackingTests).Assembly);

    [Theory]
    [InlineData("model.rigid")]
    [InlineData("model.skinned")]
    public void CompiledOrdinaryProgramMatchesTheRendererLayoutsAndRegisters(string id)
    {
        GpuShaderProgram program = Bundle().Get(id);
        var request = OrdinaryPipeline(id);
        var layouts = request.ResourceLayouts.Select(layout => ((FakeResourceLayout)layout).Description).ToArray();
        GpuShaderBindingCheck.RequireMatches(program, layouts);

        int[][] registers = id == "model.skinned"
            ? [[0, 0, 1, 1, 2, 2, 0, 3, 4, 1], [5, 6, 7, 2, 8, 3, 9, 10, 4, 5, 11, 6, 3], [4]]
            : [[0, 0, 1, 2, 3, 4, 0, 5, 1, 6, 7, 1, 8, 2, 9, 10, 11, 3, 4, 5, 12, 6, 2]];
        Assert.Equal(registers.SelectMany((set, s) => set.Select((rank, b) => (s, b, rank))),
            program.Bindings.Select(binding => (binding.Set, binding.Binding, binding.HlslRegister)));
    }

    [GpuTheory]
    [InlineData("model.rigid")]
    [InlineData("model.skinned")]
    public void CompiledOrdinaryStagesLinkWithTheRendererVertexAndResourceLayouts(string id)
    {
        var program = Bundle().Get(id);
        var request = OrdinaryPipeline(id);
        using var gpu = GpuDeviceContext.CreateHeadless();
        var factory = gpu.GpuDevice.Factory;
        using var shaders = factory.CreateShaders(program);
        var layouts = new IGpuResourceLayout[request.ResourceLayouts.Length];
        try
        {
            for (int i = 0; i < layouts.Length; i++)
                layouts[i] = factory.CreateResourceLayout(((FakeResourceLayout)request.ResourceLayouts[i]).Description);
            request.ResourceLayouts = layouts;
            request.ShaderSet = shaders;
            using var pipeline = factory.CreateGraphicsPipeline(request);
            gpu.GpuDevice.WaitForIdle();
        }
        finally
        {
            foreach (var layout in layouts)
                layout?.Dispose();
        }
    }

    static GpuPipelineDescription OrdinaryPipeline(string id)
    {
        using var device = new FakeGpuDevice();
        using var model = new ModelRenderer(device, TemporalVisibilityLayoutTests.Layout(false, false), 64, 1);
        var factory = (FakeGpuResourceFactory)device.Factory;
        bool skinned = id == "model.skinned";
        string legacy = skinned ? ShaderSources.SkinnedModelFrag : ShaderSources.ModelFrag;
        return Assert.Single(factory.GraphicsPipelines, p => p.Program?.Id == id || p.FragmentGlsl == legacy).Description;
    }
}

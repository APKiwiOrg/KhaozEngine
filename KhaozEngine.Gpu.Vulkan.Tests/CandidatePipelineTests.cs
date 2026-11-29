using KhaozEngine.Gpu;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    [NativeFact]
    public void CompiledGraphicsProgramCreatesPipeline()
    {
        using var device = Open();
        using var shaders = device.Factory.CreateShaders(LoadCompiledProgram());
        using var layout = PipelineLayout(device.Factory, GpuResourceKind.TextureReadOnly);
        using var pipeline = device.Factory.CreateGraphicsPipeline(PipelineDescription(shaders, layout));
        Assert.NotNull(pipeline);
        AssertValidated(device);
    }

    [NativeFact]
    public void GraphicsPipelineRefusesMismatchedCompiledBindings()
    {
        using var device = Open();
        var program = LoadCompiledProgram();
        using var shaders = device.Factory.CreateShaders(program);
        using var layout = PipelineLayout(device.Factory, GpuResourceKind.Sampler);
        var failure = Assert.Throws<ShaderValidationException>(() =>
            device.Factory.CreateGraphicsPipeline(PipelineDescription(shaders, layout)));
        Assert.Equal(ShaderValidationRefusal.BundleLayoutMismatch, failure.Reason);
        Assert.Equal(program.Id, failure.Label);
        Assert.Null(failure.Stage);
        Assert.Equal(0, failure.Set);
        Assert.Equal(0, failure.Binding);

        layout.Dispose();
        var beforeHandles = Assert.Throws<ShaderValidationException>(() =>
            device.Factory.CreateGraphicsPipeline(PipelineDescription(shaders, layout)));
        Assert.Equal(ShaderValidationRefusal.BundleLayoutMismatch, beforeHandles.Reason);

        using var matching = PipelineLayout(device.Factory, GpuResourceKind.TextureReadOnly);
        using var pipeline = device.Factory.CreateGraphicsPipeline(PipelineDescription(shaders, matching));
        AssertValidated(device);
    }

    static IGpuResourceLayout PipelineLayout(IGpuResourceFactory factory, GpuResourceKind first)
        => factory.CreateResourceLayout(new(
            new GpuResourceLayoutElement("Src", first, GpuShaderStages.Fragment),
            new GpuResourceLayoutElement("Samp", GpuResourceKind.Sampler, GpuShaderStages.Fragment)));

    static GpuPipelineDescription PipelineDescription(IGpuShaderSet shaders, IGpuResourceLayout layout)
        => new()
        {
            ShaderSet = shaders,
            ResourceLayouts = [layout],
            VertexLayouts = [],
            Rasterizer = new(GpuFaceCull.None, GpuPolygonFill.Solid, GpuFrontFace.Clockwise, true, false),
            DepthStencil = GpuDepthStencilState.Disabled,
            BlendAttachments = [GpuBlendAttachment.OverrideBlend],
            Outputs = new GpuOutputDescription(null, GpuPixelFormat.R8G8B8A8UNorm),
        };
}

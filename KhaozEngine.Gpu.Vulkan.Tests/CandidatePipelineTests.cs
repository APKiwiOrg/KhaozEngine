using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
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
    [Trait("VulkanFixture", "Required")]
    public void GraphicsPipelineRequiresSameDepthAttachmentUsageAsTextures()
    {
        using var fixture = new CandidateFixture();
        fixture.Invoke(CandidateFixture.Command.AttachmentProfile);
        using var device = Open();
        using var shaders = device.Factory.CreateShaders(LoadCompiledProgram());
        using var layout = PipelineLayout(device.Factory, GpuResourceKind.TextureReadOnly);
        var desc = PipelineDescription(shaders, layout);
        const GpuTextureUsage depth = GpuTextureUsage.DepthStencil;
        const GpuPixelFormat supported = GpuPixelFormat.R32Float;
        const GpuPixelFormat unsupported = GpuPixelFormat.D32FloatS8UInt;

        Assert.Contains(depth, device.Capabilities.GetAttachmentUsages(supported)!);
        using var depthTexture = device.Factory.CreateTexture(new(2, 2, supported, depth));
        desc.Outputs = new(supported, GpuPixelFormat.R8G8B8A8UNorm);
        using var pipeline = device.Factory.CreateGraphicsPipeline(desc);

        Assert.Empty(device.Capabilities.GetAttachmentUsages(unsupported)!);
        var textureRefusal = Assert.Throws<VulkanFeatureException>(() =>
            device.Factory.CreateTexture(new(2, 2, unsupported, depth)));
        Assert.Equal(VulkanFeatureRefusal.CandidateFeatureUnavailable, textureRefusal.Reason);
        Assert.Equal(nameof(IGpuResourceFactory.CreateTexture), textureRefusal.FeatureName);

        desc.Outputs = new(unsupported, GpuPixelFormat.R8G8B8A8UNorm);
        var pipelineRefusal = Assert.Throws<VulkanFeatureException>(() => device.Factory.CreateGraphicsPipeline(desc));
        Assert.Equal(VulkanFeatureRefusal.CandidateFeatureUnavailable, pipelineRefusal.Reason);
        Assert.Equal(nameof(IGpuResourceFactory.CreateGraphicsPipeline), pipelineRefusal.FeatureName);
        AssertValidated(device);
    }

    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public void GraphicsPipelineRefusesMultisamplingOnCapableAdapter()
    {
        using var fixture = new CandidateFixture();
        fixture.Invoke(CandidateFixture.Command.AttachmentProfile);
        using var device = Open();
        using var shaders = device.Factory.CreateShaders(LoadCompiledProgram());
        using var layout = PipelineLayout(device.Factory, GpuResourceKind.TextureReadOnly);
        var desc = PipelineDescription(shaders, layout);
        using var singleSample = device.Factory.CreateGraphicsPipeline(desc);

        desc.Outputs = desc.Outputs.WithSampleCount(4);
        var unsupported = Assert.Throws<VulkanFeatureException>(() => device.Factory.CreateGraphicsPipeline(desc));
        Assert.Equal(VulkanFeatureRefusal.CandidateFeatureUnavailable, unsupported.Reason);
        Assert.Equal("Multisampling", unsupported.FeatureName);

        desc.Outputs = desc.Outputs.WithSampleCount(3);
        var malformed = Assert.Throws<ArgumentOutOfRangeException>(() => device.Factory.CreateGraphicsPipeline(desc));
        Assert.Equal("sampleCount", malformed.ParamName);
        Assert.Equal(3u, malformed.ActualValue);

        shaders.Dispose();
        desc.Outputs = desc.Outputs.WithSampleCount(4);
        var beforeNative = Assert.Throws<VulkanFeatureException>(() => device.Factory.CreateGraphicsPipeline(desc));
        Assert.Equal(VulkanFeatureRefusal.CandidateFeatureUnavailable, beforeNative.Reason);
        Assert.Equal("Multisampling", beforeNative.FeatureName);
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

    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public void GraphicsPipelineReportsStageResourceLimit()
    {
        using var fixture = new CandidateFixture();
        fixture.Invoke(CandidateFixture.Command.LimitPipelineDescriptors);
        using var device = Open();
        using var shaders = device.Factory.CreateShaders(LoadCompiledProgram());
        using var layout = PipelineLayout(device.Factory, GpuResourceKind.TextureReadOnly);
        var desc = PipelineDescription(shaders, layout);
        using var atLimit = device.Factory.CreateGraphicsPipeline(desc);

        desc.Outputs = new(null, GpuPixelFormat.R8G8B8A8UNorm, GpuPixelFormat.R8G8B8A8UNorm);
        desc.BlendAttachments = [GpuBlendAttachment.OverrideBlend, GpuBlendAttachment.OverrideBlend];
        var failure = Assert.Throws<VulkanDescriptorLimitException>(() => device.Factory.CreateGraphicsPipeline(desc));
        Assert.Equal(VulkanDescriptorLimitRefusal.PipelineDescriptorLimitExceeded, failure.Reason);
        Assert.Equal("maxPerStageResources", failure.LimitName);
        Assert.Equal(GpuShaderStages.Fragment, failure.Stage);
        Assert.Equal(3, failure.RequestedCount);
        Assert.Equal(2u, failure.Limit);
        AssertValidated(device);
    }

    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public void GraphicsPipelineReportsColorAttachmentBlendFormat()
    {
        using var fixture = new CandidateFixture();
        fixture.Invoke(CandidateFixture.Command.DisableBgra8Blending);
        using var device = Open();
        using var shaders = device.Factory.CreateShaders(LoadCompiledProgram());
        using var layout = PipelineLayout(device.Factory, GpuResourceKind.TextureReadOnly);
        var desc = PipelineDescription(shaders, layout);
        desc.Outputs = new(null, GpuPixelFormat.B8G8R8A8UNorm);
        desc.BlendAttachments = [GpuBlendAttachment.AlphaBlend];
        var failure = Assert.Throws<VulkanFeatureException>(() => device.Factory.CreateGraphicsPipeline(desc));
        Assert.Equal(VulkanFeatureRefusal.ColorAttachmentBlendUnsupported, failure.Reason);
        Assert.Equal("VK_FORMAT_FEATURE_COLOR_ATTACHMENT_BLEND_BIT", failure.FeatureName);
        Assert.Equal(GpuPixelFormat.B8G8R8A8UNorm, failure.Format);
        Assert.Equal(0, failure.AttachmentIndex);

        desc.BlendAttachments = [GpuBlendAttachment.OverrideBlend];
        using var noBlend = device.Factory.CreateGraphicsPipeline(desc);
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

using System;
using System.IO;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    [NativeTheory]
    [InlineData(false, ShaderValidationRefusal.VertexInputMissing)]
    [InlineData(true, ShaderValidationRefusal.VertexInputTypeMismatch)]
    public void VertexLayoutMatchesCompiledInputLocations(bool integer, ShaderValidationRefusal reason)
    {
        using var device = Open();
        var factory = device.Factory;
        var geometry = GeometryProgram();
        using var shaders = factory.CreateShaders(integer ? IntegerGeometryProgram(geometry) : geometry);
        var desc = GeometryPipelineDescription(shaders);
        if (!integer)
            desc.VertexLayouts = desc.VertexLayouts[..1];

        var refusal = Assert.Throws<ShaderValidationException>(() => factory.CreateGraphicsPipeline(desc));
        Assert.Equal(reason, refusal.Reason);
        Assert.Equal("draw-geometry", refusal.Label);
        Assert.Equal(GpuShaderStages.Vertex, refusal.Stage);
        Assert.Equal(2, refusal.Location);

        using var control = CreateGeometryPipeline(factory);
        AssertValidated(device);
    }

    static GpuShaderProgram IntegerGeometryProgram(GpuShaderProgram geometry)
    {
        // Preserve the native pipeline refusal for a vertex input the bundle builder rejects.
        var bytes = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "draw-geometry-integer.vert.spv"));
        var vertex = new GpuShaderStageCode(geometry.Vertex.EntryPoint, bytes, "", "");
        return new GpuShaderProgram(geometry.Id, "integer", geometry.VertexPreciseMath, vertex, geometry.Fragment, geometry.Bindings);
    }

    [NativeTheory]
    [Trait("VulkanFixture", "Required")]
    [InlineData(false)]
    [InlineData(true)]
    public void UnusedVertexLayoutStreamDoesNotRequireABuffer(bool sameStream)
    {
        using var fixture = new CandidateFixture();
        fixture.Invoke(CandidateFixture.Command.VertexLayoutProfile);
        using var device = Open();
        var factory = device.Factory;
        using var mesh = new IndexedDrawBuffers(device, GpuIndexFormat.UInt16);
        using var shaders = factory.CreateShaders(GeometryProgram());
        var desc = GeometryPipelineDescription(shaders);
        var unused = new GpuVertexElement("unused", GpuVertexElementFormat.Float1);
        if (sameStream)
            desc.VertexLayouts[1] = new(InstanceBytes, 1, [.. desc.VertexLayouts[1].Elements, unused]);
        else
            desc.VertexLayouts = [.. desc.VertexLayouts, new(4, 0, [unused])];
        using var pipeline = factory.CreateGraphicsPipeline(desc);
        using var output = factory.CreateTexture(new(4, 2, DrawFormat, GpuTextureUsage.RenderTarget));
        using var frame = factory.CreateFramebuffer(null, output);
        using var commands = factory.CreateCommandList();

        commands.Begin();
        commands.SetFramebuffer(frame);
        commands.SetPipeline(pipeline);
        mesh.BindVertices(commands);
        mesh.BindIndex(commands);
        mesh.Draw(commands);
        commands.End();
        device.Submit(commands);

        AssertGeometryPixels(device, output);
        AssertValidated(device);
    }

    [NativeFact]
    public void IndexedDrawRefusesAnInstanceWindowPastItsStream()
    {
        using var device = Open();
        var factory = device.Factory;
        using var mesh = new IndexedDrawBuffers(device, GpuIndexFormat.UInt16);
        using var pipeline = CreateGeometryPipeline(factory);
        using var shortStream = factory.CreateBuffer(new(3 * InstanceBytes, GpuBufferUsage.VertexBuffer));
        using var output = factory.CreateTexture(new(4, 2, DrawFormat, GpuTextureUsage.RenderTarget));
        using var frame = factory.CreateFramebuffer(null, output);
        using var commands = factory.CreateCommandList();

        commands.Begin();
        commands.SetFramebuffer(frame);
        commands.SetPipeline(pipeline);
        mesh.BindVertices(commands);
        mesh.BindIndex(commands);
        commands.SetVertexBuffer(1, shortStream, InstanceBytes);
        var refusal = Assert.Throws<GpuRecordingStateException>(() => mesh.Draw(commands));
        AssertFetchRefusal(refusal, nameof(IGpuCommandList.DrawIndexed), 1);

        mesh.BindVertices(commands);
        mesh.Draw(commands);
        commands.End();
        device.Submit(commands);
        AssertGeometryPixels(device, output);
        AssertValidated(device);
    }

    [NativeFact]
    public void DrawRefusesAVertexWindowPastItsStream()
    {
        using var device = Open();
        var factory = device.Factory;
        using var shaders = factory.CreateShaders(GeometryProgram());
        var desc = GeometryPipelineDescription(shaders);
        desc.VertexLayouts =
        [
            new(VertexBytes, 0, [new("position", GpuVertexElementFormat.Float3)]),
            new(VertexBytes, 0, [new("tint", GpuVertexElementFormat.Float3)]),
            desc.VertexLayouts[1],
        ];
        using var pipeline = factory.CreateGraphicsPipeline(desc);
        using var positionsAndTints = factory.CreateBuffer(new(4 * VertexBytes, GpuBufferUsage.VertexBuffer));
        using var shortStream = factory.CreateBuffer(new(3 * VertexBytes, GpuBufferUsage.VertexBuffer));
        using var instances = factory.CreateBuffer(new(2 * InstanceBytes, GpuBufferUsage.VertexBuffer));
        using var output = factory.CreateTexture(new(2, 2, DrawFormat, GpuTextureUsage.RenderTarget));
        using var frame = factory.CreateFramebuffer(null, output);
        using var commands = factory.CreateCommandList();

        commands.Begin();
        commands.UpdateBuffer<GeometryVertex>(positionsAndTints, VertexBytes,
            [new(-1, -1), new(3, -1), new(-1, 3)]);
        commands.UpdateBuffer<Vector4>(instances, InstanceBytes, [new(0, 1, 0, 0)]);
        commands.SetFramebuffer(frame);
        commands.SetPipeline(pipeline);
        commands.SetVertexBuffer(0, positionsAndTints);
        commands.SetVertexBuffer(1, shortStream, 12);
        commands.SetVertexBuffer(2, instances);
        var refusal = Assert.Throws<GpuRecordingStateException>(() => commands.Draw(3, 1, 1, 1));
        AssertFetchRefusal(refusal, nameof(IGpuCommandList.Draw), 1);

        commands.SetVertexBuffer(1, positionsAndTints, 12);
        commands.Draw(3, 1, 1, 1);
        commands.End();
        device.Submit(commands);
        Assert.Equal(new byte[] { 255, 0, 0, 255, 255, 0, 0, 255, 255, 0, 0, 255, 255, 0, 0, 255 },
            GpuReadback.ToRgba(device, output, 2, 2));
        AssertValidated(device);
    }

    [NativeTheory]
    [Trait("VulkanFixture", "Required")]
    [InlineData(36u, "minVertexInputBindingStrideAlignment")]
    [InlineData(16u, "vertexAttributeAccessBeyondStride")]
    public void VertexLayoutRefusalNamesThePortabilityRule(uint stride, string feature)
    {
        using var fixture = new CandidateFixture();
        fixture.Invoke(CandidateFixture.Command.VertexLayoutProfile);
        using var device = Open();
        var factory = device.Factory;
        using var shaders = factory.CreateShaders(GeometryProgram());
        var desc = GeometryPipelineDescription(shaders);
        using var control = factory.CreateGraphicsPipeline(desc);
        desc.VertexLayouts[0] = new(stride, 0, desc.VertexLayouts[0].Elements);

        var refusal = Assert.Throws<VulkanFeatureException>(() => factory.CreateGraphicsPipeline(desc));
        Assert.Equal(VulkanFeatureRefusal.CandidateFeatureUnavailable, refusal.Reason);
        Assert.Equal(feature, refusal.FeatureName);
        AssertValidated(device);
    }

    static void AssertFetchRefusal(GpuRecordingStateException refusal, string command, uint slot)
    {
        Assert.Equal(GpuRecordingStateRefusal.VertexFetchOutOfRange, refusal.Reason);
        Assert.Equal(GpuBackendKind.VulkanNative, refusal.Backend);
        Assert.Equal(command, refusal.Command);
        Assert.Equal(slot, refusal.Slot);
    }
}

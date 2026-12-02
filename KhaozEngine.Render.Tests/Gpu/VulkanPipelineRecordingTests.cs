using System;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class VulkanPipelineRecordingTests
{
    [Theory]
    [InlineData(33u, 16u, 8u, "groupCountX", 33u)]
    [InlineData(32u, 17u, 8u, "groupCountY", 17u)]
    [InlineData(32u, 16u, 9u, "groupCountZ", 9u)]
    public void DispatchRefusesOverLimitCountsWithoutEndingThePass(uint x, uint y, uint z, string axis, uint rejected)
    {
        var fixture = new VulkanResourceFixture { DispatchLimits = new GpuDispatchLimits(32, 16, 8) };
        using var colour = fixture.Factory.CreateTexture(
            VulkanResourceFixture.Texture(64, 64, GpuTextureUsage.RenderTarget));
        using var target = fixture.Factory.CreateFramebuffer(null, colour);
        using var graphics = VulkanPipelineFixtures.Graphics(fixture);
        using var compute = VulkanPipelineFixtures.Compute(fixture);
        using var list = fixture.CreateList();

        list.Begin();
        list.SetFramebuffer(target);
        list.SetPipeline(graphics);
        list.SetComputePipeline(compute);
        list.Draw(3);
        Assert.True(list.Rendering.IsRendering);
        fixture.Trace.Clear();

        var refusal = Assert.Throws<ArgumentOutOfRangeException>(() => list.Dispatch(x, y, z));
        Assert.Equal(axis, refusal.ParamName);
        Assert.Equal(rejected, refusal.ActualValue);
        Assert.Empty(fixture.Trace);
        Assert.True(list.Rendering.IsRendering);

        list.Dispatch(32, 0, 8);
        Assert.Equal((32u, 0u, 8u), fixture.DrawEmitter.LastDispatch);
        Assert.False(list.Rendering.IsRendering);
        list.End();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ANullPipelineBindIsRefusedBeforeSpendingAnything(bool compute)
    {
        // Regression for https://github.com/APKiwiOrg/KhaozEngine/issues/1808
        var fixture = new VulkanResourceFixture();
        using var colour = fixture.Factory.CreateTexture(
            VulkanResourceFixture.Texture(64, 64, GpuTextureUsage.RenderTarget));
        using var target = fixture.Factory.CreateFramebuffer(null, colour);
        using var graphics = VulkanPipelineFixtures.Graphics(fixture);
        using var kernel = VulkanPipelineFixtures.Compute(fixture);
        using var list = fixture.CreateList();

        list.Begin();
        list.SetFramebuffer(target);
        if (compute) list.SetComputePipeline(kernel);
        else list.SetPipeline(graphics);
        fixture.Trace.Clear();

        Action bindNull = compute ? () => list.SetComputePipeline(null!) : () => list.SetPipeline(null!);
        var refusal = Assert.Throws<ArgumentNullException>(bindNull);
        Assert.Equal("p", refusal.ParamName);
        Assert.Empty(fixture.Trace);
        Assert.False(list.Rendering.IsRendering);
        Assert.Empty(fixture.RenderApi.Begins);

        if (compute) list.Dispatch(1, 1, 1);
        else list.Draw(3);
        Assert.NotEmpty(fixture.Trace);
        list.End();
    }

    [Theory]
    [InlineData("Draw")]
    [InlineData("DrawSingle")]
    [InlineData("DrawIndexed")]
    [InlineData("Dispatch")]
    public void ACommandRequiresItsOwnPipelineInThisRecordingBeforeSpendingAnything(string command)
    {
        // Regression for https://github.com/APKiwiOrg/KhaozEngine/issues/1690
        var fixture = new VulkanResourceFixture();
        using var colour = fixture.Factory.CreateTexture(
            VulkanResourceFixture.Texture(64, 64, GpuTextureUsage.RenderTarget));
        using var target = fixture.Factory.CreateFramebuffer(null, colour);
        using var indices = fixture.Factory.CreateBuffer(
            VulkanResourceFixture.Buffer(64, GpuBufferUsage.IndexBuffer));
        using var graphics = VulkanPipelineFixtures.Graphics(fixture);
        using var compute = VulkanPipelineFixtures.Compute(fixture);
        using var list = fixture.CreateList();
        bool dispatch = command == "Dispatch";
        Action issue = command switch
        {
            "DrawSingle" => () => list.Draw(3),
            "DrawIndexed" => () => list.DrawIndexed(3, 2, 0, 0, 0),
            "Dispatch" => () => list.Dispatch(1, 1, 1),
            _ => () => list.Draw(3, 2, 0, 0),
        };

        list.Begin();
        if (dispatch) list.SetPipeline(graphics);
        else list.SetComputePipeline(compute);
        list.SetFramebuffer(target);
        list.SetIndexBuffer(indices, GpuIndexFormat.UInt16);
        Color owed = new(0.2f, 0.4f, 0.6f, 1);
        list.ClearColorTarget(0, owed);
        fixture.Trace.Clear();

        var refusal = Assert.Throws<GpuRecordingStateException>(issue);
        var reason = dispatch ? GpuRecordingStateRefusal.ComputePipelineNotBound : GpuRecordingStateRefusal.GraphicsPipelineNotBound;
        Assert.Equal(reason, refusal.Reason);
        Assert.Equal(GpuBackendKind.VulkanNative, refusal.Backend);
        Assert.Equal(command == "DrawSingle" ? "Draw" : command, refusal.Command);
        Assert.Empty(fixture.Trace);
        Assert.False(list.Rendering.IsRendering);
        Assert.Empty(fixture.RenderApi.Begins);

        if (dispatch) list.SetComputePipeline(compute);
        else list.SetPipeline(graphics);
        issue();
        var pass = Assert.Single(fixture.RenderApi.Begins);
        Assert.Equal(owed, pass.Colour[0].ClearValue);
        Assert.Equal(KhaozEngine.Gpu.Vulkan.Internal.VulkanLoadOp.Clear, pass.Colour[0].LoadOp);
        Assert.Contains(fixture.Trace, entry => entry.StartsWith(dispatch ? "Dispatch" : "Draw", StringComparison.Ordinal));
        using var nextTarget = fixture.Factory.CreateFramebuffer(null, colour);
        list.SetFramebuffer(nextTarget);
        list.Dispatch(1, 1, 1);
        issue();
        list.End();

        list.Begin();
        list.SetFramebuffer(target);
        list.SetIndexBuffer(indices, GpuIndexFormat.UInt16);
        var next = Assert.Throws<GpuRecordingStateException>(issue);
        Assert.Equal(reason, next.Reason);
        Assert.Equal(refusal.Backend, next.Backend);
        Assert.Equal(refusal.Command, next.Command);
        list.End();
    }
}

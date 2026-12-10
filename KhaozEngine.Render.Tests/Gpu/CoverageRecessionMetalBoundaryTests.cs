using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D.Diagnostics;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Gpu;

public sealed class CoverageRecessionMetalBoundaryTests(ITestOutputHelper output)
{
    [GpuTheory]
    [InlineData("draw")]
    [InlineData("copy")]
    [InlineData("mipmap")]
    [InlineData("rebind")]
    [InlineData("end")]
    public void Native_recording_attributes_the_last_clear_to_its_consumer(string consumer)
    {
        if (!MetalDormancy.NativeDeviceAvailable(output)) return;
        using var device = MetalTestProvider.CreateHeadless();
        var factory = device.Factory;
        var description = new GpuTextureDescription(4, 4, GpuPixelFormat.R8G8B8A8UNorm,
            GpuTextureUsage.RenderTarget | GpuTextureUsage.GenerateMipmaps, mipLevels: 2);
        using var colour = factory.CreateTexture(description);
        using var replacement = factory.CreateTexture(description);
        using var depth = factory.CreateTexture(GpuTextureDescription.Texture2D(4, 4, GpuPixelFormat.D32FloatS8UInt, GpuTextureUsage.DepthStencil));
        using var framebuffer = factory.CreateFramebuffer(depth, colour);
        using var replacementFramebuffer = factory.CreateFramebuffer(null, replacement);
        using var shaders = factory.CreateShaders(GpuShaderBundle.FromAssembly(typeof(CoverageRecessionMetalBoundaryTests).Assembly).Get("msaa-solid"));
        using var pipeline = factory.CreateGraphicsPipeline(new GpuPipelineDescription
        {
            ShaderSet = shaders,
            ResourceLayouts = [],
            VertexLayouts = [],
            Outputs = framebuffer.Outputs,
            BlendAttachments = [GpuBlendAttachment.OverrideBlend],
            DepthStencil = GpuDepthStencilState.Disabled,
            Rasterizer = new(GpuFaceCull.None, GpuPolygonFill.Solid, GpuFrontFace.Clockwise, false, false),
            Topology = GpuPrimitiveTopology.TriangleList,
        });
        using var commands = new CommandTallyGpuCommandList(factory.CreateCommandList());
        int scope = 0;
        var observed = new CoverageRecessionDeferredClears(() => scope);
        commands.ClearObserver = attachment => observed.Cleared(commands.Inner, attachment);
        commands.CommandCompletedObserver = () => observed.Observe(commands.Inner);

        observed.Discover();
        commands.Begin();
        Record();
        observed.Freeze(1);
        commands.Begin();
        observed.BeginFrame(commands.Inner, 0);
        Record();
        device.Submit(commands.Inner);
        device.WaitForIdle();

        Assert.True(observed.Available(0));
        int consumingScope = consumer == "end" ? -1 : 4;
        var consumptions = observed.For(0).ToArray();
        Assert.Equal(2, consumptions.Length);
        Assert.Contains(new CoverageRecessionDeferredClears.Consumption(new(2, 1, 0), consumingScope), consumptions);
        Assert.Contains(new CoverageRecessionDeferredClears.Consumption(new(3, 2, -1), consumingScope), consumptions);

        void Record()
        {
            commands.SetFramebuffer(framebuffer);
            scope = 0;
            commands.ClearColorTarget(0, Color.Black);
            scope = 1;
            commands.ClearColorTarget(0, Color.White);
            scope = 2;
            commands.ClearDepthStencil(1f);
            scope = 3;
            var refusal = Assert.Throws<GpuRecordingStateException>(() => commands.Draw(3));
            Assert.Equal(GpuRecordingStateRefusal.GraphicsPipelineNotBound, refusal.Reason);
            observed.Observe(commands.Inner);
            scope = 4;
            if (consumer == "copy") commands.CopyTexture(colour, replacement);
            else if (consumer == "mipmap") commands.GenerateMipmaps(colour);
            else if (consumer == "rebind") commands.SetFramebuffer(replacementFramebuffer);
            else if (consumer == "draw")
            {
                commands.SetPipeline(pipeline);
                commands.Draw(3);
            }
            scope = -1;
            commands.End();
            observed.Observe(commands.Inner);
        }
    }

    [Theory]
    [InlineData("setup.writer", "mesh.reader", false, "draw")]
    [InlineData("unrelated.A", "unrelated.B", true, "draw")]
    [InlineData("setup.writer", "mesh.reader", false, "failed-draw")]
    [InlineData("setup.writer", "transfer.reader", false, "copy")]
    [InlineData("setup.writer", "target.reader", false, "rebind")]
    [InlineData("setup.writer", "mesh.reader", false, "resolve-then-draw")]
    [InlineData("setup.writer", "unused.reader", false, "end")]
    public void Later_native_consumption_reports_clears_from_prior_logical_scopes(string writer, string reader, bool overwrite, string consumer)
    {
        using var harness = new MetalRingHarness();
        var render = new FakeMetalRenderCalls();
        var counter = new MetalTimestampTestNative { Raw = Enumerable.Range(0, 16).Select(i => 150ul + (ulong)i * 10).ToArray() };
        using var native = harness.NewList(new object(), render: render, timestampTimeline: harness.Timeline);
        using var commands = new CommandTallyGpuCommandList(native);
        using var target = new RecordedFramebuffer(depth: true);
        using var replacementTarget = new RecordedFramebuffer(depth: true);
        using var copySource = harness.NewTexture(GpuTextureDescription.Texture2D(4, 4, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
        using var copyTarget = harness.NewTexture(GpuTextureDescription.Texture2D(4, 4, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
        using var resolveSource = harness.NewTexture(new GpuTextureDescription(4, 4, GpuPixelFormat.R8G8B8A8UNorm,
            GpuTextureUsage.RenderTarget, sampleCount: 4));
        using var pipeline = Pipeline(harness, target.Outputs);
        using var pool = new MetalTimestampPool(new MetalTimestampApi(counter), harness.Timeline, harness.Liveness, 16);
        var timer = new CoverageRecessionPassTiming(new Dictionary<IGpuComputePipeline, int>());
        timer.AttachCommands(commands);
        var source = new RenderPassKey(writer);
        var replacement = new RenderPassKey("replacement", 7);
        var depth = new RenderPassKey("depth.writer");
        var draw = new RenderPassKey(reader);
        var group = new RenderPassKey("parent");
        var before = new RenderPassKey("intervening.work");

        native.Begin(); commands.SetFramebuffer(target); commands.SetPipeline(pipeline);
        timer.Discover(); Record(); timer.Complete(); native.End(); timer.CompleteNativeEnd(native); timer.Freeze(1);
        native.Begin(); commands.SetFramebuffer(target); commands.SetPipeline(pipeline);
        native.BeginTimestamps(pool, timer.MarkerCount); native.WriteTimestamp(pool, 0);
        timer.BeginFrame(native, pool, 0); Record(); timer.Complete();
        native.FinishTimestampsOnEnd(pool, timer.MarkerCount - 1); native.End(); timer.CompleteNativeEnd(native);
        using var fence = harness.Timeline.CreateFence(); fence.Arm(1); harness.Event.Completed = 1;
        var ticks = new ulong[timer.MarkerCount];
        Assert.Equal(GpuTimestampStatus.Ready, pool.TryResolve(fence, ticks, out double period));
        var samples = timer.Resolve(0, ticks, period);
        var expectedConsumer = consumer switch
        {
            "end" => new RenderPassKey("frame.finalization-or-unscoped"),
            "resolve-then-draw" => before,
            _ => draw,
        };
        var consumed = consumer == "end" ? timer.UnscopedDeferredClears(0)
            : Assert.Single(samples, p => p.Pass == expectedConsumer).AbsorbedDeferredClears;
        Assert.Equal(2, consumed.Length);
        Assert.Contains(consumed, c => c.Source == (overwrite ? replacement : source) && c.Attachment == "colour[0]" && c.ConsumedBy == expectedConsumer);
        Assert.Contains(consumed, c => c.Source == depth && c.Attachment == "depth/stencil" && c.ConsumedBy == expectedConsumer);
        var colour = Assert.Single(consumed, c => c.Attachment == "colour[0]");
        Assert.Equal(Assert.Single(samples, p => p.Pass == (overwrite ? replacement : source)).BeginMarker, colour.SourceBeginMarker);
        Assert.Equal(consumer == "end" ? 0 : 2, Assert.Single(samples, p => p.Pass == group).AbsorbedDeferredClears.Length);
        Assert.All(samples, p => Assert.True(p.MetalClearAttributionAvailable));
        Assert.Empty(Assert.Single(samples, p => p.Pass == source).AbsorbedDeferredClears);
        if (consumer == "failed-draw")
            Assert.Empty(Assert.Single(samples, p => p.Pass == before).AbsorbedDeferredClears);
        if (consumer == "resolve-then-draw")
            Assert.Empty(Assert.Single(samples, p => p.Pass == draw).AbsorbedDeferredClears);

        void Record()
        {
            timer.BeginPass(commands, group);
            timer.BeginPass(commands, source); commands.ClearColorTarget(0, Color.Black); timer.EndPass(commands, source);
            if (overwrite)
            {
                timer.BeginPass(commands, replacement); commands.ClearColorTarget(0, Color.White); timer.EndPass(commands, replacement);
            }
            timer.BeginPass(commands, depth); commands.ClearDepthStencil(1); timer.EndPass(commands, depth);
            Assert.True(native.Passes.HasPendingClears);
            if (consumer is "failed-draw" or "resolve-then-draw")
            {
                timer.BeginPass(commands, before);
                if (consumer == "failed-draw") { render.NextCreateFails = true; commands.Draw(3); }
                else commands.ResolveTexture(resolveSource, copyTarget);
                timer.EndPass(commands, before);
                Assert.Equal(consumer == "failed-draw", native.Passes.HasPendingClears);
            }
            timer.BeginPass(commands, draw);
            if (consumer == "copy") commands.CopyTexture(copySource, copyTarget);
            else if (consumer == "rebind") commands.SetFramebuffer(replacementTarget);
            else if (consumer != "end") commands.Draw(3);
            timer.EndPass(commands, draw);
            Assert.Equal(consumer == "end", native.Passes.HasPendingClears);
            timer.EndPass(commands, group);
        }
    }

    internal static MetalGraphicsPipeline Pipeline(MetalRingHarness harness, GpuOutputDescription outputs)
    {
        var table = MetalShaderIndexTable.FromEntries([], "clear-attribution");
        var shaders = new MetalShaderSet(harness.Liveness,
            [new(MetalShaderStage.Vertex, default, default), new(MetalShaderStage.Fragment, default, default)], table);
        var description = new GpuPipelineDescription
        {
            ShaderSet = shaders,
            ResourceLayouts = [],
            VertexLayouts = [],
            Outputs = outputs,
            BlendAttachments = [GpuBlendAttachment.OverrideBlend],
            DepthStencil = GpuDepthStencilState.Disabled,
            Rasterizer = new(GpuFaceCull.None, GpuPolygonFill.Solid, GpuFrontFace.Clockwise, false, false),
            Topology = GpuPrimitiveTopology.TriangleList,
        };
        return new(harness.Liveness, MetalGraphicsPipelinePlan.Build(harness.Liveness, description), default, default);
    }
}

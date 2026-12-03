using System;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

// #1839: an optional Fine creation failure must leave a working Display resolve.
public sealed class TemporalDetailFallbackTests
{
    public enum CreationPoint
    {
        Pair, Scratch, ResolvePipeline, ReadSet, StoreLayout, StoreShader, StorePipeline, StoreReadiness,
        StoreSet, StoreTarget, PairAfterResize,
    }
    public enum RetryPoint { Resize, DisplayRequested, ResolveStopped }

    [Theory]
    [InlineData(CreationPoint.Pair)]
    [InlineData(CreationPoint.Scratch)]
    [InlineData(CreationPoint.ResolvePipeline)]
    [InlineData(CreationPoint.ReadSet)]   // after the pass's pipelines and its first set exist
    [InlineData(CreationPoint.StoreLayout)]
    [InlineData(CreationPoint.StoreShader)]
    [InlineData(CreationPoint.StorePipeline)]   // Quality's depth draw that also stores visibility
    [InlineData(CreationPoint.StoreReadiness)]
    [InlineData(CreationPoint.StoreSet)]
    [InlineData(CreationPoint.StoreTarget)]   // the second write index's store target, after the first exists
    [InlineData(CreationPoint.PairAfterResize)]
    public void A_refusal_renders_with_display_history_and_holds_the_generation(CreationPoint point)
    {
        using var rig = FineRig();
        Assert.Equal(TemporalHistoryDetailFallback.None, rig.Scene.TemporalHistoryDetailFallback);
        var failure = new InvalidOperationException("planned fine history creation failure");
        int width = HeadlessSceneRig.Width;
        rig.Factory.TextureCreationFailure = d => point switch
        {
            CreationPoint.Pair or CreationPoint.PairAfterResize when IsFinePair(d, width)
                && (point == CreationPoint.Pair || width != HeadlessSceneRig.Width) => failure,
            // Quality keeps the R8 visibility targets at the smaller internal size.
            CreationPoint.Scratch when IsDisplayTexture(d, TemporalFormats.DetailClassification) => failure,
            _ => null,
        };
        rig.Factory.ResourceLayoutCreationFailure = d => point == CreationPoint.StoreLayout && IsStoreLayout(d) ? failure : null;
        rig.Factory.CompiledShaderCreationFailure = p => point == CreationPoint.StoreShader && IsStoreProgram(p) ? failure : null;
        rig.Factory.ResourceSetCreationFailure = d =>
            (point == CreationPoint.ReadSet && IsFineReadSet(d)) || (point == CreationPoint.StoreSet && IsStoreSet(d)) ? failure : null;
        int storeTargets = 0;
        GpuPipelineDescription? storeProgram = null;
        rig.Factory.PipelineCreationFailure = d =>
        {
            if (IsStore(d.Outputs.Colour))
            {
                storeProgram = d;
                return point == CreationPoint.StorePipeline ? failure : null;
            }
            return point == CreationPoint.ResolvePipeline && d.Outputs.Colour.Length == TemporalDetailMath.ResolveAttachments
                ? failure : null;
        };
        rig.Factory.PipelineReadinessFailure = d => point == CreationPoint.StoreReadiness && IsStore(d.Outputs.Colour) ? failure : null;
        rig.Factory.FramebufferCreationFailure = colour =>
            point == CreationPoint.StoreTarget && IsStore(Formats(colour)) && ++storeTargets == 2 ? failure : null;

        if (point == CreationPoint.PairAfterResize)
        {
            rig.Frame();
            Assert.Equal(TemporalHistoryDetail.Fine, rig.Scene.TemporalHistoryDetailInEffect);
            width += 8;
        }
        using var capture = new RecordingGpuCommandList(new NullGpuCommandList()) { Steps = [] };
        rig.Frame(width, HeadlessSceneRig.Height, commands: capture);
        AssertFallback(rig.Scene);
        var submitted = capture.Steps!.Select(s => (s.Pipeline as FakePipeline)?.Request?.Program?.Id).ToArray();
        Assert.Contains(submitted, id => id is "temporal.resolve" or "temporal.accumulate");
        Assert.DoesNotContain(submitted, id => id?.StartsWith("temporal.detail-", StringComparison.Ordinal) == true
            || id == "temporal.depth-visibility-store");
        var history = rig.Scene.TemporalHistory;
        Assert.True(history.TargetsAllocated);
        int generation = history.TargetGeneration;

        rig.Factory.TextureCreationFailure = null;
        var retry = new OutOfMemoryException("unexpected folded store retry");
        rig.Factory.ResourceLayoutCreationFailure = d => IsStoreLayout(d) ? retry : null;
        rig.Factory.CompiledShaderCreationFailure = p => IsStoreProgram(p) ? retry : null;
        rig.Factory.PipelineCreationFailure = d => IsStore(d.Outputs.Colour) ? retry : null;
        rig.Factory.ResourceSetCreationFailure = d => IsStoreSet(d) ? retry : null;
        rig.Factory.FramebufferCreationFailure = colour => IsStore(Formats(colour)) ? retry : null;
        if (point == CreationPoint.PairAfterResize)
            Assert.Contains(rig.Factory.Pipelines, p => IsStorePipeline(p) && !p.Disposed);
        for (int frame = 0; frame < 2; frame++)
        {
            rig.Frame(width, HeadlessSceneRig.Height);
            AssertFallback(rig.Scene);
            Assert.Equal(generation, history.TargetGeneration);
            Assert.True(history.IsValid);
        }

        // A budget refusal is reported as itself and is no retry point: when it lifts, the hold still stands.
        long budget = rig.Scene.Post.Temporal.HistoryDetailPixelLimit;
        rig.Scene.Post.Temporal.HistoryDetailPixelLimit = 0;
        rig.Frame(width, HeadlessSceneRig.Height);
        Assert.Equal(TemporalHistoryDetailFallback.PixelBudget, rig.Scene.TemporalHistoryDetailFallback);
        rig.Scene.Post.Temporal.HistoryDetailPixelLimit = budget;
        rig.Frame(width, HeadlessSceneRig.Height);
        AssertFallback(rig.Scene);
        Assert.Equal(generation, history.TargetGeneration);
        if (point is CreationPoint.StorePipeline or CreationPoint.StoreReadiness or CreationPoint.StoreSet
            or CreationPoint.StoreTarget or CreationPoint.PairAfterResize)
        {
            var program = Assert.IsType<GpuPipelineDescription>(storeProgram);
            Assert.True(Assert.IsType<FakeResourceLayout>(program.ResourceLayouts[0]).Disposed);
            Assert.True(Assert.IsType<FakeShaderSet>(program.ShaderSet).Disposed);
        }
        Assert.DoesNotContain(rig.Factory.Pipelines, p => IsStorePipeline(p) && !p.Disposed);
        Assert.DoesNotContain(rig.Factory.Framebuffers, f => !f.Disposed && IsStore(Formats(f.Colour)));
        Assert.Equal(0, rig.Factory.LiveSetsNamingAFreedTexture);
    }

    [Theory]
    [InlineData(RetryPoint.Resize)]
    [InlineData(RetryPoint.DisplayRequested)]
    [InlineData(RetryPoint.ResolveStopped)]
    public void A_retry_point_lets_fine_history_return(RetryPoint point)
    {
        using var rig = FineRig();
        rig.Factory.TextureCreationFailure = static d =>
            IsFinePair(d) ? new InvalidOperationException("planned fine pair creation failure") : null;
        rig.Frame();
        AssertFallback(rig.Scene);
        rig.Factory.TextureCreationFailure = null;

        switch (point)
        {
            case RetryPoint.Resize:
                rig.Frame(HeadlessSceneRig.Width + 8, HeadlessSceneRig.Height);
                break;
            case RetryPoint.DisplayRequested:
                rig.Scene.Post.Temporal.HistoryDetail = TemporalHistoryDetail.Display;
                rig.Frame();
                Assert.Equal(TemporalHistoryDetailFallback.None, rig.Scene.TemporalHistoryDetailFallback);
                rig.Scene.Post.Temporal.HistoryDetail = TemporalHistoryDetail.Fine;
                rig.Frame();
                break;
            case RetryPoint.ResolveStopped:
                rig.Scene.Post.Quality.AntiAliasing = AntiAliasing.Off;
                rig.Frame();
                Assert.Equal(TemporalHistoryDetailFallback.NoResolve, rig.Scene.TemporalHistoryDetailFallback);
                rig.Scene.Post.Quality.AntiAliasing = AntiAliasing.Temporal;
                rig.Frame();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(point));
        }

        Assert.Equal(TemporalHistoryDetail.Fine, rig.Scene.TemporalHistoryDetailInEffect);
        Assert.Equal(TemporalHistoryDetailFallback.None, rig.Scene.TemporalHistoryDetailFallback);
        Assert.NotNull(rig.Scene.TemporalHistory.DetailStore);
    }

    [Fact]
    public void A_display_history_creation_failure_still_throws_in_a_fine_frame()
    {
        using var rig = FineRig();
        var failure = new InvalidOperationException("planned display history creation failure");
        rig.Factory.TextureCreationFailure = d => IsDisplayTexture(d, TemporalFormats.HistoryColor) ? failure : null;
        Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => rig.Frame()));
    }

    [Theory]
    [InlineData(CreationPoint.Pair)]
    [InlineData(CreationPoint.StoreShader)]
    public void A_fine_creation_out_of_memory_exception_still_throws(CreationPoint point)
    {
        using var rig = FineRig();
        var failure = new OutOfMemoryException("planned fine pair creation failure");
        rig.Factory.TextureCreationFailure = d => point == CreationPoint.Pair && IsFinePair(d) ? failure : null;
        rig.Factory.CompiledShaderCreationFailure = p => point == CreationPoint.StoreShader && IsStoreProgram(p) ? failure : null;
        Assert.Same(failure, Assert.Throws<OutOfMemoryException>(() => rig.Frame()));
    }

    static HeadlessSceneRig FineRig()
    {
        var rig = new HeadlessSceneRig(historyDetail: TemporalHistoryDetail.Fine);
        rig.Scene.Post.Quality.AntiAliasing = AntiAliasing.Temporal;
        rig.Scene.Post.Temporal.Upscale = TemporalUpscale.Quality;
        return rig;
    }

    static bool IsFinePair(GpuTextureDescription d, int width = HeadlessSceneRig.Width) =>
        d.Width == 2 * width && d.Height == 2 * HeadlessSceneRig.Height
        && d.Format == TemporalFormats.HistoryColor;

    // The set the fine resolve reads through: the fine pair's read side and the classification target.
    static bool IsFineReadSet(GpuResourceSetDescription d) =>
        d.Resources is [IGpuTexture pair, IGpuTexture classification]
        && pair.Width == 2 * HeadlessSceneRig.Width && pair.Height == 2 * HeadlessSceneRig.Height
        && classification.Format == TemporalFormats.DetailClassification;

    static GpuPixelFormat[] Formats(IGpuTexture[] colour) => colour.Select(t => t.Format).ToArray();

    // Quality's folded store target and pipeline: previous depth with the visibility history.
    static bool IsStore(GpuPixelFormat[] colour) =>
        colour is [var depth, var visibility] && depth == TemporalFormats.PreviousDepth
        && visibility == ShadowVisibilityTargets.Format;

    static bool IsStoreLayout(GpuResourceLayoutDescription d) =>
        d.Elements is [_, _, _, { Name: "DepthStore" }, { Name: "KeyShadowVisibility" }];

    static bool IsStoreProgram(GpuShaderProgram program) => program.Id == "temporal.depth-visibility-store";

    static bool IsStoreSet(GpuResourceSetDescription d) =>
        d.Layout is FakeResourceLayout layout && IsStoreLayout(layout.Description);

    static bool IsStorePipeline(FakePipeline pipeline) =>
        pipeline.Request is { } request && IsStore(request.Description.Outputs.Colour);

    static bool IsDisplayTexture(GpuTextureDescription d, GpuPixelFormat format) =>
        d.Width == HeadlessSceneRig.Width && d.Height == HeadlessSceneRig.Height && d.Format == format;

    static void AssertFallback(Scene3D scene)
    {
        Assert.Equal(TemporalHistoryDetail.Display, scene.TemporalHistoryDetailInEffect);
        Assert.Equal(TemporalHistoryDetailFallback.CreationFailed, scene.TemporalHistoryDetailFallback);
        Assert.Null(scene.TemporalHistory.DetailStore);
    }
}

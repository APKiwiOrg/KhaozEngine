using System;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

// #1839: an optional Fine creation failure must leave a working Display resolve.
public sealed class TemporalDetailFallbackTests
{
    public enum CreationPoint { Pair, Scratch, ResolvePipeline, ReadSet, StorePipeline, StoreTarget }
    public enum RetryPoint { Resize, DisplayRequested, ResolveStopped }

    [Theory]
    [InlineData(CreationPoint.Pair)]
    [InlineData(CreationPoint.Scratch)]
    [InlineData(CreationPoint.ResolvePipeline)]
    [InlineData(CreationPoint.ReadSet)]   // after the pass's pipelines and its first set exist
    [InlineData(CreationPoint.StorePipeline)]   // Quality's depth draw that also stores visibility
    [InlineData(CreationPoint.StoreTarget)]   // the second write index's store target, after the first exists
    public void A_refusal_renders_with_display_history_and_holds_the_generation(CreationPoint point)
    {
        using var rig = FineRig();
        Assert.Equal(TemporalHistoryDetailFallback.None, rig.Scene.TemporalHistoryDetailFallback);
        var failure = new InvalidOperationException("planned fine history creation failure");
        rig.Factory.TextureCreationFailure = d => point switch
        {
            CreationPoint.Pair when IsFinePair(d) => failure,
            // Quality keeps the R8 visibility targets at the smaller internal size.
            CreationPoint.Scratch when IsDisplayTexture(d, TemporalFormats.DetailClassification) => failure,
            _ => null,
        };
        rig.Factory.ResourceSetCreationFailure = d => point == CreationPoint.ReadSet && IsFineReadSet(d) ? failure : null;
        int storeAttempts = 0, storeTargets = 0;
        bool refusing = true;
        Exception? Store(bool refuse)
        {
            storeAttempts++;
            return refuse && refusing ? failure : null;
        }
        rig.Factory.PipelineCreationFailure = d => IsStore(d.Outputs.Colour) ? Store(point == CreationPoint.StorePipeline)
            : refusing && point == CreationPoint.ResolvePipeline
                && d.Outputs.Colour.Length == TemporalDetailMath.ResolveAttachments ? failure : null;
        rig.Factory.FramebufferCreationFailure = colour => IsStore(Formats(colour))
            ? Store(point == CreationPoint.StoreTarget && ++storeTargets == 2) : null;

        rig.Frame();
        AssertFallback(rig.Scene);
        var history = rig.Scene.TemporalHistory;
        Assert.True(history.TargetsAllocated);
        int generation = history.TargetGeneration;

        rig.Factory.TextureCreationFailure = null;
        rig.Factory.ResourceSetCreationFailure = null;
        refusing = false;
        int attempts = storeAttempts;
        for (int frame = 0; frame < 2; frame++)
        {
            rig.Frame();
            AssertFallback(rig.Scene);
            Assert.Equal(generation, history.TargetGeneration);
            Assert.True(history.IsValid);
        }

        // A budget refusal is reported as itself and is no retry point: when it lifts, the hold still stands.
        long budget = rig.Scene.Post.Temporal.HistoryDetailPixelLimit;
        rig.Scene.Post.Temporal.HistoryDetailPixelLimit = 0;
        rig.Frame();
        Assert.Equal(TemporalHistoryDetailFallback.PixelBudget, rig.Scene.TemporalHistoryDetailFallback);
        rig.Scene.Post.Temporal.HistoryDetailPixelLimit = budget;
        rig.Frame();
        AssertFallback(rig.Scene);
        Assert.Equal(generation, history.TargetGeneration);
        Assert.Equal(attempts, storeAttempts);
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

    [Fact]
    public void A_fine_creation_out_of_memory_exception_still_throws()
    {
        using var rig = FineRig();
        var failure = new OutOfMemoryException("planned fine pair creation failure");
        rig.Factory.TextureCreationFailure = d => IsFinePair(d) ? failure : null;
        Assert.Same(failure, Assert.Throws<OutOfMemoryException>(() => rig.Frame()));
    }

    static HeadlessSceneRig FineRig()
    {
        var rig = new HeadlessSceneRig(historyDetail: TemporalHistoryDetail.Fine);
        rig.Scene.Post.Quality.AntiAliasing = AntiAliasing.Temporal;
        rig.Scene.Post.Temporal.Upscale = TemporalUpscale.Quality;
        return rig;
    }

    static bool IsFinePair(GpuTextureDescription d) =>
        d.Width == 2 * HeadlessSceneRig.Width && d.Height == 2 * HeadlessSceneRig.Height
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

    static bool IsDisplayTexture(GpuTextureDescription d, GpuPixelFormat format) =>
        d.Width == HeadlessSceneRig.Width && d.Height == HeadlessSceneRig.Height && d.Format == format;

    static void AssertFallback(Scene3D scene)
    {
        Assert.Equal(TemporalHistoryDetail.Display, scene.TemporalHistoryDetailInEffect);
        Assert.Equal(TemporalHistoryDetailFallback.CreationFailed, scene.TemporalHistoryDetailFallback);
        Assert.Null(scene.TemporalHistory.DetailStore);
    }
}

using System;
using System.Numerics;
using System.Linq;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Rendering;
using KhaozEngine.Gpu;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed class TemporalDetailTransportTests
{
    [Fact]
    public void A_failed_fine_allocation_does_not_publish_a_successful_binding()
    {
        using var device = new FakeGpuDevice();
        var factory = (FakeGpuResourceFactory)device.Factory;
        var history = new TemporalHistory();
        try
        {
            history.EnsureTargets(device, 4, 4, 4, 4, detail: TemporalHistoryDetail.Fine);
            history.BeginResolve(0);
            using IGpuTexture motion = factory.CreateTexture(GpuTextureDescription.Texture2D(4, 4,
                GpuPixelFormat.R16G16Float, GpuTextureUsage.Sampled));
            using var renderer = new TemporalResolveRenderer(device);
            var inputs = new TemporalResolveInputs(history.Color(0), history.Color(0), history.PreviousDepth(0), motion);
            factory.ThrowOnTextureFormat = TemporalFormats.HistoryColor;
            Assert.Throws<InvalidOperationException>(() => renderer.BindInputs(inputs, history));
            Assert.False(renderer.HoldsSetsForTests);
            factory.ThrowOnTextureFormat = null;
            renderer.BindInputs(inputs, history);
            using IGpuCommandList commands = device.Factory.CreateCommandList();
            using (GpuRecording.Open(device, commands, nameof(TemporalDetailTransportTests)))
            {
                renderer.PrepareUniforms(commands, new TemporalResolveUniforms
                {
                    Sizes = new Vector4(4, 4, 4, 4), Jitter = new Vector4(0, 0, 1, 0),
                }, new TemporalDepthStoreUniforms());
                renderer.Run(commands, history);
            }
            Assert.NotNull(renderer.CurrentSet);
            Assert.Equal(TemporalResolveEntry.Fused, renderer.LastEntry);
        }
        finally { history.ReleaseTargets(); }
    }

    [Fact]
    public void Fine_debug_views_and_counts_replay_the_fine_history_fetch()
    {
        using var rig = new HeadlessSceneRig();
        rig.Scene.Post.Quality.AntiAliasing = AntiAliasing.Temporal;
        rig.Scene.Post.Temporal.HistoryDetail = TemporalHistoryDetail.Fine;
        rig.Scene.DebugView = SceneDebugView.Shimmer;
        rig.Scene.RequestTemporalCounts();
        using var capture = new RecordingGpuCommandList(new NullGpuCommandList()) { Steps = [] };
        rig.Frame(commands: capture);
        var debug = Assert.Single(capture.Steps!, step => Program(step)?.Id == "temporal.detail-debug");
        var probe = Assert.Single(capture.Steps!, step => Program(step)?.Id == "temporal.detail-probe");
        var history = rig.Scene.TemporalHistory;
        var readSet = history.DetailStore!.ReadSet(history.WriteIndex);
        Assert.Same(readSet, debug.Set2);
        Assert.Same(readSet, probe.Set1);
    }

    [Theory]
    [InlineData(TemporalUpscale.Native, "temporal.detail-classify-store")]
    [InlineData(TemporalUpscale.Quality, "temporal.detail-classify")]
    public void Fine_uses_its_own_programs_without_allocating_unused_split_targets(TemporalUpscale upscale, string classify)
    {
        using var rig = new HeadlessSceneRig();
        rig.Scene.Post.Quality.AntiAliasing = AntiAliasing.Temporal;
        rig.Scene.Post.Temporal.HistoryDetail = TemporalHistoryDetail.Fine;
        rig.Scene.Post.Temporal.Upscale = upscale;
        rig.Scene.TemporalResolveEntryForTests = TemporalResolveEntry.Split;
        rig.Frame();
        using var capture = new RecordingGpuCommandList(new NullGpuCommandList()) { Steps = [] };
        rig.Frame(commands: capture);
        var renderer = rig.Scene.TemporalResolveRendererForTests;
        Assert.NotNull(renderer);
        Assert.False(renderer.SplitTargetsAllocated);
        Assert.True(renderer.LastCurrentVisibilityFullyLit);
        Assert.False(renderer.LastVisibilityDecisionSkipped);
        Assert.Equal(TemporalResolveEntry.Fused, renderer.LastEntry);
        string[] expected = upscale == TemporalUpscale.Native
            ? [classify, "temporal.detail-resolve", "temporal.detail-update"]
            : [classify, "temporal.detail-resolve", "temporal.depth-visibility-store", "temporal.detail-update"];
        Assert.Equal(expected, Programs(capture).Select(p => p.Id).Where(id => id.StartsWith("temporal.", StringComparison.Ordinal)
            && id != "temporal.sharpen"));
    }

    static GpuShaderProgram? Program(RecordingGpuCommandList.Step step) => (step.Pipeline as FakePipeline)?.Request?.Program;

    static GpuShaderProgram[] Programs(RecordingGpuCommandList capture) => capture.Steps!
        .Select(Program).OfType<GpuShaderProgram>().ToArray();

    [Fact]
    public void Optional_transport_uses_the_seventh_attachment_only_on_its_test_program()
    {
        using var rig = new HeadlessSceneRig(historyDetail: TemporalHistoryDetail.Fine);
        rig.Scene.Post.Quality.AntiAliasing = AntiAliasing.Temporal;
        var history = rig.Scene.TemporalHistory;
        history.CaptureDetailPathForTests = true;
        rig.Scene.InstallTemporalResolveForTests(TemporalDetailFixturePrograms.ForGate(TemporalDetailGate.Production));
        using var capture = new RecordingGpuCommandList(new NullGpuCommandList()) { Steps = [] };
        rig.Frame(commands: capture);
        var transport = Assert.Single(capture.Steps!, step => Program(step)?.Id == "temporalDetailFixture.transport");
        Assert.DoesNotContain(capture.Steps!, step => Program(step)?.Id == "temporal.detail-resolve");
        Assert.Equal(TemporalDetailMath.ResolveAttachments + 1, transport.Framebuffer!.Outputs.Colour.Length);
        Assert.Equal(GpuPixelFormat.R32G32B32A32Float, transport.Framebuffer.Outputs.Colour[^1]);
    }

    [Fact]
    public void Adding_distrust_never_admits_a_fine_pixel()
    {
        foreach (float motion in new[] { 0f, 0.00003f, 0.0001f, TemporalDetailMath.StillEpsilon, 0.25f, 0.5f, 8f })
            foreach (bool locked in new[] { false, true })
                for (int before = 0; before < 32; before++)
                    for (int added = 0; added < 32; added++)
                    {
                        bool old = TemporalDetailMath.UseFine(motion, locked, before, 0);
                        bool next = TemporalDetailMath.UseFine(motion, locked, before | added, 0);
                        Assert.True(old || !next);
                        Assert.Equal(next, TemporalDetailMath.UseFine(motion, locked, before, added));
                    }
        Assert.True(TemporalDetailMath.UseFine(1f, false, 0, 0));
        Assert.False(TemporalDetailMath.UseFine(0f, false, 0, 0));
        // The still gate is inclusive at its threshold, on a trusted unlocked pixel.
        Assert.True(TemporalDetailMath.UseFine(TemporalDetailMath.StillEpsilon, false, 0, 0));
        Assert.False(TemporalDetailMath.UseFine(MathF.BitDecrement(TemporalDetailMath.StillEpsilon), false, 0, 0));
        Assert.False(TemporalDetailMath.UseFine(0.25f, true, 0, 0));
        Assert.True(TemporalDetailMath.UseFine(1f, false, 4 | 8 | 16, 4 | 8 | 16));
        // Valid followed/band history is admitted by the measured colour-history gate.
        Assert.True(TemporalDetailMath.UseFine(1f, false, 2, 2));
    }

    // A still surface whose two clip positions round apart stores whole least steps of the RG16F motion target,
    // 2^-24 UV each, and a step is a fixed share of the display, so its size in pixels grows with the display.
    // Measured on Metal with camera-relative rendering in force (TemporalDetailStillResidualProbeGpuTests): a scene
    // at its render origin stores up to four an axis (the still stage of TemporalDetailStoreGpuTests at 1591 by
    // 1027, and three and one in a consumer capture at that size), which the gate holds up to the largest extent
    // admission accepts on a device that allows 16384 or 32768 texels a side. A scene 95 m off its render origin
    // stores up to 13, which the gate holds within the default pixel budget and not at those largest extents. Far
    // from the world origin with the render origin opted out the residual is larger still and the gate does not hold.
    [Fact]
    public void A_measured_still_residual_takes_the_coarse_path_at_the_display_sizes_it_was_cleared_for()
    {
        float step = (float)Half.Epsilon;
        long defaultBudget = new TemporalSettings().HistoryDetailPixelLimit;
        int checkedSizes = 0, checkedInBudget = 0;
        foreach (uint deviceLimit in new uint[] { 16384, 32768 })
        {
            int largest = checked((int)(deviceLimit / 2));
            Assert.NotNull(TemporalDetailMath.Extent(largest, largest, deviceLimit));
            Assert.Null(TemporalDetailMath.Extent(largest + 1, largest, deviceLimit));
            foreach ((int width, int height) in new[] { (96, 64), (1591, 1027), (2560, 1440), (largest, largest) })
            {
                Assert.Equal(TemporalHistoryDetail.Fine, TemporalDetailMath.Mode(TemporalHistoryDetail.Fine, true,
                    width, height, deviceLimit, (long)width * height, 6));
                foreach ((int x, int y) in new[] { (1, 0), (0, 1), (1, 1), (3, 1), (1, 3), (4, 0), (0, 4), (4, 4) })
                {
                    // The resolve's length((uv - previousUv) * displaySize).
                    float motion = new Vector2(x * step * width, y * step * height).Length();
                    Assert.False(TemporalDetailMath.UseFine(motion, false, 0, 0),
                        $"{width}x{height}, {x} and {y} least motion steps ({motion} display pixels) took the fine path");
                }
                checkedSizes++;
                if ((long)width * height > defaultBudget) continue;
                foreach ((int x, int y) in new[] { (8, 8), (12, 12), (13, 0), (0, 13), (13, 13) })
                {
                    float motion = new Vector2(x * step * width, y * step * height).Length();
                    Assert.False(TemporalDetailMath.UseFine(motion, false, 0, 0),
                        $"{width}x{height}, {x} and {y} least motion steps ({motion} display pixels) took the fine path");
                }
                checkedInBudget++;
            }
        }
        Assert.Equal(8, checkedSizes);
        Assert.Equal(6, checkedInBudget);
    }

    [Fact]
    public void Retention_is_bounded_and_rejected_history_has_no_share()
    {
        var random = new Random(713);
        for (int i = 0; i < 2048; i++)
        {
            Vector3 r = Colour(random), c = Colour(random), h = Colour(random);
            float weight = random.NextSingle();
            float k = TemporalDetailMath.Retention(r, c, h, weight, true);
            Assert.InRange(k, 0f, 1f - weight);
            Assert.Equal(0f, TemporalDetailMath.Retention(r, c, h, weight, false));
        }
        Assert.Equal(0.75f, TemporalDetailMath.Retention(Vector3.One, Vector3.One, Vector3.One, 0.25f, true));
        Assert.Equal(0.5f, TemporalDetailMath.Retention(Vector3.UnitX, Vector3.Zero, new Vector3(1f, 1f, 0f), 0.25f, true));
        Assert.Equal(0.80019534f, TemporalDetailMath.Retention(new Vector3(1f / 1024f, 2f, 0f), Vector3.Zero,
            new Vector3(1f, 2f, 0f), 0.125f, true));
        Assert.InRange(TemporalDetailMath.Retention(new Vector3(float.MaxValue), Vector3.Zero,
            new Vector3(float.MaxValue), 0.25f, true), 0f, 0.75f);
        Assert.Equal(0f, TemporalDetailMath.Retention(new Vector3(float.NaN), Vector3.Zero, Vector3.One, 0f, true));
        Assert.Equal(0f, TemporalDetailMath.Retention(Vector3.One, Vector3.Zero, new Vector3(float.PositiveInfinity), 0f, true));
    }

    [Fact]
    public void Bounded_transport_conserves_the_stored_mean_over_the_entire_half_range()
    {
        // Both accepted counterexamples. Equal values, zero, subnormal and top-of-range R are separate rows.
        Check(1f / 1024f, new Vector4(0f, 0.25f, 0.75f, 3f), 0.80019534f);
        Check(23008f, new Vector4(65504f, 0f, 0f, 0f), 0.875f);
        Assert.Equal(new Vector4(0f, 1f / 4096f, 3f / 4096f, 3f / 1024f),
            TemporalDetailMath.Transport(1f / 1024f, new Vector4(0f, 0.25f, 0.75f, 3f), 0.80019534f));
        Assert.Equal(65504f, TemporalDetailMath.Transport(23008f, new Vector4(65504f, 0f, 0f, 0f), 0.875f).X);
        // An interpolated footprint's mean can round down to its smallest fetch at float32 precision.
        Check((float)Half.Epsilon, new Vector4(1024f, float.BitIncrement(1024f),
            float.BitIncrement(1024f), float.BitIncrement(1024f)), 1f);
        foreach (float r in new[] { 0f, (float)Half.Epsilon, 1f / 16384f, 1f, 16376f, 65504f })
        {
            Check(r, new Vector4(r), 1f);
            Check(r, new Vector4(65504f, 0f, (float)Half.Epsilon, 16f), 1f);
        }
        var random = new Random(14027);
        for (int i = 0; i < 12000; i++)
            Check(Stored(random), new Vector4(Stored(random), Stored(random), Stored(random), Stored(random)),
                random.NextSingle());
    }

    [Fact]
    public void Unsafe_transport_replicates_R_without_arithmetic()
    {
        foreach (float r in new[] { -1f, float.PositiveInfinity, float.NaN })
        {
            Vector4 stored = TemporalDetailMath.Transport(r, Vector4.One, 0.5f);
            for (int i = 0; i < 4; i++) Assert.Equal(BitConverter.SingleToInt32Bits(r), BitConverter.SingleToInt32Bits(stored[i]));
        }
        Assert.Equal(new Vector4(2f), TemporalDetailMath.Transport(2f, new Vector4(float.NaN), 0.5f));
        Assert.Equal(new Vector4(2f), TemporalDetailMath.Transport(2f, new Vector4(float.PositiveInfinity), 0.5f));
    }

    static void Check(float r, Vector4 fetched, float scalar)
    {
        float retention = TemporalDetailMath.ChannelRetention(r, fetched, scalar);
        Assert.InRange(retention, 0f, scalar);
        float mean = ((fetched.X + fetched.Y) + (fetched.Z + fetched.W)) * 0.25f;
        for (int i = 0; i < 4; i++)
            Assert.InRange(r + retention * (fetched[i] - mean), 0f, 65504f);
        Vector4 stored = TemporalDetailMath.Transport(r, fetched, scalar);
        for (int i = 0; i < 4; i++) Assert.InRange(stored[i], 0f, 65504f);
        double actual = ((double)stored.X + stored.Y + stored.Z + stored.W) / 4.0;
        Half half = (Half)r;
        double up = half == Half.MaxValue ? 32.0 : (double)(float)Half.BitIncrement(half) - r;
        double step = Math.Max(up, r - (double)(float)Half.BitDecrement(half));
        Assert.True(Math.Abs(actual - r) <= step,
            $"R={r:R}, fetch={fetched}, scalar={scalar:R}, retention={retention:R}, stored={stored}, mean={actual:R}, step={step:R}");
    }

    static float Stored(Random random) => (float)BitConverter.Int16BitsToHalf((short)random.Next(0, 0x7c00));
    static Vector3 Colour(Random random) => new(Stored(random), Stored(random), Stored(random));
}

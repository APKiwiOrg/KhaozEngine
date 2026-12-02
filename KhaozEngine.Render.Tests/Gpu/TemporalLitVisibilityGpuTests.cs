using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Tests.MapDoc;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Gpu;

public sealed class TemporalLitVisibilityGpuTests(LitVisibilityGpuScene stage, ITestOutputHelper output)
    : IClassFixture<LitVisibilityGpuScene>
{
    void Identity() => output.WriteLine($"{stage.Device.Backend} {stage.Device.Capabilities.DeviceName}");

    static void Nontrivial(byte[] visibility)
    {
        Assert.True(visibility.Count(v => v < 100) > 30, "the opaque receiver must carry a shadow");
        Assert.True(visibility.Count(v => v == 255) > 30, "the receiver and background must also carry full light");
        Assert.True(visibility.Any(v => v > 0 && v < 255), "the filtered shadow edge must have fractional visibility");
    }

    [GpuTheory]
    [InlineData(0, false)]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    [InlineData(3, false)]
    [InlineData(3, true)]
    [InlineData(4, false)]
    [InlineData(4, true)]
    [InlineData(5, false)]
    [InlineData(5, true)]
    public void AllLitFamiliesExportTheSampledShadow(int family, bool motion)
    {
        Identity();
        stage.Configure(motion);
        var image = stage.Capture(s => { s.Receiver(family); s.Caster(); });
        Nontrivial(image.Visibility);
        Assert.Equal(motion, stage.Scene.MotionResourcesForTests is not null);
    }

    [GpuTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void PreparedFoliageExportsTheSampledShadow(bool motion, bool opaque)
    {
        Identity();
        stage.Configure(motion);
        var scene = stage.Scene;
        var mesh = scene.LoadMesh(MeshPrimitives.Plane(12f, 12f),
            new Scene3D.SurfaceMaps(default, alphaCutoff: opaque ? 0f : .5f));
        var anchor = new RenderAnchor(9, 0, -5);
        var localRoot = new Vector3(-anchor.X, -anchor.Y, -anchor.Z);
        try
        {
            var source = new SceneFoliageSource(anchor, new[] { Matrix4x4.CreateTranslation(localRoot) },
                new[] { .1f }, new[] { 0 }, new[] { new SceneFoliageModelBinding("receiver", new[] { mesh }, default, false) },
                SceneFoliageTransformSpace.AnchorLocal);
            var handle = NativeResourceUploadGpuTests.Publish(scene, stage.Device, new(null, null, source, default));
            try
            {
                void Receiver() => Assert.Equal(1, scene.DrawPreparedFoliage(handle, localRoot, new(), anchor, shadows: false));

                var lit = stage.Capture(_ => Receiver()).Visibility;
                Assert.NotEmpty(lit);
                Assert.All(lit, value => Assert.Equal(byte.MaxValue, value));

                var shadowed = stage.Capture(s => { Receiver(); s.Caster(); }).Visibility;
                Nontrivial(shadowed);
            }
            finally { scene.ReleaseResource(handle); }
        }
        finally { scene.UnloadMesh(mesh); }
    }

    [GpuTheory]
    [InlineData(0, false)]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    [InlineData(4, false)]
    [InlineData(4, true)]
    [InlineData(5, false)]
    [InlineData(5, true)]
    [InlineData(6, false)]
    [InlineData(6, true)]
    [InlineData(7, false)]
    [InlineData(7, true)]
    public void OpaqueAmbientOutputCarriesOnlyTheFogTransmittedIndirectLight(int family, bool motion)
    {
        byte[] albedo = [128, 64, 192, 255];
        TileGroundAntiTiling? relief = family switch
        {
            6 => TileGroundAntiTiling.None,
            7 => TileGroundAntiTiling.Rotate,
            _ => null,
        };
        using var stage = new LitVisibilityGpuScene(albedo, relief);
        output.WriteLine($"{stage.Device.Backend} {stage.Device.Capabilities.DeviceName}");
        stage.Configure(motion);
        var scene = stage.Scene;
        scene.Post.Hdr.Enabled = true;
        scene.Post.IndirectDiffuse = IndirectDiffuseMode.Uniform;
        scene.Post.Atmosphere.Enabled = true;
        scene.Post.Atmosphere.AerialDistanceScale = 100f;
        scene.Post.Atmosphere.HazeDensityPerKm = .25f;
        scene.Post.AmbientOcclusion.Enabled = false;
        scene.Post.AmbientOcclusion.Strength = .000001f;

        void Draw(LitVisibilityGpuScene gpu) { gpu.Receiver(family); gpu.Caster(); }

        var ordinary = stage.Capture(Draw);
        Nontrivial(ordinary.Visibility);
        var ordinaryDepth = TemporalTextureIo.Read(stage.Device, scene.ResolvedDepthTarget);
        Assert.Null(scene.AmbientDiffuseTargetForTests);

        scene.Post.AmbientOcclusion.Enabled = true;
        var jitter = scene.CurrentFrameView.JitterPixels;
        var combined = stage.Capture(_ => { }, begin: false);
        Assert.Equal(jitter, scene.CurrentFrameView.JitterPixels);
        Assert.Equal(AmbientOcclusionStatus.Active, scene.EffectiveAmbientOcclusion);
        Assert.Equal(ordinary.Visibility, combined.Visibility);
        Assert.Equal(ordinaryDepth, TemporalTextureIo.Read(stage.Device, scene.ResolvedDepthTarget));
        Assert.Equal(ordinary.Color, combined.Color);
        var target = Assert.IsAssignableFrom<IGpuTexture>(scene.AmbientDiffuseTargetForTests);
        float[] ambient = TemporalTextureIo.Read(stage.Device, target);

        int center = (LitVisibilityGpuScene.H / 2) * LitVisibilityGpuScene.W + LitVisibilityGpuScene.W / 2;
        Assert.True(Matrix4x4.Invert(scene.CurrentFrameView.View, out var camera));
        Assert.True(Matrix4x4.Invert(scene.CurrentFrameView.JitteredViewProjection, out var inverse));
        Vector4 position = Vector4.Transform(new Vector4(1f / LitVisibilityGpuScene.W,
            -1f / LitVisibilityGpuScene.H, ordinaryDepth[center], 1f), inverse);
        var world = new Vector3(position.X, position.Y, position.Z) / position.W;
        var transmission = AtmosphereFog.Transmittance(scene.Post.Atmosphere, (world - camera.Translation).Length(),
            camera.Translation.Y, world.Y);
        Assert.InRange(transmission.X, .05f, .95f);
        Color ambientLight = scene.Post.AmbientColor;
        var linearAlbedo = new Vector3(albedo[0], albedo[1], albedo[2]) / 255f;
        var unweighted = new Vector3(ambientLight.R, ambientLight.G, ambientLight.B) * transmission;
        var expected = linearAlbedo * unweighted;
        Assert.True(Vector3.Distance(expected, unweighted) > .02f);
        Assert.InRange(MathF.Abs(ambient[4 * center] - expected.X), 0f, .002f);
        Assert.InRange(MathF.Abs(ambient[4 * center + 1] - expected.Y), 0f, .002f);
        Assert.InRange(MathF.Abs(ambient[4 * center + 2] - expected.Z), 0f, .002f);
        Assert.Equal(1f, ambient[4 * center + 3]);

        Assert.Contains(Enumerable.Range(0, combined.Visibility.Length),
            i => combined.Visibility[i] < 100 && ambient[4 * i + 3] == 1f);
        var discarded = stage.Capture(gpu => { if (family < 3) gpu.Receiver(family, cutout: true); });
        Assert.All(discarded.Visibility, visibility => Assert.Equal(255, visibility));
        Assert.All(TemporalTextureIo.Read(stage.Device, target), value => Assert.Equal(0f, value));
    }

    [GpuTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void BackgroundDisabledShadowsAndStrengthHaveTheSpecifiedVisibility(bool motion)
    {
        Identity();
        stage.Configure(motion);
        Assert.All(stage.Capture(_ => { }).Visibility, v => Assert.Equal(255, v));
        var full = stage.Capture(s => { s.Receiver(0); s.Caster(); }).Visibility;
        Nontrivial(full);
        stage.Scene.Post.Quality.Shadows.ShadowStrength = .4f;
        var weak = stage.Capture(_ => { }, begin: false).Visibility;
        for (int p = 0; p < full.Length; p++)
            Assert.InRange(Math.Abs(weak[p] - (255 - .4f * (255 - full[p]))), 0, 1.5f);
        stage.Scene.Post.Quality.Shadows.Mode = ShadowMode.Off;
        Assert.All(stage.Capture(s => { s.Receiver(0); s.Caster(); }).Visibility, v => Assert.Equal(255, v));
    }

    [GpuTheory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void AllSupportedMsaaCountsExplicitlyResolveNontrivialR8(int family)
    {
        Identity();
        foreach (int samples in new[] { 1, 2, 4, 8, 16, 32 }.Where(stage.Device.Capabilities.SupportsMsaaSampleCount))
        {
            stage.Configure(false, samples);
            var image = stage.Capture(s => { s.Receiver(family); s.Caster(); });
            Assert.Equal(samples, stage.Scene.RenderTargetSampleCount);
            Nontrivial(image.Visibility);
            output.WriteLine($"R8 resolved at {samples} samples");
        }
    }

    [GpuTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void TransparentAndDiscardedWritersPreserveOpaqueVisibility(bool motion)
    {
        Identity();
        int[] sampleCounts = motion ? [1] : new[] { 1, 2, 4, 8, 16, 32 }
            .Where(stage.Device.Capabilities.SupportsMsaaSampleCount).ToArray();
        foreach (int samples in sampleCounts)
        {
            stage.Configure(motion, samples);
            for (int writer = 0; writer < 11; writer++)
            {
                var bare = stage.Capture(s => { s.Receiver(0); s.Caster(); });
                Nontrivial(bare.Visibility);
                var jitter = stage.Scene.CurrentFrameView.JitterPixels;
                var over = stage.Capture(s => s.Preserver(writer), begin: false);
                Assert.Equal(jitter, stage.Scene.CurrentFrameView.JitterPixels);
                Assert.Equal(bare.Visibility, over.Visibility);
                if (writer < 6 || writer >= 9)
                    Assert.False(bare.Color.SequenceEqual(over.Color), $"writer {writer} must draw visible pixels");
                output.WriteLine($"writer {writer} preserved opaque R8 at {samples} samples");
            }
        }
    }

    [GpuTheory]
    [InlineData(false, 0)]
    [InlineData(false, 1)]
    [InlineData(false, 2)]
    [InlineData(false, 3)]
    [InlineData(true, 0)]
    [InlineData(true, 1)]
    [InlineData(true, 2)]
    [InlineData(true, 3)]
    public void CompiledEffectsPreservePrefilledAttachmentsWhileChangingColor(bool motion, int writer)
    {
        Identity();
        stage.Configure(motion);
        const byte visibilitySeed = 64;
        var motionSeed = new Vector2(MotionMath.Sentinel, -.375f);
        Color Prefill(IGpuFramebuffer framebuffer, uint slot, Color original)
        {
            if (!ShadowVisibilityTargets.HasVisibility(framebuffer.Outputs)) return original;
            if (slot == ShadowVisibilityTargets.Attachment(motion))
                return new Color(visibilitySeed / 255f, 0, 0, 0);
            if (motion && slot == MotionMath.Attachment)
                return new Color(motionSeed.X, motionSeed.Y, 0, 0);
            return original;
        }

        var bare = stage.Capture(_ => { }, mapColorClear: Prefill);
        Assert.Equal(LitVisibilityGpuScene.W * LitVisibilityGpuScene.H, bare.Visibility.Length);
        Assert.All(bare.Visibility, value => Assert.Equal(visibilitySeed, value));
        if (motion) AssertMotion();

        var over = stage.Capture(s => s.Preserver(writer), begin: false, mapColorClear: Prefill);
        Assert.False(bare.Color.SequenceEqual(over.Color));
        Assert.Equal(bare.Visibility, over.Visibility);
        if (motion) AssertMotion();

        void AssertMotion()
        {
            var motionPixels = stage.Scene.ReadMotionTargetForTests().Motion;
            Assert.Equal(bare.Visibility.Length, motionPixels.Length);
            Assert.All(motionPixels, value => Assert.Equal(motionSeed, value));
        }
    }

    [GpuTheory]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(3, true)]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    public void PreserverColorMatchesWithOrdinaryAndMotionOutputs(int writer, bool visibility)
    {
        using var limited = visibility ? null : new LitVisibilityGpuScene(4);
        var fixture = limited ?? stage;
        output.WriteLine($"{fixture.Device.Backend} {fixture.Device.Capabilities.DeviceName}");

        float[] CaptureModelColor(bool motion, bool draw)
        {
            fixture.Configure(motion);
            fixture.Scene.Post.Hdr.Enabled = true;
            if (motion)
            {
                fixture.Scene.Post.Quality.AntiAliasing = AntiAliasing.Temporal;
                fixture.Scene.Post.Temporal.Upscale = TemporalUpscale.Native;
            }

            IGpuFramebuffer? modelTarget = null;
            Color ObserveModelClear(IGpuFramebuffer framebuffer, uint slot, Color original)
            {
                if (slot == 2) modelTarget = framebuffer;
                return original;
            }

            fixture.Capture(s => { if (draw) s.Preserver(writer); }, mapColorClear: ObserveModelClear);
            if (motion) fixture.Capture(_ => { }, begin: false, mapColorClear: ObserveModelClear);
            Assert.Equal(Vector2.Zero, fixture.Scene.CurrentFrameView.JitterPixels);
            Assert.Equal(motion, fixture.Scene.MotionResourcesForTests is not null);
            Assert.NotNull(modelTarget);
            GpuPixelFormat[] expected =
            [
                GpuPixelFormat.R16G16B16A16Float, GpuPixelFormat.R8G8B8A8UNorm, GpuPixelFormat.R32Float,
                .. motion ? new[] { GpuPixelFormat.R16G16Float } : Array.Empty<GpuPixelFormat>(),
                .. visibility ? new[] { GpuPixelFormat.R8UNorm } : Array.Empty<GpuPixelFormat>(),
            ];
            Assert.Equal(expected, modelTarget.Outputs.Colour);
            return TemporalTextureIo.Read(fixture.Device, fixture.Scene.ColorTargetsForTests.ColorTex);
        }

        float[] empty = CaptureModelColor(motion: false, draw: false);
        float[] ordinary = CaptureModelColor(motion: false, draw: true);
        var ordinaryProjection = fixture.Scene.CurrentFrameView.JitteredViewProjection;
        float[] motion = CaptureModelColor(motion: true, draw: true);
        Assert.Equal(ordinaryProjection, fixture.Scene.CurrentFrameView.JitteredViewProjection);
        Assert.False(empty.SequenceEqual(ordinary));
        Assert.Equal(ordinary, motion);
    }

    [GpuFact]
    public void SharedSceneMatchesFreshSceneAfterLayoutAndSampleChanges()
    {
        stage.Configure(true);
        stage.Capture(s => { s.Receiver(1); s.Caster(); });
        stage.Configure(false);
        var aged = stage.Capture(s => { s.Receiver(0); s.Caster(); });
        using var fresh = new LitVisibilityGpuScene();
        fresh.Configure(false);
        var clean = fresh.Capture(s => { s.Receiver(0); s.Caster(); });
        Assert.Equal(clean.Visibility, aged.Visibility);
        Assert.Equal(clean.Color, aged.Color);
    }

    [GpuFact]
    public void FourAttachmentDeviceUsesApprovedVisibilityPolicy()
    {
        using var limited = new LitVisibilityGpuScene(4);
        using var reference = new LitVisibilityGpuScene();
        limited.Configure(true);
        reference.Configure(true);
        limited.Scene.Post.Quality.AntiAliasing = AntiAliasing.Temporal;
        reference.Scene.Post.Quality.AntiAliasing = AntiAliasing.Temporal;
        limited.Scene.TemporalResolveEntryForTests = TemporalResolveEntry.Fused;
        reference.Scene.TemporalResolveEntryForTests = TemporalResolveEntry.Fused;
        var degraded = limited.Capture(s => { s.Receiver(0); s.Caster(); });
        var filterOnly = reference.Capture(s => { s.Receiver(0); s.Caster(); });
        degraded = limited.Capture(s => { s.Receiver(0); s.Caster(); }, cameraCut: false);
        filterOnly = reference.Capture(s => { s.Receiver(0); s.Caster(); }, cameraCut: false);
        Assert.True(limited.Scene.TemporalHistory.IsValid);
        Assert.Null(limited.Scene.ResolvedVisibilityTarget);
        Assert.Empty(degraded.Visibility);
        Nontrivial(filterOnly.Visibility);
        Assert.Equal(filterOnly.Color, degraded.Color);
        output.WriteLine($"four-attachment policy on {limited.Device.Backend} {limited.Device.Capabilities.DeviceName}");
    }

    [GpuTheory]
    [InlineData(0, false)]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    public void DissolveAndItsComplementLeaveRevealedVisibilityUntouched(int family, bool motion)
    {
        stage.Configure(motion);
        var underlay = stage.Capture(s => { s.Receiver(0); s.Caster(); }).Visibility;
        Nontrivial(underlay);
        var jitter = stage.Scene.CurrentFrameView.JitterPixels;
        var gone = stage.Capture(s => s.Receiver(family, 1f, height: .5f), begin: false).Visibility;
        Assert.Equal(underlay, gone);
        var inverseGone = stage.Capture(s => s.Receiver(family, 0f, 1f, height: .5f), begin: false).Visibility;
        Assert.Equal(jitter, stage.Scene.CurrentFrameView.JitterPixels);
        Assert.Equal(underlay, inverseGone);
        using var normalScene = new LitVisibilityGpuScene();
        using var inverseScene = new LitVisibilityGpuScene();
        normalScene.Configure(motion);
        inverseScene.Configure(motion);
        var partialUnderlay = normalScene.Capture(s => { s.Receiver(0); s.Caster(); }).Visibility;
        Assert.Equal(partialUnderlay, inverseScene.Capture(s => { s.Receiver(0); s.Caster(); }).Visibility);
        var partialJitter = normalScene.Scene.CurrentFrameView.JitterPixels;
        var ordinary = normalScene.Capture(s => s.Receiver(family, .5f, height: .5f), begin: false).Visibility;
        var complement = inverseScene.Capture(s => s.Receiver(family, .5f, 1f, height: .5f), begin: false).Visibility;
        Assert.Equal(partialJitter, normalScene.Scene.CurrentFrameView.JitterPixels);
        Assert.Equal(normalScene.Scene.CurrentFrameView.JitterPixels, inverseScene.Scene.CurrentFrameView.JitterPixels);
        Assert.True(ordinary.Count(v => v < 100) > 10);
        Assert.True(complement.Count(v => v < 100) > 10);
        int ordinaryRevealed = 0, complementRevealed = 0;
        for (int p = 0; p < ordinary.Length; p++)
        {
            Assert.True(ordinary[p] == partialUnderlay[p] || complement[p] == partialUnderlay[p],
                "complementary fragments must reveal the opaque underlay");
            if (partialUnderlay[p] >= 100) continue;
            if (ordinary[p] == partialUnderlay[p] && complement[p] != partialUnderlay[p]) ordinaryRevealed++;
            if (complement[p] == partialUnderlay[p] && ordinary[p] != partialUnderlay[p]) complementRevealed++;
        }
        Assert.True(ordinaryRevealed > 10, "dissolve must reveal shadowed pixels distinguishable from its foreground");
        Assert.True(complementRevealed > 10, "the complement must reveal distinct shadowed underlay pixels");
    }

    [GpuFact]
    public void CascadesAndOutOfCoverageExportTheirFinalStrength()
    {
        stage.Configure(false);
        var camera = CascadeHandoffScene.Camera();
        stage.Scene.CameraOverride = camera;
        stage.Scene.Post.LightDirection = CascadeHandoffScene.Light;
        var shadows = stage.Scene.Post.Quality.Shadows;
        shadows.ShadowNearDistance = CascadeHandoffScene.NearDist;
        shadows.ShadowMaxDistance = CascadeHandoffScene.MaxDist;
        shadows.ShadowCascadeBlend = 0f;
        var hard = stage.Capture(s => s.Handoff()).Visibility;
        shadows.ShadowCascadeBlend = CascadeHandoffScene.DefaultBlend;
        var soft = stage.Capture(_ => { }, begin: false).Visibility;
        Nontrivial(soft);
        bool[] band = CascadeHandoffScene.BlendBandMask(camera, CascadeHandoffScene.DefaultBlend);
        int movedInBand = 0;
        for (int y = 0; y < LitVisibilityGpuScene.H; y++)
            for (int x = 0; x < LitVisibilityGpuScene.W; x++)
                if (band[y * CascadeHandoffScene.H / LitVisibilityGpuScene.H * CascadeHandoffScene.W
                    + x * CascadeHandoffScene.W / LitVisibilityGpuScene.W]
                    && Math.Abs(hard[y * LitVisibilityGpuScene.W + x] - soft[y * LitVisibilityGpuScene.W + x]) > 1)
                    movedInBand++;
        Assert.True(movedInBand > 0, "visibility must carry the actual cascade handoff blend");
        output.WriteLine($"{movedInBand} visibility pixels changed inside the cascade handoff band");
        stage.Configure(false);
        stage.Scene.Camera.Distance = 100f;
        Assert.All(stage.Capture(s => { s.Receiver(0); s.Caster(); }).Visibility, v => Assert.Equal(255, v));
    }

    [GpuTheory]
    [InlineData(0, false)]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    [InlineData(3, false)]
    [InlineData(3, true)]
    public void AlphaCutoutWritersLeaveTheRevealedOpaqueSignal(int family, bool motion)
    {
        stage.Configure(motion);
        var bare = stage.Capture(s => { s.Receiver(0); s.Caster(); });
        Nontrivial(bare.Visibility);
        var jitter = stage.Scene.CurrentFrameView.JitterPixels;
        var cut = stage.Capture(s => s.Receiver(family, cutout: true, height: .5f), begin: false);
        Assert.Equal(jitter, stage.Scene.CurrentFrameView.JitterPixels);
        Assert.Equal(bare.Visibility, cut.Visibility);
    }
}

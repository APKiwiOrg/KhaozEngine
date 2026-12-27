using System;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Rendering;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Native.Interop.khaoz_render_image_kind;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;
using static KhaozEngine.Tests.Gpu.NativeRendererMotionTests;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererParticleTests(ITestOutputHelper output)
{
    const int Width = 151, Height = 105;
    const int InstanceBytes = 96, FrameBytes = 192;
    const string Modern = nameof(GoldenSnapshotTests.Golden3D_ParticlesModern);
    const string Flipbook = nameof(GoldenSnapshotTests.Golden3D_ParticlesFlipbook);
    const string Hdr = nameof(GoldenSnapshotTests.Golden3D_HdrEmissiveBloom);
    internal static readonly string[] Goldens = [Modern, Flipbook, Hdr];

    [NativeRendererCandidateTheory]
    [InlineData(Modern, "scene3d_particles_modern")]
    [InlineData(Flipbook, "scene3d_particles_flipbook")]
    [InlineData(Hdr, "scene3d_hdr_bloom")]
    public void ParticlesMatchManagedAndGolden(string fixture, string golden)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        var snapshots = new GoldenSnapshotTests(output)
        {
            VerifyCapture = (width, height, setup, draw, frames, shadows) =>
            {
                byte[] final = [];
                PairedRendererParity.Run(device, golden, width, height, scene =>
                {
                    setup(scene);
                    return frame => draw(scene, frame);
                }, output, compareGolden: false, frames: frames, shadows: shadows, compareEveryFrame: true,
                    compareBeforePixels: CompareParticles, captureComparison: pixels => final = pixels);
                GoldenCompare.AssertAgainstFamily(golden, final, width, height, device.Backend);
                throw new NativeGoldenCapture.Verified();
            },
        };
        Assert.Throws<NativeGoldenCapture.Verified>(() => NativeGoldenCapture.Run(snapshots, fixture, alternate: false));
        CheckValidation(device);
    }

    [NativeRendererCandidateTheory]
    [InlineData("ldr")]
    [InlineData("msaa")]
    [InlineData("supersampled")]
    [InlineData("combined temporal")]
    public void ParticleRunsAndUploadsMatchAcrossFrames(string route)
    {
        using var gpu = OpenCandidate();
        bool combined = route == "combined temporal";
        var origin = combined ? new Vector3(180000f, 32f, -260000f) : Vector3.Zero;
        PairedRendererParity.Run(gpu.GpuDevice, route.Replace(' ', '_') + "_particles", Width, Height, scene =>
        {
            var drawStage = NativeRendererDebugEffectsTests.SetUp(scene, origin, water: route == "msaa" || combined);
            var post = scene.Post;
            post.Quality.AntiAliasing = combined ? AntiAliasing.Temporal : route == "msaa" ? AntiAliasing.Msaa(4) : AntiAliasing.Off;
            post.Temporal.Upscale = TemporalUpscale.Quality;
            post.AmbientOcclusion.Enabled = combined;
            post.Hdr.Enabled = route != "ldr";
            post.Bloom.Enabled = post.Hdr.Enabled;
            if (route == "supersampled") post.Supersample = 2f;

            byte[] atlasPixels = NativeRendererTextureEffectsTests.SheetPixels();
            var atlas = scene.LoadTexture(atlasPixels, 128, 128, TextureMipPolicy.AtlasGrid(4, 4));
            var secondAtlas = scene.LoadTexture([225, 80, 40, 180], 1, 1);
            var motion = scene.LoadTexture([163, 80, 0, 255], 1, 1);
            var billboard = scene.LoadTexture([215, 80, 30, 200], 1, 1);
            var overlay = scene.LoadMesh(NativeRendererOverlayMeshTests.ColoredBox(new(.3f, .5f, .9f, .4f), wide: false));
            return frame =>
            {
                post.Atmosphere.Enabled = frame % 2 == 0;
                scene.ParticleQuality = frame % 2 == 0 ? ParticleQuality.Full : ParticleQuality.Reduced;
                scene.ParticleSoftFade = frame == 0 ? 0f : .9f;
                drawStage(frame, combined, frame >= 3);
                if (combined)
                {
                    NativeRendererVertexEffectsTests.DrawVertexEffects(scene, origin);
                    scene.DrawBillboard(billboard, origin + new Vector3(-.9f, .4f, .5f), .4f, Color.White);
                    scene.DrawOverlayMesh(overlay, Matrix4x4.CreateTranslation(origin + new Vector3(.4f, .35f, .5f)));
                    scene.DrawDistortion(new DistortionSprite { Position = origin + Vector3.UnitY, Size = .45f, Strength = .4f });
                }

                if (frame == 2)
                {
                    scene.UnloadTexture(motion);
                    return;
                }

                DrawShapes(scene, origin, frame >= 3 ? 68 : 7);
                var center = origin + new Vector3(.75f, .8f, 1.15f);
                var forward = scene.Camera.Forward;
                DrawAtlas(atlas, motion, center + .6f * forward, loop: true);
                DrawAtlas(secondAtlas, default, center, loop: false);
                DrawAtlas(atlas, default, center, loop: true);
                DrawAtlas(atlas, motion, center - .45f * forward, loop: false);
                if (frame == 4)
                {
                    scene.PrepareFrame(Width, Height);
                    scene.UnloadTexture(atlas);
                }

                void DrawAtlas(Scene3D.TextureHandle sheet, Scene3D.TextureHandle vectors, Vector3 position, bool loop)
                {
                    scene.DrawParticle(new ParticleSprite
                    {
                        Position = position,
                        Size = .48f,
                        Color = new Color(.8f, .85f, 1f, .75f),
                        Flipbook = new ParticleFlipbook(sheet, 4, 4, vectors, 37.5f / 64f, loop, FlipU: true, FlipV: true),
                        FlipbookFrame = frame * 5.25f - .5f,
                    });
                }
            };
        }, output, compareGolden: false, frames: 6, compareEveryFrame: true, compareBeforePixels: CompareParticles,
            verifyFrame: scene =>
            {
                Assert.Equal(route == "msaa" ? 4 : 1, scene.RenderTargetSampleCount);
                Assert.Equal(combined, scene.TemporalActive);
                Assert.Equal(combined ? AmbientOcclusionStatus.Active : AmbientOcclusionStatus.Disabled,
                    scene.EffectiveAmbientOcclusion);
            });
        CheckValidation(gpu.GpuDevice);
    }

    [NativeRendererCandidateTheory]
    [InlineData("dropped")]
    [InlineData("refused")]
    [InlineData("second view")]
    public void ParticlesUseTheViewThatRecords(string path)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        bool second = path == "second view";
        PairedRendererParity.Run(device, "particle_" + path.Replace(' ', '_'), Width, Height, scene =>
        {
            var stage = NativeRendererDebugEffectsTests.SetUp(scene, Vector3.Zero, water: false);
            scene.Post.Quality.AntiAliasing = AntiAliasing.Off;
            return frame =>
            {
                if (frame == 1 && second) scene.Begin();
                scene.Camera.Azimuth = .57f;
                stage(frame, false, false);
                DrawShapes(scene, Vector3.Zero, 8);
                if (frame == 1)
                {
                    if (path == "refused") RefusedNativeView.Request(scene);
                    scene.PrepareFrame(Width, Height);
                    if (path == "refused") RefusedNativeView.Refuse(device, scene, scene.LastFrameRenderer, Width, Height);
                    if (second) RecordRepeat(device, scene, Width, Height);
                    else
                    {
                        scene.Begin();
                        stage(frame, false, false);
                    }
                }
                scene.Camera.Azimuth = .9f;
                DrawShapes(scene, Vector3.UnitZ, 9);
            };
        }, output, compareGolden: false, frames: 3, compareEveryFrame: true,
            compareBeforePixels: CompareParticles, repeatRender: frame => second && frame == 1);
        CheckValidation(device);
    }

    [NativeRendererCandidateTheory]
    [InlineData("reactive")]
    [InlineData("history")]
    [InlineData("disocclusion")]
    [InlineData("far origin")]
    [InlineData("flipbook")]
    [InlineData("flat ground fade")]
    [InlineData("fog")]
    [InlineData("ghosting")]
    public void ParticleFixturesHoldOnNative(string fixture)
    {
        const string variable = "KE_RENDERER";
        string? previous = Environment.GetEnvironmentVariable(variable);
        Environment.SetEnvironmentVariable(variable, "native");
        try
        {
            var temporal = new TemporalDebugViewGoldenTests(output);
            switch (fixture)
            {
                case "reactive": temporal.ReactiveMarksTheParticleCloud(); break;
                case "history": temporal.HistoryShowsConvergedWallBrightAndFreshRevealDark(); break;
                case "disocclusion": temporal.DisocclusionPaintsTheRevealedStripRed(); break;
                case "far origin":
                    new FarFromOriginGoldenTests().Golden3D_FarFromOrigin_MatchesTheSameSceneAtTheOrigin();
                    break;
                case "flipbook": HoldFlipbook(); break;
                case "flat ground fade": new FlatGroundRingFadeTests().FlatGround_ring_renders_whole_ellipse_not_partial_arc(); break;
                case "fog": HoldFog(); break;
                case "ghosting": HoldGhosting(); break;
                default: throw new ArgumentOutOfRangeException(nameof(fixture));
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, previous);
        }
    }

    static void HoldFlipbook()
    {
        var flipbook = new FlipbookParticleGpuTests();
        flipbook.Flipbook_frame_selection_picks_cells();
        flipbook.Flipbook_flips_mirror_the_cell_on_each_axis();
        flipbook.Flipbook_both_flips_are_the_180_rotation();
        flipbook.Flipbook_flips_do_not_change_cell_selection();
        flipbook.Flipbook_blend_crossfades();
        flipbook.Flipbook_motion_vectors_warp();
        flipbook.Flipbook_minified_atlas_samples_its_own_cell();
        flipbook.Flipbook_zero_neutral_byte_identical();
    }

    static void HoldFog()
    {
        using var scene = new AtmosphereGoldenScene();
        var fog = new AtmosphereFogGoldenTests(scene);
        fog.VerifyAtmosphericBlendModes(["particle"]);
        fog.Golden_SharedFixtureMatchesFreshEffectsScene();
        CheckValidation(scene.GpuDevice);
    }

    void HoldGhosting()
    {
        var ghosting = new TemporalGhostingGpuTests(new TemporalGhostingRuns(), output);
        foreach (var detail in new[] { TemporalHistoryDetail.Display, TemporalHistoryDetail.Fine })
        {
            ghosting.AParticleBurstOverAMovingBackgroundLeavesNoTrail(detail);
            ghosting.TheReactiveEstimateMarksTheParticles(TemporalUpscale.Native, detail);
            ghosting.TheReactiveEstimateMarksTheParticles(TemporalUpscale.Quality, detail);
        }
    }

    internal static void DrawShapes(Scene3D scene, Vector3 origin, int count)
    {
        for (int i = 0; i < count; i++)
        {
            scene.DrawParticle(new ParticleSprite
            {
                Position = origin + new Vector3((i % 7 - 3) * .46f, .23f + .23f * (i % 3), .92f + .12f * (i % 5)),
                Velocity = new Vector3(.8f, .25f, .3f),
                Size = .27f + i % 4 * .06f,
                Rotation = i * .4f,
                Shape = (ParticleShape)(i % 6),
                ShapeParam = .28f,
                Color = new Color(.9f, .4f, .25f + i % 4 * .17f, .56f),
                Stretch = i % 2 == 0 ? .5f : 0f,
                Blend = i % 3 == 1 ? BillboardBlend.Additive : BillboardBlend.Alpha,
                Orientation = i % 3 == 0 ? ParticleOrientation.FlatGround : ParticleOrientation.CameraFacing,
                SoftFadeScale = i % 4 == 0 ? 1.6f : 0f,
                Seed = .07f * (i % 11),
                LifeNorm = .23f,
            });
        }
    }

    internal static void CompareParticles(Scene3D managed, Scene3D native, RecordingGpuCommandList trace)
    {
        int count = managed.ParticleSpriteCount;
        byte[] instances = Read(native, KHAOZ_RENDER_IMAGE_PARTICLE_INSTANCES);
        byte[] frame = Read(native, KHAOZ_RENDER_IMAGE_PARTICLE_FRAME);
        var runs = MemoryMarshal.Cast<byte, khaoz_render_particle_run>(Read(native, KHAOZ_RENDER_IMAGE_PARTICLE_RUNS));
        Assert.Equal(count * InstanceBytes, instances.Length);
        if (count == 0)
        {
            Assert.Empty(frame);
            Assert.Equal(0, runs.Length);
            return;
        }

        int upload = Assert.Single(Enumerable.Range(1, trace.Uploads.Count - 1), i =>
            trace.Uploads[i].Bytes == instances.Length &&
            trace.Uploads[i].Buffer.SizeInBytes % InstanceBytes == 0 &&
            trace.Uploads[i - 1].Bytes == FrameBytes &&
            trace.Uploads[i - 1].Buffer.SizeInBytes == FrameBytes &&
            trace.Uploads[i].DrawsBefore == trace.Uploads[i - 1].DrawsBefore);
        Assert.Equal(trace.Uploads[upload].Data, instances);
        Assert.Equal(trace.Uploads[upload - 1].Data, frame);
        var expected = new ParticleRenderer.ParticleRun[count];
        int expectedCount = ParticleRenderer.BuildRuns(managed.RecordedManagedParticles, expected);
        Assert.Equal(expectedCount, runs.Length);
        for (int i = 0; i < runs.Length; i++)
        {
            var run = expected[i];
            Assert.Equal(((uint)(run.AtlasIndex + 1), (uint)(run.MotionIndex + 1), (uint)run.Start, (uint)run.Count),
                (runs[i].atlas_key, runs[i].motion_key, runs[i].first_instance, runs[i].instance_count));
        }
    }

    static byte[] Read(Scene3D scene, khaoz_render_image_kind kind)
    {
        var bytes = new byte[scene.CopyNativePackedImage(kind, [])];
        Assert.Equal(bytes.Length, scene.CopyNativePackedImage(kind, bytes));
        return bytes;
    }
}

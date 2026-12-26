using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Native.Interop.khaoz_render_image_kind;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;
using static KhaozEngine.Tests.Gpu.NativeRendererMotionTests;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererVertexEffectsTests(ITestOutputHelper output)
{
    const int Width = 151, Height = 105;
    const string AlphaOverlap = nameof(GoldenSnapshotTests.Golden3D_AlphaOverlap);
    const string Beam = nameof(GoldenSnapshotTests.Golden3D_Beam_DepthInterleaved);
    const string Bloom = nameof(GoldenSnapshotTests.Golden3D_Bloom);
    internal static readonly string[] Goldens = [AlphaOverlap, Beam, Bloom];

    static readonly khaoz_render_image_kind[] Images =
        [KHAOZ_RENDER_IMAGE_DISPLAY_BILLBOARDS, KHAOZ_RENDER_IMAGE_BEAMS, KHAOZ_RENDER_IMAGE_TRAILS];

    [NativeRendererCandidateTheory]
    [InlineData(AlphaOverlap, "scene3d_alpha_overlap")]
    [InlineData(Beam, "scene3d_beam")]
    [InlineData(Bloom, "scene3d_bloom")]
    public void EffectsMatchManagedAndGolden(string fixture, string golden)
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
                    compareBeforePixels: CompareVertices, captureComparison: pixels => final = pixels);
                GoldenCompare.AssertAgainstFamily(golden, final, width, height, device.Backend);
                throw new NativeGoldenCapture.Verified();
            },
        };
        Assert.Throws<NativeGoldenCapture.Verified>(() => NativeGoldenCapture.Run(snapshots, fixture, alternate: false));
        CheckValidation(device);
    }

    [NativeRendererCandidateTheory]
    [InlineData("ldr")]
    [InlineData("hdr and ambient occlusion")]
    [InlineData("msaa")]
    [InlineData("supersampled")]
    [InlineData("temporal upscale")]
    [InlineData("combined")]
    public void VertexEffectsMatchManagedOnEveryOutput(string route)
    {
        using var gpu = OpenCandidate();
        bool temporal = route is "temporal upscale" or "combined";
        var origin = route == "combined" ? new Vector3(180000, 32, -260000) : Vector3.Zero;
        PairedRendererParity.Run(gpu.GpuDevice, "vertex_effects_" + route.Replace(' ', '_'), Width, Height, scene =>
        {
            var stage = NativeRendererDebugEffectsTests.SetUp(scene, origin, water: false);
            var post = scene.Post;
            var sprite = scene.LoadTexture([200, 50, 190, 230], 1, 1, TextureMipPolicy.None);
            var overlay = scene.LoadMesh(NativeRendererOverlayMeshTests.ColoredBox(new(.2f, .65f, .95f, .55f), wide: false));
            post.Hdr.Enabled = route != "ldr";
            post.Bloom.Enabled = post.Hdr.Enabled;
            post.AmbientOcclusion.Enabled = route is "hdr and ambient occlusion" or "combined";
            post.Quality.AntiAliasing = temporal ? AntiAliasing.Temporal
                : route == "msaa" ? AntiAliasing.Msaa(4) : AntiAliasing.Off;
            post.Temporal.Upscale = TemporalUpscale.Quality;
            if (route == "supersampled") post.Supersample = 2f;
            return frame =>
            {
                if (route == "msaa") post.Hdr.Enabled = post.Bloom.Enabled = frame < 3;
                post.Atmosphere.Enabled = frame % 2 == 0;
                stage(frame, frame != 2, frame >= 4);
                if (frame == 2) return;
                DrawVertexEffects(scene, origin, frame >= 4 ? 46 : 1);
                scene.DrawBillboard(sprite, origin + new Vector3(-.8f, .7f, .9f), .55f, Color.White);
                scene.DrawOverlayMesh(overlay, Matrix4x4.CreateTranslation(origin + new Vector3(.65f, .5f, 0)));
                if (route == "combined")
                    scene.DrawBeam(Vector3.Zero, new Vector3(.001f, 0, 0), .3f, Color.White);
            };
        }, output, compareGolden: false, frames: 6, compareEveryFrame: true, compareBeforePixels: (managed, native, trace) =>
            {
                CompareVertices(managed, native, trace);
                NativeRendererTextureEffectsTests.CompareRuns(managed, native, trace);
            },
            verifyFrame: scene =>
            {
                Assert.Equal(route == "msaa" ? 4 : 1, scene.RenderTargetSampleCount);
                Assert.Equal(temporal, scene.TemporalActive);
            });
        CheckValidation(gpu.GpuDevice);
    }

    [NativeRendererCandidateTheory]
    [InlineData("dropped")]
    [InlineData("refused")]
    [InlineData("second view")]
    [InlineData("alpha basis")]
    public void EffectsFollowTheViewThatRecords(string path)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        bool second = path is "second view" or "alpha basis";
        var firstViews = new Dictionary<Scene3D, (RepeatView Shot, byte[][] Vertices)>();
        PairedRendererParity.Run(device, "vertex_effects_" + path.Replace(' ', '_'), Width, Height, scene =>
        {
            var stage = NativeRendererDebugEffectsTests.SetUp(scene, Vector3.Zero, water: false);
            scene.Post.Quality.AntiAliasing = AntiAliasing.Off;
            scene.Post.Atmosphere.Enabled = true;
            var sprite = scene.LoadTexture([200, 50, 190, 230], 1, 1, TextureMipPolicy.None);
            var overlay = scene.LoadMesh(NativeRendererOverlayMeshTests.ColoredBox(new(.2f, .65f, .95f, .55f), wide: false));
            return frame =>
            {
                scene.Camera.Azimuth = .75f;
                if (second && frame == 1) scene.Begin();
                stage(frame, true, false);
                Draw(scene, Vector3.Zero, sprite, overlay);
                scene.Camera.Azimuth = .45f;
                if (frame != 1) return;
                if (path == "refused") RefusedNativeView.Request(scene);
                scene.PrepareFrame(Width, Height);
                if (second)
                {
                    var shot = RecordRepeat(device, scene, Width, Height);
                    byte[][] vertices = Array.ConvertAll(Images, image => CopyVertices(scene, image));
                    firstViews[scene] = (shot, vertices);
                    scene.Camera.Azimuth = 1.1f;
                    Draw(scene, Vector3.UnitZ, sprite, overlay);
                    return;
                }

                if (path == "refused") RefusedNativeView.Refuse(device, scene, scene.LastFrameRenderer, Width, Height);
                scene.Begin();
                stage(frame, false, false);
            };
        }, output, compareGolden: false, frames: 3, compareEveryFrame: true, repeatRender: frame => second && frame == 1,
            compareBeforePixels: (managed, native, trace) =>
            {
                CompareVertices(managed, native, trace);
                NativeRendererTextureEffectsTests.CompareRuns(managed, native, trace);
                if (!firstViews.Remove(managed, out var expected)) return;
                Assert.True(firstViews.Remove(native, out var actual));
                PairedPixelComparison.RequireMatchingPackets(expected.Shot.Digest, actual.Shot.Digest);
                for (int i = 0; i < Images.Length; i++) Assert.Equal(expected.Vertices[i], actual.Vertices[i]);
                PairedPixelComparison.AssertWithinBar(expected.Shot.Digest, actual.Shot.Digest,
                    expected.Shot.Pixels, actual.Shot.Pixels, Width, Height, $"vertex_effects_{path.Replace(' ', '_')}_first_view",
                    GoldenCompare.GoldenBackendToken(device.Backend), GoldenCompare.EvidenceDir(), output, "native");
            });
        CheckValidation(device);

        void Draw(Scene3D scene, Vector3 origin, Scene3D.TextureHandle sprite, MeshHandle overlay)
        {
            if (path == "alpha basis")
                scene.DrawBillboard(origin + new Vector3(.6f, .6f, 1.1f), .7f, new Color(.05f, .8f, .8f, .55f));
            else
            {
                DrawVertexEffects(scene, origin);
                scene.DrawOverlayMesh(overlay, Matrix4x4.CreateTranslation(origin + new Vector3(.65f, .5f, 0)));
                scene.DrawBillboard(sprite, origin + new Vector3(-.8f, .7f, .9f), .55f, Color.White, BillboardBlend.Additive);
            }
        }
    }

    [NativeRendererCandidateTheory]
    [InlineData("display fog")]
    [InlineData("additive fog")]
    [InlineData("trail fog")]
    [InlineData("trail rendering")]
    [InlineData("textured fog")]
    [InlineData("collision overlay")]
    [InlineData("textured billboards")]
    [InlineData("fog horizon")]
    [InlineData("beam over temporal sky")]
    public void EffectFixturesHoldOnNative(string fixture)
    {
        const string renderer = "KE_RENDERER";
        string? previous = Environment.GetEnvironmentVariable(renderer);
        Environment.SetEnvironmentVariable(renderer, "native");
        try
        {
            if (fixture == "collision overlay")
            {
                new CollisionOverlayGoldenTests().Golden3D_CollisionOverlay_AllShapeKinds();
                return;
            }
            if (fixture == "textured billboards")
            {
                var tests = new TexturedBillboardGpuTests();
                tests.TexturedBillboard_samples_the_selected_sheet_cell();
                tests.TexturedBillboard_tint_multiplies_the_sampled_texel();
                tests.TexturedBillboard_additive_is_brighter_than_alpha_over_a_lit_mesh();
                tests.TexturedBillboard_in_front_of_a_mesh_occludes_it();
                tests.Mesh_occludes_a_textured_billboard_behind_it();
                tests.Invalid_texture_handle_draws_nothing();
                tests.Begin_clears_the_textured_billboard_queue();
                return;
            }
            if (fixture == "trail rendering")
            {
                var trails = new Scene3DTrailRenderGpuTests();
                trails.AdditiveTrail_BrightensTheFrame();
                trails.AlphaTrail_CompositesOverTheFrame();
                return;
            }
            if (fixture == "beam over temporal sky")
            {
                new TemporalResolveSceneGpuTests().A_beam_over_the_sky_shows_under_temporal();
                return;
            }
            using var scene = new AtmosphereGoldenScene();
            if (fixture == "fog horizon")
            {
                var horizon = new AtmosphereFogHorizonGpuTests(scene);
                horizon.FoggedReceiver_HasContinuousColourAcrossEyeLevel();
                horizon.SharedFixture_HorizonCaptureMatchesFreshScene();
                CheckValidation(scene.GpuDevice);
                return;
            }
            var fog = new AtmosphereFogGoldenTests(scene);
            if (fixture == "display fog") fog.Golden_DisplayBillboardFogUsesTonemappedHorizon();
            else if (fixture == "additive fog") fog.VerifyAdditiveEffectFog(includeParticle: true);
            else fog.VerifyAtmosphericBlendModes([fixture == "textured fog" ? "textured" : "trail"]);
            CheckValidation(scene.GpuDevice);
        }
        finally
        {
            Environment.SetEnvironmentVariable(renderer, previous);
        }
    }

    internal static void DrawVertexEffects(Scene3D scene, Vector3 origin, int copies = 1)
    {
        DrawBillboards(scene, origin, copies);
        DrawBeams(scene, origin, copies);
        DrawTrails(scene, origin, copies);
    }

    internal static void DrawBillboards(Scene3D scene, Vector3 origin, int copies)
    {
        var center = origin + new Vector3(.6f, .6f, 1.1f);
        for (int i = 0; i < copies; i++)
            scene.DrawBillboard(center + new Vector3((i % 7) * .14f, (i / 7) * .17f, 0),
                .45f, new Color(.7f, .45f, .1f, .45f), BillboardBlend.Additive);
        scene.DrawBillboard(center, .7f, new Color(.05f, .8f, .8f, .55f));
        scene.DrawBillboard(center - scene.Camera.Forward, .8f, new Color(.9f, .15f, .1f, .55f));
        scene.DrawBillboard(center, .54f, new Color(.4f, .1f, 1f, .65f));
    }

    internal static void DrawBeams(Scene3D scene, Vector3 origin, int copies)
    {
        var style = BeamStyle.Default with { Taper = .28f, PulseAmount = .25f, PulseSpeed = 2f, ScrollSpeed = 1.8f };
        for (int i = 0; i < copies; i++)
        {
            float lift = (i % 7) * .17f;
            scene.DrawBeam(origin + new Vector3(-2, .25f + lift, -.9f),
                origin + new Vector3(1.6f, .4f + lift, 1.5f), .3f, new Color(.3f, .7f, 1f, .85f), style);
        }
    }

    internal static void DrawTrails(Scene3D scene, Vector3 origin, int copies)
    {
        Span<TrailSample> samples =
        [
            new(origin + new Vector3(-1.55f, .3f, .35f), .13f, .4f),
            new(origin + new Vector3(.35f, .55f, -.3f), .23f, .7f) { Facing = Vector3.UnitY },
            new(origin + new Vector3(.85f, .42f, 1.55f), .28f, 1f),
        ];
        for (int i = 0; i < copies; i++)
            scene.DrawTrail(samples, TrailStyle.Default with { Color = new Color(.9f, .24f, .7f, .72f), SoftEdge = .7f });
        scene.DrawTrail(samples[1..], TrailStyle.Default with
        {
            Blend = TrailBlend.Alpha, Color = new Color(.14f, .8f, .25f, .82f), SoftEdge = .2f,
        });
    }

    internal static void CompareVertices(Scene3D managed, Scene3D native, RecordingGpuCommandList trace)
    {
        foreach (var image in Images)
        {
            byte[] expected = CopyVertices(managed, image);
            Assert.Equal(expected, CopyVertices(native, image));
            foreach (bool additive in new[] { true, false })
            {
                byte[] upload = managed.ManagedEffectVertices(image, additive).ToArray();
                if (upload.Length != 0)
                    Assert.Contains(trace.Uploads, item => item.Data is { } data && data.AsSpan().SequenceEqual(upload));
            }
        }
    }

    static byte[] CopyVertices(Scene3D scene, khaoz_render_image_kind image)
    {
        if (scene.LastFrameRenderer == RendererKind.Managed)
        {
            var additive = scene.ManagedEffectVertices(image, additive: true);
            var alpha = scene.ManagedEffectVertices(image, additive: false);
            var expected = new byte[additive.Length + alpha.Length];
            additive.CopyTo(expected);
            alpha.CopyTo(expected.AsSpan(additive.Length));
            return expected;
        }

        var bytes = new byte[scene.CopyNativePackedImage(image, [])];
        Assert.Equal(bytes.Length, scene.CopyNativePackedImage(image, bytes));
        return bytes;
    }
}

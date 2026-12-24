using System;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererDissolveTests(ITestOutputHelper output)
{
    static readonly Color Edge = new(.1f, 1f, .2f, 1f);

    [NativeRendererCandidateTheory]
    [InlineData("holes", 0)]
    [InlineData("zero", 0)]
    [InlineData("partial shadow", 0)]
    [InlineData("partial shadow", 2)]
    [InlineData("partial shadow", 3)]
    [InlineData("inverted cutout", 0)]
    public void DissolveFixturesHoldOnNative(string fixture, int cascade)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        var instanced = new InstancedDissolveGpuTests
        {
            Capture = (name, width, height, setup, draw, frames) =>
            {
                // MoltenVK leaves stale memory where a discarded fragment is a pixel's only one, with either renderer.
                MeshHandle backdrop = default;
                return Paired(name, width, height, scene =>
                {
                    setup(scene);
                    backdrop = scene.LoadMesh(MeshPrimitives.Tile(20f, .1f));
                }, scene =>
                {
                    scene.Draw(backdrop, Matrix4x4.CreateTranslation(0f, -1.5f, 0f), Color.Black);
                    draw(scene);
                }, frames, shadows: null, compareCascades: false);
            },
        };
        switch (fixture)
        {
            case "holes":
                instanced.HalfDissolve_makes_holes_and_shows_the_edge_colour();
                break;
            case "zero":
                instanced.Dissolve_zero_through_new_overload_matches_plain_material_draw();
                break;
            case "partial shadow":
                new ShadowCasterPolicyGpuTests(output)
                {
                    CaptureCascades = (name, width, height, setup, draw, frames) =>
                        Paired(name, width, height, setup, draw, frames, ShadowCasterPolicyGpuTests.CascadeSettings()),
                }.A_dissolving_caster_casts_a_partial_shadow(cascade switch { 0 => 14f, 2 => 140f, _ => 300f }, cascade);
                break;
            case "inverted cutout":
                new AlphaCutoutShadowGpuTests(output)
                {
                    Capture = (name, width, height, setup, draw, frames) =>
                        Paired(name, width, height, setup, draw, frames, shadows: null),
                }.A_cutout_hole_leaves_the_receiver_under_it_lit_while_the_rest_still_casts(inverted: true);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(fixture));
        }
        CheckValidation(device);

        byte[] Paired(string name, int width, int height, Action<Scene3D> setup, Action<Scene3D> draw, int frames,
            ShadowSettings? shadows, bool compareCascades = true)
        {
            byte[] pixels = [];
            PairedRendererParity.Run(device, name, width, height, scene =>
            {
                setup(scene);
                return _ => draw(scene);
            }, output, compareGolden: false, frames: frames, shadows: shadows, compareEveryFrame: true,
                compareCascadeUploads: compareCascades, captureComparison: native => pixels = native);
            return pixels;
        }
    }

    [NativeRendererCandidateTheory]
    [InlineData(512)]
    public void EveryCastKindKeepsItsProgramInEveryCascade(int resolution)
    {
        using var gpu = OpenCandidate();
        // The third to fifth frames move one threshold, one noise set and one shadow set, and nothing else.
        bool[] skipped = [false, true, false, false, false, true];
        int observed = 0;
        PairedRendererParity.Run(gpu.GpuDevice, "dissolve_kinds", 360, 240, Casters, output, compareGolden: false,
            frames: skipped.Length, compareEveryFrame: true, compareCascadeUploads: true, shadows: new ShadowSettings
            {
                Mode = ShadowMode.ShadowMap, ShadowMapResolution = resolution, ShadowCascadeCount = 4,
                ShadowNearDistance = 10f, ShadowMaxDistance = 130f,
            }, verifyFrame: scene =>
            {
                if (scene.LastFrameRenderer != RendererKind.Native) return;
                var shadow = scene.LastShadowPassDiagnostics;
                Assert.Equal(skipped[observed++], shadow.Skipped);
                if (shadow.Skipped) return;
                Assert.Equal(4, shadow.CascadeCount);
                for (int cascade = 0; cascade < 4; cascade++) Assert.True(shadow.RigidSpanCount(cascade) > 6);
            });
        Assert.Equal(skipped.Length, observed);
        CheckValidation(gpu.GpuDevice);
    }

    static Action<int> Casters(Scene3D scene)
    {
        var post = scene.Post;
        post.Background = BackgroundMode.Solid;
        post.Outline = false;
        post.LightDirection = new Vector3(-.55f, -.8f, -.25f);
        scene.Camera.Azimuth = .5f;
        scene.Camera.Elevation = .65f;
        scene.Camera.Frame(new Vector3(0f, 0f, 16f), new Vector3(16f, 6f, 44f));
        var floor = scene.LoadMesh(MeshPrimitives.Tile(240f, .1f));
        var box = scene.LoadMesh(MeshPrimitives.Box(1.5f));
        var albedo = scene.LoadTexture(AlphaCutoutShadowGpuTests.CenterBandAlbedo(), AlphaCutoutShadowGpuTests.TexN,
            AlphaCutoutShadowGpuTests.TexN);
        var masked = scene.LoadMesh(MeshPrimitives.Box(1.5f), new Scene3D.SurfaceMaps(albedo, alphaCutoff: .5f));
        return frame =>
        {
            scene.Draw(floor, Matrix4x4.CreateTranslation(0f, 0f, 16f), new Color(.6f, .61f, .63f, 1f));
            for (int i = 0; i < 40; i++)
            {
                var draw = new RigidInstanceDraw(i % 8 >= 5 ? masked : box, Matrix4x4.CreateScale(1f, 1.6f, 1f)
                    * Matrix4x4.CreateTranslation((i % 5 - 2) * 6f, 1.2f, i / 5 * 6f - 2f))
                {
                    Tint = new Color(.3f, .65f, .9f, 1f), DissolveEdgeWidth = .08f, DissolveEdgeColor = Edge,
                };
                scene.Draw((i % 8) switch
                {
                    1 => draw with { Dissolve = i == 1 && frame >= 2 ? .6f : .45f },
                    2 => draw with { Dissolve = .55f, InvertShadowDissolve = i != 2 || frame < 4 },
                    // A NaN threshold equals itself in managed's signature, so it must not cost a static frame its reuse.
                    3 when i == 19 => draw with { Dissolve = float.NaN, DissolveComplement = 1f },
                    3 => draw with { Dissolve = .45f, DissolveComplement = i == 3 && frame >= 3 ? 0f : 1f },
                    4 => draw with { Dissolve = .45f, CastsShadows = false },
                    6 => draw with { Dissolve = .4f },
                    7 => draw with { Dissolve = .3f, InvertShadowDissolve = true },
                    _ => draw,
                });
            }
        };
    }

    [NativeRendererCandidateTheory]
    [InlineData("hdr")]
    [InlineData("ldr")]
    [InlineData("msaa")]
    [InlineData("motion")]
    [InlineData("occluded")]
    [InlineData("occluded_motion")]
    [InlineData("resolved")]
    [InlineData("combined")]
    public void AMovingDissolveMatchesManagedOnEveryOutput(string row)
    {
        using var gpu = OpenCandidate();
        bool occluded = row is "occluded" or "occluded_motion" or "combined";
        bool resolved = row is "resolved" or "combined", motion = row is "motion" or "occluded_motion";
        PairedRendererParity.Run(gpu.GpuDevice, "dissolve_" + row, 160, 112, scene =>
        {
            var post = scene.Post;
            if (row != "combined")
            {
                post.UseSmoothPreset();
                post.RenderScale = RenderScale.MatchViewport;
                post.Background = BackgroundMode.Solid;
                post.Bloom.Enabled = false;
                post.Hdr.Enabled = row != "ldr";
            }
            post.Quality.AntiAliasing = resolved ? AntiAliasing.Temporal : row == "msaa" ? AntiAliasing.Msaa(4) : AntiAliasing.Off;
            post.AmbientOcclusion.Enabled = occluded;
            var draw = Crossfade(scene);
            return frame =>
            {
                // The last frame shows the lit image the motion frames drew behind their view.
                if (motion) scene.DebugView = frame < 3 ? SceneDebugView.MotionVectors : SceneDebugView.None;
                draw(frame);
            };
        }, output, compareGolden: false, frames: resolved ? 8 : 4, compareEveryFrame: true, compareCascadeUploads: true,
            shadows: new ShadowSettings { Mode = ShadowMode.ShadowMap }, compareUploads: (managed, native, trace) =>
            {
                NativeRendererDecalTests.CompareDecalUploads(managed, native, trace);
                NativeRendererAmbientOcclusionTests.CompareOcclusion(managed, native, trace);
                if (motion || resolved)
                    Assert.Equal(resolved, PairedResolveState.Compare(managed, native, trace) is not null);
                Assert.Equal(row == "msaa" ? 4 : 1, native.RenderTargetSampleCount);
                Assert.Equal(occluded ? AmbientOcclusionStatus.Active : AmbientOcclusionStatus.Disabled,
                    native.EffectiveAmbientOcclusion);
                Assert.True(native.LastShadowPassDiagnostics.Rendered);
                if (row == "combined")
                    Assert.Equal(TemporalHistoryDetail.Fine, native.TemporalHistoryDetailInEffect);
            });
        CheckValidation(gpu.GpuDevice);
    }

    // Two halves of a crossfade share a slab with decals on its top, beside a dissolving box that moves.
    static Action<int> Crossfade(Scene3D scene)
    {
        scene.Post.LightDirection = new Vector3(-.5f, -.75f, -.3f);
        scene.Camera.Azimuth = .55f;
        var floor = scene.LoadMesh(MeshPrimitives.Tile(10f, .1f));
        var box = scene.LoadMesh(MeshPrimitives.Box());
        return frame =>
        {
            scene.Camera.Frame(new Vector3(frame * .05f, .3f, 0f), new Vector3(5f, 2f, 5f));
            scene.EffectTimeSeconds = frame / 30f;
            float threshold = .25f + frame * .07f;
            scene.Draw(floor, Matrix4x4.Identity, new Color(.45f, .5f, .42f));
            var slab = new RigidInstanceDraw(box, Matrix4x4.CreateScale(3f, .5f, 3f) * Matrix4x4.CreateTranslation(0f, .3f, 0f))
            {
                Tint = new Color(.75f, .5f, .3f), Dissolve = threshold, DissolveEdgeWidth = .06f, DissolveEdgeColor = Edge,
                Motion = MotionKey.From(3),
            };
            scene.Draw(slab);
            scene.Draw(slab with { Tint = new Color(.3f, .5f, .8f), DissolveComplement = 1f, Motion = MotionKey.From(4) });
            scene.Draw(new RigidInstanceDraw(box, Matrix4x4.CreateRotationY(.4f)
                * Matrix4x4.CreateTranslation(-.8f + frame * .12f, 1.3f, .4f))
            {
                Tint = new Color(.8f, .3f, .25f), Dissolve = .65f - frame * .05f, InvertShadowDissolve = true,
                Motion = MotionKey.From(5),
            });
            for (int i = 0; i < 4; i++)
            {
                var decal = NativeRendererDecalTests.Decal(i, frame);
                scene.DrawGroundDecal(decal with { Center = decal.Center with { Y = .55f } });
            }
        };
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;
using PlaneRoute = KhaozEngine.Render3D.Rendering.WaterRenderer.PlaneRoute;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererWaterClipmapTests(ITestOutputHelper output)
{
    const int Width = 176, Height = 120;

    enum Frame { First, SameLattice, SeaCrosses, Reordered, BothCross, Dry, Focused, Returned, Crowded, Thinned, Away, Back }

    // Grids each frame builds: a dry frame repeats the count of the last frame with water.
    static readonly int[] Rebuilds = [2, 0, 1, 2, 2, 2, 0, 0, 5, 2, 0, 0];

    [NativeRendererCandidateTheory]
    [InlineData("hdr_bloom")]
    [InlineData("ldr_msaa")]
    [InlineData("far_origin")]
    [InlineData("temporal")]
    [InlineData("combined")]
    public void AMovingClipmapMatchesManagedOnEveryRoute(string route)
    {
        using var gpu = OpenCandidate();
        List<int> rebuilds = [];
        PairedRendererParity.Run(gpu.GpuDevice, "water_clipmap_" + route, Width, Height, scene => Arrange(scene, route), output,
            compareGolden: false, frames: Rebuilds.Length, compareEveryFrame: true, compareUploads: (managed, native, trace) =>
            {
                var frame = (Frame)rebuilds.Count;
                NativeRendererWaterTests.CompareWaterUploads(managed, native, trace);
                if (route == "temporal") PairedResolveState.Compare(managed, native, trace);
                if (route == "combined")
                {
                    CompareEnvironmentUploads(managed, native, trace);
                    NativeRendererDecalTests.CompareDecalUploads(managed, native, trace);
                    Assert.True(native.LastShadowPassDiagnostics.Active);
                }
                rebuilds.Add(native.LastWaterStats.ClipmapRebuilds);
                PlaneRoute[] routes = [.. Enumerable.Range(0, managed.WaterPlaneCount).Select(managed.WaterRouteForTests)];
                output.WriteLine($"water_clipmap_{route} {frame} drew [{string.Join(", ", routes)}] and built {rebuilds[^1]}.");
                Assert.Equal(frame == Frame.Away, routes.Length > 0 && routes[0] == PlaneRoute.Culled);
                Assert.Equal(frame == Frame.Focused, routes.Contains(PlaneRoute.FocusedGrid));
            });
        // Moving the render origin keeps every ring and moves every vertex.
        int[] expected = [.. Rebuilds];
        if (route == "far_origin") expected[(int)Frame.SameLattice] = 2;
        Assert.Equal(expected, rebuilds);
        CheckValidation(gpu.GpuDevice);
    }

    [NativeRendererCandidateTheory]
    [InlineData("dropped")]
    [InlineData("refused")]
    public void AViewThatNeverDrawsBuildsNoGrid(string unrecorded)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        List<int> rebuilds = [];
        PairedRendererParity.Run(device, "water_clipmap_" + unrecorded, Width, Height, scene =>
        {
            var draw = Arrange(scene, "hdr_bloom");
            return frame =>
            {
                if (frame == 0)
                {
                    draw(frame);
                    return;
                }
                var renderer = scene.LastFrameRenderer;
                scene.Begin();
                scene.Post.Water.UnderwaterSunlight = unrecorded == "refused";
                draw((int)Frame.Crowded);
                scene.PrepareFrame(Width, Height);
                if (unrecorded == "refused" && renderer == RendererKind.Native)
                    NativeRendererMotionTests.Refuse(device, scene, Width, Height, NativeRendererFeature.Water);
                scene.Post.Water.UnderwaterSunlight = false;
                scene.Begin();
                draw(frame);
            };
        }, output, compareGolden: false, frames: (int)Frame.Dry + 1, compareEveryFrame: true,
            compareUploads: (managed, native, trace) =>
            {
                NativeRendererWaterTests.CompareWaterUploads(managed, native, trace);
                rebuilds.Add(native.LastWaterStats.ClipmapRebuilds);
            }, repeatRender: frame => frame > 0);
        Assert.Equal(Rebuilds[..rebuilds.Count], rebuilds);
        CheckValidation(device);
    }

    [NativeRendererCandidateTheory]
    [InlineData("shading")]
    [InlineData("whitecaps")]
    public void TheSwellOnACoarseRingMatchesManaged(string subject)
    {
        using var gpu = OpenCandidate();
        int captures = 0;
        var facets = new WaterSwellFacetGpuTests(output)
        {
            CaptureOverride = (width, height, setup, draw, frames) =>
            {
                byte[] pixels = [];
                PairedRendererParity.Run(gpu.GpuDevice, $"water_facets_{subject}_{captures++}", width, height, scene =>
                {
                    setup(scene);
                    return _ => draw(scene);
                }, output, compareGolden: false, frames: frames, compareEveryFrame: true,
                    compareUploads: NativeRendererWaterTests.CompareWaterUploads, captureComparison: native => pixels = native);
                return pixels;
            },
        };
        if (subject == "shading") facets.ACoarseClipmapRingShadesTheSwellWithoutTriangleFacets();
        else facets.ACoarseClipmapRingDrawsWhitecapsWithoutTriangleEdges();
        CheckValidation(gpu.GpuDevice);
    }

    static Action<int> Arrange(Scene3D scene, string route)
    {
        bool combined = route == "combined", temporal = route == "temporal";
        var post = scene.Post;
        post.UseSmoothPreset();
        post.RenderScale = RenderScale.MatchViewport;
        post.Hdr.Enabled = route != "ldr_msaa";
        post.Bloom.Enabled = route == "hdr_bloom" || combined;
        post.Outline = route == "ldr_msaa" || combined;
        post.Quality.AntiAliasing = temporal ? AntiAliasing.Temporal : route == "ldr_msaa" ? AntiAliasing.Msaa(4) : AntiAliasing.Off;
        post.Quality.Shadows.Mode = combined ? ShadowMode.ShadowMap : ShadowMode.Off;
        post.Background = temporal ? BackgroundMode.Sky : BackgroundMode.Solid;
        post.Atmosphere.Enabled = combined;
        post.BackgroundColor = new Color(.12f, .16f, .22f, 1f);
        post.LightDirection = new Vector3(-.4f, -.7f, .6f);
        post.Sky.Horizon = SkyHorizon.World;

        var water = post.Water;
        water.ClipmapCellSize = .25f;
        // The steady settings of NativeRendererWaterTests: no crest hides water, no fade reads the footprint and
        // no displaced plane reflects the physical sun.
        water.SwellAmplitude = .03f;
        water.SwellWavelength = 3.4f;
        water.WaveScale = .8f;
        water.ShoreFadeDistance = .3f;
        water.FootprintSamples = 0f;
        water.SkyReflectionSunStrength = combined ? 0f : 1f;
        var pond = new WaterLook { SwellAmplitude = 0f, DeepColor = new Color(.05f, .3f, .12f, 1f), WaveScale = .4f, Opacity = .85f };
        var rapids = new WaterLook
        {
            SwellAmplitude = .04f, SwellWavelength = 1.7f, SwellDirectionDegrees = 110f, SwellComponents = 7,
            FoamStrength = 1.4f, FoamCrestCoverage = .9f, DeepColor = new Color(.3f, .1f, .35f, 1f),
        };

        bool far = route == "far_origin";
        var at = far ? new Vector3(180000f, 40f, -260000f) : Vector3.Zero;
        // Neither origin lies on the coarse rings' lattice, so a snap taken in render space would move them.
        scene.RenderOrigin = far ? at + new Vector3(17f, 0f, 16f) : new Vector3(-9f, 1f, 5f);
        var camera = new FlyCamera3D { AspectRatio = (float)Width / Height, NearPlane = .1f, FarPlane = 120f, Pitch = -.3f };
        scene.CameraOverride = camera;
        var floor = scene.LoadMesh(MeshPrimitives.Tile(30f, .1f));
        var box = scene.LoadMesh(MeshPrimitives.Box(1.4f));
        return index =>
        {
            var frame = (Frame)index;
            float x = frame switch { Frame.First => .1f, Frame.SameLattice => .2f, Frame.SeaCrosses or Frame.Reordered => .9f, _ => 2.2f };
            camera.Position = at + new Vector3(x, 2.4f, -5f);
            camera.Yaw = frame == Frame.Away ? -1.2f : 0f;
            if (far) scene.RenderOrigin = at + new Vector3(49f, 0f, 16f);
            scene.EffectTimeSeconds = .4f + index * .17f;
            water.GridMode = frame == Frame.Focused ? WaterGridMode.CameraFocused : WaterGridMode.Clipmap;
            water.ClipmapRingCells = frame == Frame.Crowded ? 12 : 8;
            scene.Draw(floor, Matrix4x4.CreateTranslation(at + new Vector3(0f, -1.6f, 3f)), new Color(.5f, .46f, .36f));
            scene.Draw(new RigidInstanceDraw(box, Matrix4x4.CreateRotationY(.5f)
                * Matrix4x4.CreateTranslation(at + new Vector3(1.4f, -.2f + index * .03f, 2.6f)))
                { Tint = new Color(.8f, .35f, .2f), Motion = MotionKey.From(9) });
            if (combined)
            {
                scene.AddLight(new Vector3(1.2f, 1.1f, 3f), new Color(1f, .6f, .3f), 4f, 1.4f);
                for (int i = 0; i < 4; i++)
                {
                    var decal = NativeRendererDecalTests.Decal(i, index);
                    decal.Center += new Vector3(0f, -1.55f, 3f);
                    scene.DrawGroundDecal(decal);
                }
            }
            if (frame == Frame.Dry) return;

            if (frame < Frame.Reordered) Sea();
            else Rapids(2.9f, 1.2f);
            Water(-1.6f, .45f, 3.4f, 1.9f, pond);
            if (frame < Frame.Reordered) Rapids(2.9f, 1.2f);
            else Sea();
            if (frame != Frame.Crowded) return;
            for (int i = 0; i < 3; i++) Rapids(-3f + i * 2f, 6f + i);

            void Sea() => Water(0f, 0f, 3f, 14f, null);
            void Rapids(float x, float z) => Water(x, .2f, z, 1.6f, rapids);
            void Water(float x, float y, float z, float halfExtent, WaterLook? look) =>
                scene.DrawWater(new WaterPlane(at.X + x, at.Y + y, at.Z + z, halfExtent, halfExtent * .8f, look: look));
        };
    }
}

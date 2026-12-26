using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.Render3D;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;
using static KhaozEngine.Tests.Gpu.NativeRendererWaterTests;
using PlaneRoute = KhaozEngine.Render3D.Rendering.WaterRenderer.PlaneRoute;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererBoundedWaterTests(ITestOutputHelper output)
{
    const int Width = 176, Height = 120;

    enum Frame { Beside, Moved, Alone, Unlit, BehindTheView, Dry, Focused, Returned }

    /// <summary>What a frame queues: its bounded surfaces, the surfaces that light the column and the ways its planes draw.</summary>
    static (int Surfaces, int Lit, PlaneRoute[] Planes) Queued(Frame frame) => frame switch
    {
        Frame.Alone => (3, 1, []),
        Frame.Unlit => (1, 0, []),
        Frame.BehindTheView => (3, 1, [PlaneRoute.Culled]),
        Frame.Dry => (0, 0, []),
        Frame.Focused => (3, 1, [PlaneRoute.Culled, PlaneRoute.FocusedGrid, PlaneRoute.FlatQuad]),
        _ => (3, 1, [PlaneRoute.Culled, PlaneRoute.Clipmap, PlaneRoute.FlatQuad]),
    };

    [NativeRendererCandidateTheory]
    [InlineData("hdr_bloom")]
    [InlineData("ldr")]
    [InlineData("hdr_msaa")]
    [InlineData("temporal")]
    [InlineData("far_origin")]
    [InlineData("combined")]
    public void BoundedSurfacesMatchManagedOnEveryRoute(string route)
    {
        using var gpu = OpenCandidate();
        int recorded = 0;
        PairedRendererParity.Run(gpu.GpuDevice, "water_bounded_" + route, Width, Height, scene =>
        {
            var draw = Arrange(scene, route);
            return frame => draw(frame, (Frame)frame);
        }, output, compareGolden: false, frames: (int)Frame.Returned + 1, compareEveryFrame: true,
            compareBeforePixels: (managed, native, trace) =>
            {
                var frame = (Frame)recorded++;
                CompareWaterUploads(managed, native, trace);
                CompareEnvironmentUploads(managed, native, trace);
                var (surfaces, lit, planes) = Queued(frame);
                Assert.Equal(surfaces, managed.BoundedWaterCount);
                if (frame != Frame.Dry) Assert.Equal(planes, Enumerable.Range(0, managed.WaterPlaneCount).Select(managed.WaterRouteForTests));
                Assert.Equal((lit, lit != 0), (native.WaterColumnLightDiagnostics.OptedInPlanes, native.WaterColumnLightDiagnostics.CopyRan));
                output.WriteLine($"water_bounded_{route} {frame}: {surfaces} surfaces, planes [{string.Join(", ", planes)}], {native.LastFrameStats.DrawCalls} draws.");
            }, compareUploads: (managed, native, trace) =>
            {
                if (route == "temporal") PairedResolveState.Compare(managed, native, trace);
            });
        CheckValidation(gpu.GpuDevice);
    }

    // What the frame before left behind is the other surfaces, no surface, or the domain of an unloaded mesh.
    static readonly (int Surfaces, bool Pond, bool Reload)[] Path =
        [(1, false, false), (6, false, false), (0, false, false), (2, true, false), (2, false, true), (6, true, true), (0, true, false), (3, false, false)];

    [NativeRendererCandidateTheory]
    [InlineData("dropped")]
    [InlineData("refused")]
    [InlineData("later view")]
    public void SurfacesComeAndGoPastAViewThatNeverDraws(string unrecorded)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        int recorded = 0;
        PairedRendererParity.Run(device, "water_bounded_path_" + unrecorded.Replace(' ', '_'), Width, Height, scene =>
        {
            var ground = NativeRendererWaterColumnTests.Ground(scene, "hdr_bloom");
            var floor = BoundedWaterMeshes.Floor(scene);
            var meshes = BoundedWaterMeshes.Load(scene);
            var look = new WaterLook { SwellAmplitude = 0f, DeepColor = new Color(.05f, .3f, .12f, 1f), Opacity = .8f };
            return step =>
            {
                if (step > 0)
                {
                    var renderer = scene.LastFrameRenderer;
                    if (unrecorded != "later view")
                    {
                        scene.Begin();
                        if (unrecorded == "refused") RefusedNativeView.Request(scene);
                        Queue(step, 7 - Path[step].Surfaces, pond: !Path[step].Pond);
                        scene.PrepareFrame(Width, Height);
                        if (unrecorded == "refused") RefusedNativeView.Refuse(device, scene, renderer, Width, Height);
                    }
                    else if (renderer == RendererKind.Native && Path[step - 1] is not (0, false, _))
                    {
                        var refusal = Assert.Throws<NativeRendererException>(() => NativeRendererMotionTests.RecordRepeat(device, scene, Width, Height));
                        Assert.Equal((NativeRendererRefusal.LaterWaterView, NativeRendererFeature.Water), (refusal.Reason, refusal.Feature));
                    }
                    if (Path[step].Reload)
                    {
                        scene.UnloadMesh(meshes.Cut);
                        meshes = meshes with { Cut = BoundedWaterMeshes.LoadCut(scene, mirrored: step % 2 == 0) };
                    }
                    scene.Begin();
                }
                Queue(step, Path[step].Surfaces, Path[step].Pond);
            };

            void Queue(int step, int surfaces, bool pond)
            {
                ground(step);
                floor(new(0f, -3f, 0f));
                if (pond) scene.DrawWater(new WaterPlane(0f, -.1f, 4f, 3f, look: look));
                for (int i = 0; i < surfaces; i++)
                    scene.DrawWater(new WaterSurfaceMesh(i % 2 == 0 ? meshes.Cut : meshes.Raised, default,
                        Matrix4x4.CreateRotationY(step + i) * Matrix4x4.CreateTranslation(-2.4f + i, .05f * i, 2f + .8f * i), look));
            }
        }, output, compareGolden: false, frames: Path.Length, compareEveryFrame: true, repeatRender: step => step > 0,
            compareBeforePixels: (managed, native, trace) =>
            {
                Assert.Equal(Path[recorded++].Surfaces, managed.BoundedWaterCount);
                CompareWaterUploads(managed, native, trace);
            });
        CheckValidation(device);
    }

    static Action<int, Frame> Arrange(Scene3D scene, string route)
    {
        var at = NativeRendererWaterColumnTests.Centre(route);
        var ground = NativeRendererWaterColumnTests.Ground(scene, route);
        var floor = BoundedWaterMeshes.Floor(scene);
        var post = scene.Post;
        post.LightDirection = new Vector3(-.4f, -.7f, .6f);
        post.Quality.Shadows.Mode = ShadowMode.ShadowMap;
        var meshes = BoundedWaterMeshes.Load(scene);
        // Low waves that move each vertex by up to a quarter of a metre, over the edge of its domain and back.
        var rapids = new WaterLook
        {
            SwellAmplitude = .03f, SwellWavelength = 2.6f, SwellSteepness = .6f, SwellSpeed = .8f, SwellDirectionDegrees = 110f, SwellComponents = 3,
            FoamStrength = 1.4f, FoamCrestCoverage = .9f, DeepColor = new Color(.3f, .1f, .35f, 1f), Opacity = .9f,
        };
        var pond = new WaterLook { SwellAmplitude = 0f, DeepColor = new Color(.05f, .3f, .12f, 1f), ShallowColor = new Color(.4f, .7f, .3f, 1f), Opacity = .85f };
        // Only a plane dims or lights what lies below it.
        var murky = new WaterLook
        {
            WaterColumnLight = true, UnderwaterSunlight = true, UnderwaterCaustics = true, SwellAmplitude = 0f, Clarity = .9f,
            WaterColor = new Color(.3f, .26f, .14f),
        };
        return (index, frame) =>
        {
            if (route == "far_origin") scene.RenderOrigin = at + new Vector3(17f - index, 0f, 16f + 2f * index);
            post.Water.GridMode = frame == Frame.Focused ? WaterGridMode.CameraFocused : WaterGridMode.Clipmap;
            ground(index);
            floor(at - 3f * Vector3.UnitY);
            if (frame == Frame.Dry) return;

            float moved = index * .04f;
            Surface(meshes.Cut, new(-1.9f + moved, .05f, 2.6f), Matrix4x4.CreateRotationY(.3f + moved), rapids);
            if (frame == Frame.Unlit) return;

            Surface(meshes.Raised, new(2.2f, -.2f, 2.2f - moved), Matrix4x4.CreateScale(-1.1f, 1.4f, .9f) * Matrix4x4.CreateRotationY(-.4f), murky);
            Surface(meshes.Cut, new(.7f, .12f, 5.4f), Matrix4x4.CreateScale(1.3f, 1f, .7f) * Matrix4x4.CreateRotationY(2.4f + moved), pond);
            if (frame == Frame.Alone) return;

            Water(0f, 0f, -40f, 2f, pond);
            if (frame == Frame.BehindTheView) return;
            Water(0f, -.15f, 3f, 6f, null);
            Water(-2.6f, .3f, 5.4f, 1.1f, pond);

            void Surface(MeshHandle mesh, Vector3 offset, Matrix4x4 local, WaterLook look) => scene.DrawWater(new WaterSurfaceMesh(mesh,
                new RenderAnchor((long)at.X, (long)at.Y, (long)at.Z), local * Matrix4x4.CreateTranslation(offset), look));

            void Water(float x, float y, float z, float halfExtent, WaterLook? look) =>
                scene.DrawWater(new WaterPlane(at.X + x, at.Y + y, at.Z + z, halfExtent, halfExtent * .8f, look: look, floorY: at.Y - 2.7f));
        };
    }
}

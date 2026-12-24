using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.Render3D;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;
using static KhaozEngine.Tests.Gpu.WaterCausticsLayout;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererWaterCausticTests(ITestOutputHelper output)
{
    const int Width = 176, Height = 120;

    enum Bodies { None, Alone, Sunlit, Column, Mixed, Crowded }

    readonly record struct Frame(Bodies Bodies, int Lights = 0, ShadowMode Shadows = ShadowMode.ShadowMap, float Strength = 1f, bool Night = false)
    {
        internal WaterCausticDiagnostics Counts => (Bodies, Night) switch
        {
            (Bodies.None, _) => default,
            (Bodies.Mixed, true) => new(5, 0, 0, 0, 0),
            (Bodies.Mixed, _) => new(5, 3, 0, 0, 2),
            (Bodies.Crowded, _) => new(5, 4, 0, 1, 4),
            _ => new(1, 1, 0, 0, 1),
        };
    }

    static readonly Frame[] Route =
    [
        new(Bodies.Alone), new(Bodies.Column, Lights: 40, Strength: 4f), new(Bodies.Mixed), new(Bodies.Crowded, Lights: 40),
        new(Bodies.Sunlit, Shadows: ShadowMode.Off, Strength: .5f), new(Bodies.None), new(Bodies.Mixed, Night: true), new(Bodies.Sunlit),
        new(Bodies.Mixed, Lights: 40),
    ];

    [NativeRendererCandidateTheory]
    [InlineData("hdr_bloom")]
    [InlineData("ldr")]
    [InlineData("hdr_msaa")]
    [InlineData("temporal")]
    [InlineData("orthographic")]
    [InlineData("far_origin")]
    [InlineData("combined")]
    public void ReceiversBelowTheBandsMatchManagedOnEveryRoute(string route)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        var caustics = new PairedWaterCaustics(device, output, route);
        int recorded = 0;
        PairedRendererParity.Run(device, "water_caustics_" + route, Width, Height, scene =>
        {
            var draw = Arrange(scene, route);
            return index => draw(index, Route[index]);
        }, output, compareGolden: false, frames: Route.Length, compareEveryFrame: true, compareBeforePixels: caustics.Compare,
            compareUploads: (managed, native, trace) =>
            {
                var frame = Route[recorded++];
                NativeRendererWaterTests.CompareWaterUploads(managed, native, trace);
                if (route == "temporal") PairedResolveState.Compare(managed, native, trace);
                Assert.Equal(frame.Counts, native.WaterCausticDiagnostics);
                Assert.Equal(frame.Lights + (route == "combined" ? 1 : 0), native.PointLightClusters.SubmittedLightCount);
            });
        CheckValidation(device);
    }

    static readonly Vector3 Far = new(1000.3f, 0f, -2000.7f);

    static readonly WaterCausticsCase[] Fixtures =
    [
        new() { NormalStrength = 0f }, new(), new() { SunElevationDegrees = 35f, SunAzimuthDegrees = 135f, Strength = .5f, ReceiverDepth = 2f },
        new() { NormalStrength = .02f, Heading = 0f }, new() { Layout = Split }, new() { Layout = Bank }, new() { Layout = Narrow, ReceiverDepth = 3f },
        new() { Layout = Stacked }, new() { Time = 1.5f }, new() { Origin = Far }, new() { Origin = Far, RenderOffset = new Vector3(17.1f, 0f, -9.3f) },
        new() { ShadowStrength = 0f }, new() { Caster = true }, new() { Column = true }, new() { SunElevationDegrees = 1f }, new() { SunElevationDegrees = 15f },
        new() { SunElevationDegrees = 45f, Strength = 4f }, new() { SunElevationDegrees = 89f }, new() { Aa = AntiAliasing.Msaa(4) },
        new() { Layout = SharedRiver }, new() { Caustics = false }, new(),
    ];

    [NativeRendererCandidateTheory]
    [InlineData(WaterCausticsScenes.Size)]
    public void TheManagedFixturesMatchOnNative(int extent)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        var caustics = new PairedWaterCaustics(device, output, "fixture");
        int recorded = 0;
        PairedRendererParity.Run(device, "water_caustics_fixture", extent, extent, scene => WaterCausticsScenes.Arrange(scene, frame => Fixtures[frame]),
            output, compareGolden: false, frames: Fixtures.Length, compareEveryFrame: true, repeatRender: _ => true,
            shadows: new ShadowSettings { ShadowMapResolution = 2048, ShadowCascadeCount = 1 }, compareBeforePixels: caustics.Compare,
            compareUploads: (managed, native, trace) =>
            {
                var drawn = Fixtures[recorded++];
                Assert.Equal(!drawn.Caustics ? 0 : drawn.Layout is Split or Stacked ? 2 : 1, native.WaterCausticDiagnostics.DrawnPlanes);
                if (drawn.NormalStrength == 0f) Assert.Equal((1f, 1f), caustics.Terms);
                else Assert.True(caustics.Terms is { Low: < 1f and >= 0f, High: > 1f });
            });
        Assert.Equal(4, caustics.Layers);
        CheckValidation(device);
    }

    [NativeRendererCandidateTheory]
    [InlineData(24)]
    public void MovingBandsMatchThroughTheResolve(int frames)
    {
        const int Extent = WaterCausticsScenes.Size;
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        PairedRendererParity.Run(device, "water_caustics_resolve", Extent, Extent, scene => WaterCausticsScenes.Arrange(scene,
                frame => new() { Aa = AntiAliasing.Temporal, Heading = 0f, Strength = 4f, Time = frame / 60f }),
            output, compareGolden: false, frames: frames, compareEveryFrame: true, repeatRender: _ => true,
            shadows: new ShadowSettings { ShadowMapResolution = 2048, ShadowCascadeCount = 1 },
            compareBeforePixels: new PairedWaterCaustics(device, output, "resolve").Compare,
            compareUploads: (managed, native, trace) => PairedResolveState.Compare(managed, native, trace));
        CheckValidation(device);
    }

    static readonly (NativeWaterVolumeImageTests.View View, Vector3 RenderOffset)[] Views =
    [
        (Above(default), default), (Above(default), new(17.1f, 0f, -9.3f)), (Above(new(5.03f, 0f, -2.9f)), new(17.1f, 0f, -9.3f)),
        (Slanted(-.5f, default), default), (Slanted(-.5f, Far), new(-31.7f, 2f, 4.2f)), (Slanted(.3f, default), default),
        (Slanted(-.02f, default), default),
    ];

    static NativeWaterVolumeImageTests.View Above(Vector3 ground) =>
        new(ground + new Vector3(0f, 30f, 0f), -Vector3.UnitY, Matrix4x4.CreateOrthographic(88f, 60f, 1f, 60f), Up: -Vector3.UnitZ);

    static NativeWaterVolumeImageTests.View Slanted(float slope, Vector3 origin) =>
        new(new Vector3(0f, 9f, 34f), Vector3.Normalize(new Vector3(.1f, slope, -1f)), NativeWaterVolumeImageTests.Perspective(1f, .1f, 200f), origin);

    [NativeRendererCandidateTheory]
    [InlineData(Width, Height)]
    public void TheWindowFollowsTheViewAndFadesAtItsEdge(int width, int height)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        PairedRendererParity.Run(device, "water_caustics_window", width, height, scene =>
        {
            var arranged = WaterCausticsScenes.Arrange(scene, frame => new()
                { Origin = Views[frame].View.Origin, RenderOffset = Views[frame].RenderOffset, NormalStrength = .1f, Strength = 4f, Time = frame * .3f });
            var bed = scene.LoadMesh(MeshPrimitives.Tile(200f));
            return frame =>
            {
                arranged(frame);
                var view = Views[frame].View;
                scene.CameraOverride = new NativeWaterVolumeImageTests.Camera(view);
                scene.Draw(bed, Matrix4x4.CreateTranslation(view.Origin - 1.2f * Vector3.UnitY), new Color(.8f, .8f, .8f), Material.None, castsShadows: false);
                scene.DrawWater(new WaterPlane(view.Origin.X, view.Origin.Y, view.Origin.Z, 90f, floorY: view.Origin.Y - 1.3f));
            };
        }, output, compareGolden: false, frames: Views.Length, compareEveryFrame: true, repeatRender: _ => true,
            compareBeforePixels: new PairedWaterCaustics(device, output, "window").Compare,
            compareUploads: (_, native, _) => Assert.Equal(new(2, 2, 0, 0, 2), native.WaterCausticDiagnostics));
        CheckValidation(device);
    }

    /// <summary>A frame of the path: how many bodies overlap, and what changes with it. A blind camera has no light clusters.</summary>
    readonly record struct Step(int Bodies, bool LateMeshes = false, bool NewShadowLayout = false, bool Blind = false);

    static readonly Step[] Path =
    [
        new(0), new(1), new(0), new(1), new(2), new(2, LateMeshes: true), new(5, LateMeshes: true), new(1, LateMeshes: true),
        new(1, LateMeshes: true, NewShadowLayout: true), new(1, LateMeshes: true), new(1, Blind: true), new(0), new(2),
    ];

    static readonly int[] Layers = [0, 1, 1, 1, 2, 2, 4, 4, 4, 4, 4, 4, 4];

    [NativeRendererCandidateTheory]
    [InlineData("dropped")]
    [InlineData("refused")]
    public void TheAtlasesFollowTheBodiesPastAViewThatNeverDraws(string unrecorded)
    {
        // The view before this step needs two layers. Managed has them from its preparation, and native would only at the record.
        const int Larger = 3;
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        var caustics = new PairedWaterCaustics(device, output, unrecorded);
        int recorded = 0;
        PairedRendererParity.Run(device, "water_caustics_path_" + unrecorded, Width, Height, scene =>
        {
            var ground = NativeRendererWaterColumnTests.Ground(scene, "hdr_bloom");
            var water = scene.Post.Water;
            (water.SwellAmplitude, water.UnderwaterCaustics, water.AbsorptionPerMetre) = (0f, true, new Color(.7f, .3f, .15f));
            var looks = Enumerable.Range(0, 5).Select(i => new WaterLook { RippleSeed = i, CausticStrength = 1f + i * .5f }).ToArray();
            var tube = SkinnedMeshBuilder.BuildTube(.3f, 1.9f, 8, 8, 4, Axis.Y);
            MeshHandle slab = default;
            SkinnedMeshHandle wader = default;
            bool loaded = false;
            var camera = scene.CameraOverride!;
            var blind = new NativePointLightTests.InvalidClusterCamera(camera);
            return step =>
            {
                scene.CameraOverride = Path[step].Blind ? blind : camera;
                if (step > 0)
                {
                    var (renderer, counts) = (scene.LastFrameRenderer, scene.WaterCausticDiagnostics);
                    scene.Begin();
                    if (unrecorded == "refused") RefusedNativeView.Request(scene);
                    Queue(step, new(step == Larger ? 2 : 1));
                    scene.PrepareFrame(Width, Height);
                    if (unrecorded == "refused") RefusedNativeView.Refuse(device, scene, renderer, Width, Height);
                    Assert.Equal(counts, scene.WaterCausticDiagnostics);
                    scene.Begin();
                }
                if (Path[step].LateMeshes && !loaded)
                {
                    (slab, wader, loaded) = (scene.LoadMesh(MeshPrimitives.Box()), scene.LoadSkinnedMesh(tube), true);
                }
                Queue(step, Path[step]);
                if (Path[step].NewShadowLayout) scene.RequestShadowMapLayout(512, 2);
            };

            void Queue(int index, Step step)
            {
                ground(index);
                if (step.LateMeshes)
                {
                    scene.Draw(slab, Matrix4x4.CreateScale(2.4f, 2.8f, .12f) * Matrix4x4.CreateTranslation(-.4f, -1.1f, 6f), new Color(.75f, .7f, .62f));
                    scene.DrawSkinned(new SkinnedInstanceDraw(wader, Matrix4x4.CreateTranslation(.2f, -1.1f, 1.2f)), MotionTestScene.Bent(tube, .06f * index));
                }
                for (int i = 0; i < step.Bodies; i++)
                    scene.DrawWater(new WaterPlane(i * .4f, 0f, 3f + i * .3f, 3f, look: looks[i], floorY: -2.7f));
            }
        }, output, compareGolden: false, frames: Path.Length, compareEveryFrame: true, repeatRender: step => step > 0,
            compareBeforePixels: (managed, native, trace) =>
            {
                caustics.ManagedHoldsMore = recorded == Larger;
                caustics.Compare(managed, native, trace);
                Assert.Equal(Layers[recorded], caustics.Layers);
            }, compareUploads: (_, native, _) =>
            {
                int bodies = Path[recorded++].Bodies;
                Assert.Equal(new(bodies, Math.Min(bodies, 4), 0, Math.Max(bodies - 4, 0), Math.Min(bodies, 4)), native.WaterCausticDiagnostics);
            });
        CheckValidation(device);
    }

    /// <summary>The ground of the column rows with receivers that slope, stand and wade below overlapping bodies.</summary>
    static Action<int, Frame> Arrange(Scene3D scene, string route)
    {
        var at = NativeRendererWaterColumnTests.Centre(route);
        var ground = NativeRendererWaterColumnTests.Ground(scene, route);
        var post = scene.Post;
        var water = post.Water;
        (water.AbsorptionPerMetre, water.UnderwaterPenumbraPerMetre, water.WaveWarpStrength) = (new Color(.7f, .3f, .15f), .03f, .6f);
        var slab = scene.LoadMesh(MeshPrimitives.Box());
        var tube = SkinnedMeshBuilder.BuildTube(.3f, 1.9f, 8, 8, 4, Axis.Y);
        // A resolving frame draws no skins natively yet.
        var wader = route == "temporal" ? default : scene.LoadSkinnedMesh(tube);
        var sunlit = Throws(new() { UnderwaterSunlight = true, WaterColumnLight = false, AbsorptionPerMetre = new Color(.2f, .5f, .9f), RippleSeed = 2f });
        var murky = Throws(new() { WaterColumnLight = true, Clarity = .9f, WaterColor = new Color(.3f, .26f, .14f), CausticStrength = 2.5f });
        var still = Throws(new() { WaterColumnLight = false, CausticStrength = 0f });
        var plain = new WaterLook { UnderwaterSunlight = false, UnderwaterCaustics = false, WaterColumnLight = false, SwellAmplitude = 0f };
        var crowd = Enumerable.Range(0, 5).Select(i => Throws(new() { WaterColumnLight = i == 1, RippleSeed = i * .7f, WaveScale = .4f + .1f * i })).ToArray();
        return (index, frame) =>
        {
            post.LightDirection = new Vector3(-.4f, frame.Night ? .2f : -.7f, .6f);
            post.Quality.Shadows.Mode = frame.Shadows;
            (water.UnderwaterCaustics, water.CausticStrength) = (frame.Bodies is Bodies.Alone or Bodies.Sunlit or Bodies.Column, frame.Strength);
            (water.UnderwaterSunlight, water.WaterColumnLight) = (frame.Bodies == Bodies.Sunlit, frame.Bodies == Bodies.Column);
            ground(index);

            Draw(Matrix4x4.CreateScale(1.6f, .1f, 2.4f) * Matrix4x4.CreateRotationX(-.5f), new(2.1f, -.5f, 4.6f));   // a ramp out of the water
            Draw(Matrix4x4.CreateScale(2.4f, 2.8f, .12f), new(-.4f, -1.1f, 6f));   // a wall half under it
            if (route != "temporal")
                scene.DrawSkinned(new SkinnedInstanceDraw(wader, Matrix4x4.CreateTranslation(at + new Vector3(.2f, -1.1f, 1.2f))),
                    MotionTestScene.Bent(tube, .06f * index));
            for (int i = 0; i < frame.Lights; i++)
                scene.AddLight(at + new Vector3(i % 8 - 3.5f, .4f - .3f * (i % 5), 1f + i / 8), new Color(1f, .7f, .4f), 1.3f, .5f);

            const float Bed = -2.7f;
            switch (frame.Bodies)
            {
                case Bodies.Alone or Bodies.Sunlit or Bodies.Column:
                    Water(0f, 0f, 3f, 6f, Bed, null);
                    Water(2.9f, .2f, 1.2f, 1.2f, Bed, plain);
                    break;
                case Bodies.Mixed:
                    Water(-2f, 0f, 3f, 2f, Bed, murky);
                    Water(2.2f, 0f, 3f, 2f, null, sunlit);   // too near the sea before it to share a layer
                    Water(-2f, .5f, 4.4f, 1f, .3f, sunlit);   // a pool above the sea
                    Water(500f, 0f, 3f, 2f, Bed, sunlit);   // outside the window
                    Water(2.9f, .2f, 1.2f, 1.2f, Bed, still);
                    break;
                case Bodies.Crowded:
                    for (int i = 0; i < crowd.Length; i++) Water(i * .5f - 1f, i * .02f, 3f, 3f, Bed, crowd[i]);
                    break;
            }

            void Draw(Matrix4x4 shape, Vector3 centre) =>
                scene.Draw(slab, shape * Matrix4x4.CreateTranslation(at + centre), new Color(.75f, .7f, .62f));

            void Water(float x, float y, float z, float halfExtent, float? floor, WaterLook? look) =>
                scene.DrawWater(new WaterPlane(at.X + x, at.Y + y, at.Z + z, halfExtent, halfExtent * .8f, look: look, floorY: at.Y + floor));
        };

        static WaterLook Throws(WaterLook look)
        {
            (look.UnderwaterCaustics, look.SwellAmplitude) = (true, 0f);
            return look;
        }
    }
}

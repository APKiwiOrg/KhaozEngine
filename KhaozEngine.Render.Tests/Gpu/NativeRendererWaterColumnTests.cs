using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.Render3D;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Native.Interop.khaoz_render_image_kind;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererWaterColumnTests(ITestOutputHelper output)
{
    const int Width = 176, Height = 120;

    enum Frame { First, Moved, Unseen, Plain, Dry, NoShadowMap, Night, Focused, Returned }

    // Queued planes that light the column in each frame, the unseen one included.
    static readonly int[] Lit = [2, 3, 1, 0, 0, 2, 2, 2, 2];

    [NativeRendererCandidateTheory]
    [InlineData("hdr_bloom")]
    [InlineData("ldr")]
    [InlineData("hdr_msaa")]
    [InlineData("ldr_msaa")]
    [InlineData("supersampled")]
    [InlineData("orthographic")]
    [InlineData("far_origin")]
    [InlineData("fog")]
    [InlineData("temporal")]
    [InlineData("combined")]
    public void ColumnLightMatchesManagedOnEveryRoute(string route)
    {
        using var gpu = OpenCandidate();
        bool temporal = route == "temporal", resolves = route is "hdr_msaa" or "ldr_msaa" or "combined";
        List<float> phases = [];
        int recorded = 0;
        PairedRendererParity.Run(gpu.GpuDevice, "water_column_" + route, Width, Height, scene => Arrange(scene, route), output,
            compareGolden: false, frames: Lit.Length, compareEveryFrame: true, compareUploads: (managed, native, trace) =>
            {
                var frame = (Frame)recorded++;
                NativeRendererWaterTests.CompareWaterUploads(managed, native, trace);
                CompareEnvironmentUploads(managed, native, trace);
                NativeRendererDecalTests.CompareDecalUploads(managed, native, trace);
                if (temporal) PairedResolveState.Compare(managed, native, trace);
                Assert.Equal(frame != Frame.NoShadowMap, native.LastShadowPassDiagnostics.Active);
                int lit = Lit[(int)frame];
                Assert.Equal(new WaterColumnDiagnostics(lit, lit != 0, lit == 0 ? WaterColumnCopyPath.None
                    : resolves ? WaterColumnCopyPath.MsaaResolve : WaterColumnCopyPath.SingleSampleCopy), native.WaterColumnLightDiagnostics);
                if (lit > 1) phases.Add(NoisePhase(native));
            });
        output.WriteLine($"water_column_{route} sampled the column at the noise phases [{string.Join(", ", phases)}].");
        float[] expected = temporal ? [1f, 2f, 6f, 7f, 8f, 9f] : [0f, 0f, 0f, 0f, 0f, 0f];
        Assert.Equal(expected, phases);
        CheckValidation(gpu.GpuDevice);
    }

    [NativeRendererCandidateTheory]
    [InlineData("dropped")]
    [InlineData("refused")]
    public void TheCopyFollowsOptInsSizesAndSamplesPastAViewThatNeverDraws(string unrecorded)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        PairedRendererParity.Run(device, "water_column_path_" + unrecorded, Width, Height, scene =>
        {
            var draw = Arrange(scene, "hdr_bloom");
            return step =>
            {
                Assert.Equal(CopyAt(step - 1), scene.WaterColumnLightDiagnostics.CopyPath);
                Apply(scene, Path[step]);
                if (step > 0)
                {
                    var renderer = scene.LastFrameRenderer;
                    scene.Begin();
                    if (unrecorded == "refused") scene.Post.Water.UnderwaterSunlight = true;
                    draw((int)(Path[step].Lit ? Frame.Plain : Frame.First));
                    scene.PrepareFrame(Width, Height);
                    if (unrecorded == "refused" && renderer == RendererKind.Native)
                        NativeRendererMotionTests.Refuse(device, scene, Width, Height, NativeRendererFeature.Water);
                    scene.Post.Water.UnderwaterSunlight = false;
                    scene.Begin();
                }
                draw((int)(Path[step].Lit ? Frame.First : Frame.Plain));
            };
        }, output, compareGolden: false, frames: Path.Length, compareEveryFrame: true,
            compareUploads: NativeRendererWaterTests.CompareWaterUploads, repeatRender: step => step > 0);
        CheckValidation(device);

        static WaterColumnCopyPath CopyAt(int step) => step < 0 || !Path[step].Lit ? WaterColumnCopyPath.None
            : Path[step].Samples > 1 ? WaterColumnCopyPath.MsaaResolve : WaterColumnCopyPath.SingleSampleCopy;
    }

    internal readonly record struct Step(bool Lit, float Supersample = 1f, int Samples = 1);

    /// <summary>Opts in, out and in again, resizes, changes the sample count, and comes back.</summary>
    internal static readonly Step[] Path =
        [new(true), new(false), new(true), new(true, Supersample: 2f), new(true, Samples: 4), new(false, Samples: 4), new(true)];

    internal static void Apply(Scene3D scene, Step step)
    {
        scene.Post.Supersample = step.Supersample;
        scene.Post.Quality.AntiAliasing = step.Samples > 1 ? AntiAliasing.Msaa(step.Samples) : AntiAliasing.Off;
    }

    static float NoisePhase(Scene3D native)
    {
        var slots = new byte[native.CopyNativePackedImage(KHAOZ_RENDER_IMAGE_WATER_SLOTS, [])];
        Assert.Equal(slots.Length, native.CopyNativePackedImage(KHAOZ_RENDER_IMAGE_WATER_SLOTS, slots));
        return MemoryMarshal.Cast<byte, float>(slots)[283];
    }

    static Action<int> Arrange(Scene3D scene, string route)
    {
        var at = Centre(route);
        var ground = Ground(scene, route);
        var post = scene.Post;
        var water = post.Water;
        var murky = new WaterLook { WaterColumnLight = true, SwellAmplitude = 0f, Clarity = .9f, WaterColor = new Color(.3f, .26f, .14f), FoamStrength = 1.4f };
        var plain = new WaterLook { WaterColumnLight = false, SwellAmplitude = 0f, DeepColor = new Color(.05f, .3f, .12f, 1f), Opacity = .85f };
        return index =>
        {
            var frame = (Frame)index;
            post.LightDirection = new Vector3(-.4f, frame == Frame.Night ? .3f : -.7f, .6f);
            post.Quality.Shadows.Mode = frame == Frame.NoShadowMap ? ShadowMode.Off : ShadowMode.ShadowMap;
            // Takes effect at the next Begin, so the last frame reads another atlas.
            if (frame == Frame.Focused) scene.RequestShadowMapLayout(512, 2);
            water.GridMode = frame == Frame.Focused ? WaterGridMode.CameraFocused : WaterGridMode.Clipmap;
            water.WaterColumnLight = frame != Frame.Plain;
            ground(index);
            if (frame == Frame.Dry) return;

            if (frame is not (Frame.Unseen or Frame.Plain))
            {
                Water(0f, 0f, 3f, 6f, null);
                Water(-2f, .3f, 4.6f, 1.3f, murky);
            }
            if (frame is Frame.Moved or Frame.Unseen) Water(0f, 0f, -40f, 2f, murky);
            Water(2.9f, .2f, 1.2f, 1.2f, plain);

            // An empty body reaches no lit receiver, and native still refuses a volume record that does.
            void Water(float x, float y, float z, float halfExtent, WaterLook? look) =>
                scene.DrawWater(new WaterPlane(at.X + x, at.Y + y, at.Z + z, halfExtent, halfExtent * .8f, look: look, floorY: at.Y + y));
        };
    }

    internal static Vector3 Centre(string route) => route == "far_origin" ? new Vector3(180000f, 40f, -260000f) : Vector3.Zero;

    /// <summary>Sets a route up and draws the ground its water covers, with a camera that moves a little each frame.</summary>
    internal static Action<int> Ground(Scene3D scene, string route)
    {
        bool combined = route == "combined", air = combined || route == "fog", far = route == "far_origin";
        var post = scene.Post;
        post.UseSmoothPreset();
        post.RenderScale = RenderScale.MatchViewport;
        post.Supersample = route == "supersampled" ? 2f : 1f;
        post.Hdr.Enabled = !route.StartsWith("ldr", StringComparison.Ordinal);
        post.Bloom.Enabled = combined || route == "hdr_bloom";
        post.Outline = combined || route is "hdr_bloom" or "ldr";
        post.AmbientOcclusion.Enabled = route == "hdr_bloom";
        post.AmbientOcclusion.RadiusMeters = 1f;
        post.Quality.AntiAliasing = route switch
        {
            "hdr_msaa" or "ldr_msaa" or "combined" => AntiAliasing.Msaa(4), "temporal" => AntiAliasing.Temporal, _ => AntiAliasing.Off,
        };
        post.Background = route is "temporal" or "hdr_msaa" ? BackgroundMode.Sky : BackgroundMode.Solid;
        post.Atmosphere.Enabled = air;
        post.BackgroundColor = new Color(.12f, .16f, .22f, 1f);
        if (route != "orthographic") post.Sky.Horizon = SkyHorizon.World;

        // The steady settings of NativeRendererWaterTests: no crest hides water, no fade reads the footprint and
        // no displaced plane reflects the physical sun.
        var water = post.Water;
        water.SwellAmplitude = .03f;
        water.SwellWavelength = 3.4f;
        water.WaveScale = .8f;
        water.ShoreFadeDistance = .3f;
        water.FootprintSamples = 0f;
        water.SkyReflectionSunStrength = air ? 0f : 1f;
        water.ClipmapCellSize = .25f;
        water.ClipmapRingCells = 8;
        water.Clarity = 6f;
        water.WaterColor = new Color(.08f, .3f, .34f);

        var at = Centre(route);
        scene.RenderOrigin = far ? at + new Vector3(17f, 0f, 16f) : new Vector3(-9f, 1f, 5f);
        var camera = new FlyCamera3D { AspectRatio = (float)Width / Height, NearPlane = .1f, FarPlane = 120f, Pitch = -.42f };
        if (route != "orthographic") scene.CameraOverride = camera;
        scene.Camera.AspectRatio = camera.AspectRatio;
        // Ends before the water does, so its last strip has no bed behind it.
        var bed = scene.LoadMesh(MeshPrimitives.Tile(10f, .1f));
        var box = scene.LoadMesh(MeshPrimitives.Box());
        var tube = SkinnedMeshBuilder.BuildTube(.3f, 1.9f, 8, 8, 4, Axis.Y);
        var wader = combined ? scene.LoadSkinnedMesh(tube) : default;
        return index =>
        {
            camera.Position = at + new Vector3(-.4f + index * .06f, 3.2f, -4.6f);
            if (route == "orthographic") scene.Camera.Frame(new Vector3(index * .06f, -.5f, 3f), new Vector3(8f, 4f, 7f));
            scene.EffectTimeSeconds = .4f + index * .17f;

            scene.Draw(bed, Matrix4x4.CreateTranslation(at + new Vector3(0f, -2.6f, 3f)), new Color(.5f, .46f, .36f));
            Block(new(-3f, -.45f, 3f), new(5f, .2f, 8f), new Color(.62f, .55f, .38f));   // a shallow shelf
            Block(new(1.3f, -.05f + index * .01f, 2.4f), new(1.1f, .8f, 1.1f), new Color(.8f, .35f, .2f), MotionKey.From(9));   // across the waterline
            Block(new(3.2f, 1.9f, 2f), new(1.4f, .15f, 1.2f), new Color(.7f, .7f, .75f));   // its shadow falls on open water
            Block(new(-2.6f, -.25f, 4.4f), new(.5f, .3f, .5f), new Color(.35f, .4f, .45f));   // below the surface
            for (int i = 0; i < 4; i++)
            {
                var decal = NativeRendererDecalTests.Decal(i, index);
                decal.Center += at + new Vector3(-2.8f, -.36f, 3f);
                scene.DrawGroundDecal(decal);
            }
            if (combined)
            {
                scene.AddLight(new Vector3(1.2f, 1.1f, 3f), new Color(1f, .6f, .3f), 4f, 1.4f);
                scene.DrawSkinned(new SkinnedInstanceDraw(wader, Matrix4x4.CreateTranslation(-1.4f, -.5f, 1.4f)) { CastsShadows = false },
                    MotionTestScene.Bent(tube, .06f * index));
            }

            void Block(Vector3 center, Vector3 size, Color tint, MotionKey motion = default) => scene.Draw(new RigidInstanceDraw(box,
                Matrix4x4.CreateScale(size) * Matrix4x4.CreateTranslation(at + center)) { Tint = tint, Motion = motion });
        };
    }
}

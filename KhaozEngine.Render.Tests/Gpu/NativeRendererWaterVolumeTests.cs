using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.Render3D;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;
using static KhaozEngine.Tests.Gpu.UnderwaterSunlightGeometry;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererWaterVolumeTests(ITestOutputHelper output)
{
    const int Width = 176, Height = 120;

    enum Bodies { None, Sunlit, Column, Bound, Mixed, Cave }

    readonly record struct Frame(Bodies Bodies, int Lights = 0, ShadowMode Shadows = ShadowMode.ShadowMap, float Strength = 1f,
        float Penumbra = .03f, bool Blind = false, bool Needle = false)
    {
        internal int Records => Blind ? 0 : Bodies switch { Bodies.None => 0, Bodies.Mixed => 5, _ => 1 };
    }

    static readonly Frame[] Route =
    [
        new(Bodies.Sunlit), new(Bodies.Column, Lights: 40), new(Bodies.Mixed), new(Bodies.Cave), new(Bodies.Bound),
        new(Bodies.Sunlit, Shadows: ShadowMode.Off), new(Bodies.Mixed, Lights: 40, Strength: 0f), new(Bodies.Sunlit, Penumbra: 4f),
        new(Bodies.Column),
    ];

    [NativeRendererCandidateTheory]
    [InlineData("hdr_bloom")]
    [InlineData("ldr")]
    [InlineData("hdr_msaa")]
    [InlineData("temporal")]
    [InlineData("orthographic")]
    [InlineData("far_origin")]
    [InlineData("combined")]
    public void ReceiversUnderWaterMatchManagedOnEveryRoute(string route)
    {
        using var gpu = OpenCandidate();
        int recorded = 0;
        PairedRendererParity.Run(gpu.GpuDevice, "water_volume_" + route, Width, Height, scene =>
        {
            var draw = Arrange(scene, route);
            return index => draw(index, Route[index]);
        }, output, compareGolden: false, frames: Route.Length, compareEveryFrame: true,
        compareBeforePixels: PairedPointLightUploads.CompareWithWater, compareUploads: (managed, native, trace) =>
        {
            var frame = Route[recorded++];
            NativeRendererWaterTests.CompareWaterUploads(managed, native, trace);
            if (route == "temporal") PairedResolveState.Compare(managed, native, trace);
            Assert.Equal(frame.Shadows == ShadowMode.ShadowMap, native.LastShadowPassDiagnostics.Active);
            Assert.Equal(frame.Lights + (route == "combined" ? 1 : 0), native.PointLightClusters.SubmittedLightCount);
            CheckRecords(frame, native);
        });
        CheckValidation(gpu.GpuDevice);
    }

    // Lights fail to be assigned in the needle, whose nearest froxels are too thin for a plane. The blind camera has no grid.
    static readonly Frame[] Path =
    [
        new(Bodies.Mixed), new(Bodies.None), new(Bodies.None), new(Bodies.Sunlit), new(Bodies.None, Lights: 2), new(Bodies.Mixed, Lights: 2),
        new(Bodies.None, Lights: 2, Needle: true), new(Bodies.Mixed, Lights: 2, Needle: true), new(Bodies.None, Lights: 2, Blind: true),
        new(Bodies.Mixed, Lights: 2, Blind: true), new(Bodies.Sunlit, Blind: true), new(Bodies.Column),
    ];

    [NativeRendererCandidateTheory]
    [InlineData("dropped")]
    [InlineData("refused")]
    public void TheGridAndItsBodiesFollowEachFramePastAViewThatNeverDraws(string unrecorded)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        int recorded = 0;
        PairedRendererParity.Run(device, "water_volume_path_" + unrecorded, Width, Height, scene =>
        {
            var draw = Arrange(scene, "hdr_bloom");
            return step =>
            {
                if (step > 0)
                {
                    var (renderer, light, water) = (scene.LastFrameRenderer, scene.PointLightClusters, scene.WaterVolumeClusters);
                    scene.Begin();
                    scene.Post.Water.UnderwaterCaustics = unrecorded == "refused";
                    draw(step, new(Path[step].Records == 0 ? Bodies.Mixed : Bodies.Cave, Lights: 9));
                    scene.PrepareFrame(Width, Height);
                    if (unrecorded == "refused" && renderer == RendererKind.Native)
                        NativeRendererMotionTests.Refuse(device, scene, Width, Height, NativeRendererFeature.Water);
                    scene.Post.Water.UnderwaterCaustics = false;
                    Assert.Equal((light, water), (scene.PointLightClusters, scene.WaterVolumeClusters));
                    scene.Begin();
                }
                draw(step, Path[step]);
            };
        }, output, compareGolden: false, frames: Path.Length, compareEveryFrame: true, repeatRender: step => step > 0,
            compareBeforePixels: PairedPointLightUploads.CompareWithWater, compareUploads: (managed, native, trace) =>
            {
                var frame = Path[recorded++];
                NativeRendererWaterTests.CompareWaterUploads(managed, native, trace);
                Assert.Equal(frame.Lights != 0 && (frame.Needle || frame.Blind), native.PointLightClusters.UsesFullFallback);
                CheckRecords(frame, native);
            });
        CheckValidation(device);
    }

    static readonly UnderwaterSunlightCase[] Sunlight =
    [
        new(Depth: 2f), new(ThinSlab), new(StraddlingHull), new(SubmergedRock), new(StraddlingHull, ShadowStrength: 0f), new(Cave), new(Bank),
        new(AboveWater), new(HorizontalReceiver), new(SlopedBed, SpecularOnly: true), new(PenumbraSlab, Depth: 2f, SunElevationDegrees: 5f),
        new(ThinSlab, Orthographic: true, AmbientOnly: true),
    ];

    static readonly UnderwaterSunlightCase[] Roof =
    [
        new(CascadeRoof, Depth: 3f, Caster: false), new(CascadeRoof, Depth: 3f, SlabBottom: -1.5f, CascadeBlend: 0f),
        new(CascadeRoof, Depth: 3f, SlabBottom: -1.5f),
    ];

    static readonly WaterColumnCase Open = new() { Caster = false, Ripples = false };
    static readonly WaterColumnCase Down = Open with { TopDown = true, Orthographic = true };
    static readonly WaterColumnCase Rock = new() { CasterTop = -.05f, CasterBottom = -.25f, Ripples = false };

    static readonly WaterColumnCase[] River =
    [
        new(), Down with { Depth = .05f }, Down with { Depth = .05f, BedOnly = true }, Open, Open with { BedOnly = true },
        Down with { Caster = true, Depth = 1f }, Down with { Caster = true, Depth = 2f },
        new() { ShadowStrength = 0f, Bound = true, Ripples = false }, Rock with { BedOnly = true }, Rock with { Bound = true },
        new() { Eye = new Vector3(0f, .001f, 5f), Caster = false }, new() { Depth = 0f, Caster = false }, new() { MissingBed = true, Caster = false },
        new() { MultiplePlanes = true, Atmosphere = true }, new() { Aa = AntiAliasing.Msaa(4) }, new() { Orthographic = true, Bound = true },
        new() { Hdr = false, BedOnly = true }, new() { Hdr = false, GlintStrength = 1f, FoamStrength = 1f },
    ];

    [NativeRendererCandidateTheory]
    [InlineData("sunlight")]
    [InlineData("roof under two cascades")]
    [InlineData("river")]
    public void TheManagedFixturesMatchOnNative(string fixture)
    {
        const int Extent = 256;
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        bool river = fixture == "river";
        var sunlight = fixture == "sunlight" ? Sunlight : Roof;
        byte[] drawn = [];
        int recorded = 0, beds = 0;
        PairedRendererParity.Run(device, "water_volume_" + fixture.Replace(' ', '_'), Extent, Extent, scene => river
                ? WaterColumnRiverScene.Arrange(scene, frame => River[frame])
                : UnderwaterSunlightScenes.Arrange(scene, frame => sunlight[frame]),
            output, compareGolden: false, frames: river ? River.Length : sunlight.Length, compareEveryFrame: true,
            shadows: new ShadowSettings { ShadowMapResolution = 2048, ShadowCascadeCount = fixture == "roof under two cascades" ? 2 : 1 },
            captureComparison: native => drawn = native, compareBeforePixels: PairedPointLightUploads.CompareWithWater,
            compareUploads: (managed, native, trace) =>
            {
                NativeRendererWaterTests.CompareWaterUploads(managed, native, trace);
                Assert.True(native.WaterVolumeClusters.RecordCount > 0);
                var bed = river ? River[recorded++] : null;
                // Only an LDR frame shows the scene color without a tone curve.
                if (bed is not { BedOnly: true, Hdr: false }) return;
                byte[] copied = GpuReadback.ToRgba(device, managed.WaterColumnColorTextureForTests!, Extent, Extent);
                Assert.True(Colors(copied).SequenceEqual(Colors(drawn)), "An infinite shore fade must leave the copied bed.");
                beds++;
            });
        Assert.Equal(river ? 1 : 0, beds);
        CheckValidation(device);

        static IEnumerable<byte> Colors(byte[] rgba) => rgba.Where((_, i) => i % 4 != 3);
    }

    // The bound and the frame counts of WaterColumnTemporalGpuTests. An LDR frame shows the resolved color as it is.
    [NativeRendererCandidateTheory]
    [InlineData(8, 16)]
    public void TheResolvedColumnNoiseStaysSmall(int warmup, int frames)
    {
        const int Extent = WaterColumnRiverScene.Size, Side = 33;
        using var gpu = OpenCandidate();
        var still = new WaterColumnCase { Aa = AntiAliasing.Temporal, Hdr = false };
        Vector2 probe = default;
        List<float[]> luminance = [];
        PairedRendererParity.Run(gpu.GpuDevice, "water_volume_noise", Extent, Extent, scene =>
            {
                var draw = WaterColumnRiverScene.Arrange(scene, _ => still);
                // The edge of the shadow in the water beside the floater, clear of the edges that the jitter moves.
                Assert.True(scene.CameraOverride!.WorldToScreen(new Vector3(-.3f, 0f, 1.3f), Extent, Extent, out probe));
                return draw;
            }, output, compareGolden: false, frames: warmup + frames, compareEveryFrame: true,
            shadows: new ShadowSettings { ShadowMapResolution = 2048, ShadowCascadeCount = 1 },
            captureComparison: rgba => luminance.Add([.. Enumerable.Range(0, Side * Side).Select(i =>
            {
                int at = (((int)probe.Y + i / Side - Side / 2) * Extent + (int)probe.X + i % Side - Side / 2) * 4;
                return WaterColumnGpuTests.L(new Vector3(rgba[at], rgba[at + 1], rgba[at + 2]) / 255f);
            })]));
        var last = luminance.TakeLast(frames).ToArray();
        double[] variance = [.. Enumerable.Range(0, Side * Side).Select(i =>
        {
            double mean = last.Average(block => block[i]);
            return last.Average(block => Math.Pow(block[i] - mean, 2d));
        })];
        output.WriteLine($"The largest variance beside {probe} over {frames} frames is {variance.Max():G4}. " +
            $"{variance.Count(v => v > 0d)} of {variance.Length} pixels carry noise, at a luminance from {last[^1].Min():F3} to {last[^1].Max():F3}.");
        Assert.InRange(variance.Max(), double.Epsilon, .000025d);
        CheckValidation(gpu.GpuDevice);
    }

    static void CheckRecords(Frame frame, Scene3D native)
    {
        var water = native.WaterVolumeClusters;
        Assert.Equal(frame.Records, water.RecordCount);
        Assert.Equal(frame.Records > 0, water.ReferenceCount > 0);
    }

    /// <summary>The ground of the column rows with receivers that slope, stand and wade across the surface.</summary>
    static Action<int, Frame> Arrange(Scene3D scene, string route)
    {
        var at = NativeRendererWaterColumnTests.Centre(route);
        var ground = NativeRendererWaterColumnTests.Ground(scene, route);
        var post = scene.Post;
        post.LightDirection = new Vector3(-.4f, -.7f, .6f);
        var water = post.Water;
        water.AbsorptionPerMetre = new Color(.7f, .3f, .15f);
        var camera = scene.CameraOverride;
        var needle = new FlyCamera3D { AspectRatio = (float)Width / Height, NearPlane = .0004f, FarPlane = 120f, FieldOfView = .5f, Pitch = -.42f };
        var slab = scene.LoadMesh(MeshPrimitives.Box());
        var bed = scene.LoadWaterOpticsField(NativeRendererWaterFieldTests.Lattice());
        var tube = SkinnedMeshBuilder.BuildTube(.3f, 1.9f, 8, 8, 4, Axis.Y);
        // A resolving frame draws no skins natively yet.
        var wader = route == "temporal" ? default : scene.LoadSkinnedMesh(tube);
        var sunlit = new WaterLook { UnderwaterSunlight = true, WaterColumnLight = false, AbsorptionPerMetre = new Color(.2f, .5f, .9f), SwellAmplitude = 0f };
        var murky = new WaterLook { WaterColumnLight = true, SwellAmplitude = 0f, Clarity = .9f, WaterColor = new Color(.3f, .26f, .14f) };
        var dark = new WaterLook { UnderwaterSunlight = false, WaterColumnLight = false, SwellAmplitude = 0f };
        return (index, frame) =>
        {
            (post.Quality.Shadows.Mode, post.Quality.Shadows.ShadowStrength) = (frame.Shadows, frame.Strength);
            water.UnderwaterPenumbraPerMetre = frame.Penumbra;
            water.UnderwaterSunlight = frame.Bodies is Bodies.Sunlit or Bodies.Cave;
            water.WaterColumnLight = frame.Bodies is Bodies.Column or Bodies.Bound;
            ground(index);
            if (camera is FlyCamera3D fly) needle.Position = fly.Position;
            scene.CameraOverride = frame.Needle ? needle : frame.Blind ? new NativePointLightTests.InvalidClusterCamera(camera!) : camera;

            Draw(Matrix4x4.CreateScale(1.6f, .1f, 2.4f) * Matrix4x4.CreateRotationX(-.5f), new(2.1f, -.5f, 4.6f));   // a ramp out of the water
            Draw(Matrix4x4.CreateScale(2.4f, 2.8f, .12f), new(-.4f, -1.1f, 6f));   // a wall half under it
            if (route != "temporal")
                scene.DrawSkinned(new SkinnedInstanceDraw(wader, Matrix4x4.CreateTranslation(at + new Vector3(.2f, -1.1f, 1.2f))),
                    MotionTestScene.Bent(tube, .06f * index));
            for (int i = 0; i < frame.Lights; i++)
                scene.AddLight(frame.Needle ? needle.Position : at + new Vector3(i % 8 - 3.5f, .4f - .3f * (i % 5), 1f + i / 8),
                    new Color(1f, .7f, .4f), 1.3f, .5f);

            const float Bed = -2.7f;
            switch (frame.Bodies)
            {
                case Bodies.Sunlit:
                    Water(0f, 0f, 3f, 6f, null, null);
                    Water(2.9f, .2f, 1.2f, 1.2f, Bed, dark);
                    break;
                case Bodies.Column:
                    Water(0f, 0f, 3f, 6f, Bed, null);
                    break;
                case Bodies.Bound:
                    Water(0f, 0f, 3f, 6f, Bed, null, bed);
                    break;
                case Bodies.Cave:
                    // The shelf is the bed of the lake, and the ground below it stays dry.
                    Water(0f, 0f, 3f, 6f, -.6f, null);
                    break;
                case Bodies.Mixed:
                    Water(-2f, 0f, 3f, 2f, Bed, murky);
                    Water(2.2f, 0f, 3f, 2f, null, sunlit);
                    Water(-2f, .5f, 4.4f, 1f, .3f, sunlit);   // a pool above the sea
                    Water(0f, 0f, -40f, 2f, Bed, sunlit);   // out of view
                    Water(2.6f, .3f, 1.4f, .6f, .3f, murky);   // no depth
                    break;
            }

            void Draw(Matrix4x4 shape, Vector3 centre) =>
                scene.Draw(slab, shape * Matrix4x4.CreateTranslation(at + centre), new Color(.75f, .7f, .62f));

            void Water(float x, float y, float z, float halfExtent, float? floor, WaterLook? look, WaterOpticsHandle field = default)
            {
                var centre = at + new Vector3(x, y, z);
                scene.DrawWater(new WaterPlane(centre.X, centre.Y, centre.Z, halfExtent, halfExtent * .8f, look: look, floorY: at.Y + floor,
                    optics: field == default ? default : NativeRendererWaterFieldTests.Bind(field, NativeRendererWaterFieldTests.Bed.Lattice, centre)));
            }
        };
    }
}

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
using static KhaozEngine.Render3D.WaterGridMode;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;
using Bed = KhaozEngine.Tests.Gpu.NativeRendererWaterFieldTests.Bed;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererOceanTests(ITestOutputHelper output)
{
    const int Width = 176, Height = 120;

    // Adding it to a wave time is exact, and only then does managed evolve its rows for exactly the frame that draws them.
    // Its second frame knows no step yet and repeats the waves of the first, so each run starts with another sea.
    const float EvenStep = 1f / 64f;

    enum Bounded { None, Lake, Sea, SeaAlone }

    /// <summary>What lies beside and under the sea of a frame, and how its maps are sampled.</summary>
    readonly record struct Waters(WaterGridMode Grid, bool Turned = false, bool Lit = false, bool Shore = false,
        bool Lake = false, Bed Bed = Bed.None, bool Unseen = false, Bounded Surface = Bounded.None);

    static readonly Waters[] Frames =
    [
        new(CameraFocused), new(Clipmap, Lake: true), new(Clipmap, Lit: true, Lake: true, Bed: Bed.Lattice), new(Clipmap, Lit: true, Shore: true),
        new(Clipmap, Turned: true, Shore: true, Lake: true), new(Clipmap), new(CameraFocused), new(CameraFocused, Turned: true, Lake: true),
        new(CameraFocused, Turned: true, Lit: true, Shore: true), new(CameraFocused, Shore: true, Lake: true, Bed: Bed.Facets), new(CameraFocused, Lit: true),
        new(CameraFocused, Surface: Bounded.Lake), new(CameraFocused, Surface: Bounded.SeaAlone),
        new(Clipmap, Shore: true, Surface: Bounded.SeaAlone), new(Clipmap, Lit: true, Lake: true, Surface: Bounded.Sea),
    ];

    [NativeRendererCandidateTheory]
    [InlineData("hdr_bloom")]
    [InlineData("ldr")]
    [InlineData("hdr_msaa")]
    [InlineData("temporal")]
    [InlineData("orthographic")]
    [InlineData("far_origin")]
    [InlineData("combined")]
    public void AnOceanBesideALakeMatchesManagedOnEveryRoute(string route)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        var maps = new PairedOceanMaps(device, output, "ocean_" + route);
        var caustics = new PairedWaterCaustics(device, output, route);
        var shore = NativeRendererWaterFieldTests.Shore(24, NativeRendererWaterColumnTests.Centre(route), 0f);
        int recorded = 0;
        PairedRendererParity.Run(device, "ocean_" + route, Width, Height, scene =>
        {
            var draw = Arrange(scene, route);
            return frame =>
            {
                scene.Post.Water.Bathymetry = Frames[frame].Shore ? shore : null;
                draw(frame, Frames[frame]);
            };
        }, output, compareGolden: false, frames: Frames.Length, compareEveryFrame: true, compareBeforePixels: (managed, native, trace) =>
        {
            NativeRendererWaterTests.CompareWaterUploads(managed, native, trace);
            maps.Compare(managed, native);
            caustics.Compare(managed, native, trace);
        }, compareUploads: (managed, native, trace) =>
        {
            var frame = Frames[recorded++];
            CompareEnvironmentUploads(managed, native, trace);
            if (route == "temporal") PairedResolveState.Compare(managed, native, trace);
            Assert.Equal(frame.Lake ? new(2, 1, 1, 0, 1) : default, native.WaterCausticDiagnostics);
        });
        CheckValidation(device);
    }

    [NativeRendererCandidateTheory]
    [InlineData(32, 1, 60f)]
    [InlineData(32, 3, 1.5f)]
    [InlineData(64, 2, 60f)]
    [InlineData(64, 3, 60f)]
    [InlineData(128, 1, 1.5f)]
    [InlineData(128, 3, 60f)]
    [InlineData(256, 1, 60f)]
    [InlineData(256, 3, 1.5f)]
    public void EachShapeBuildsTheFoamOfManagedOnBothGrids(int resolution, int cascades, float depth)
    {
        const int Stretch = 5;
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        string name = $"ocean_{resolution}x{cascades}";
        var maps = new PairedOceanMaps(device, output, name);
        List<float> foam = [];
        PairedRendererParity.Run(device, name, Width, Height, scene =>
        {
            var draw = Arrange(scene, "hdr_bloom");
            var sea = scene.Post.Water.SeaState;
            (sea.CascadeResolution, sea.CascadeCount, sea.DepthMetres) = (resolution, cascades, depth);
            return frame =>
            {
                sea.Seed = frame == 0 ? 4 : 3;
                draw(frame, new(frame < Stretch ? CameraFocused : Clipmap));
            };
        }, output, compareGolden: false, frames: 2 * Stretch, compareEveryFrame: true, compareBeforePixels: (managed, native, trace) =>
        {
            NativeRendererWaterTests.CompareWaterUploads(managed, native, trace);
            maps.Compare(managed, native);
            foam.Add(maps.Foam);
        });
        // The levels of the clipmap are part of the shape, so its first frame starts without foam again.
        Assert.Equal(0f, foam[0]);
        Assert.True(foam[1] > 0f && foam[Stretch - 1] > 2f * foam[1]);
        Assert.InRange(foam[Stretch], float.Epsilon, .5f * foam[Stretch - 1]);
        CheckValidation(device);
    }

    static readonly float[] UnevenTimes = [5f, 5.004f, 5.25f, 5.25f, 4.75f, 64.75f];

    [NativeRendererCandidateTheory]
    [InlineData(CameraFocused)]
    [InlineData(Clipmap)]
    public void AnUnevenStepDrawsTheSeaOfItsOwnTime(WaterGridMode grid)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        string name = $"ocean_uneven_{grid}";
        var maps = new PairedOceanMaps(device, output, name);
        using var native = new View(device, RendererKind.Native);
        for (int frame = 0; frame < UnevenTimes.Length; frame++)
        {
            // The first drawn frame of a managed scene predicts nothing.
            using var managed = new View(device, RendererKind.Managed);
            var (expected, actual) = (managed.Draw(frame, grid), native.Draw(frame, grid));
            maps.Compare(managed.Scene, native.Scene);
            PairedPixelComparison.AssertWithinBar(NativeRendererMotionTests.PacketDigest(managed.Scene),
                NativeRendererMotionTests.PacketDigest(native.Scene), expected, actual, Width, Height, $"{name}_frame_{frame}",
                GoldenCompare.GoldenBackendToken(device.Backend), GoldenCompare.EvidenceDir(), output);

            var sea = native.Scene.Post.Water.SeaState;
            int side = sea.CascadeResolution;
            int[] texels = [0, 1, side / 2 + 3, side + 19, 7 * side + 11, side * side / 2 + side - 1, side * side - 1];
            for (int cascade = 0; cascade < sea.CascadeCount; cascade++)
                OceanReferenceMaps.AssertCascade(sea, cascade, UnevenTimes[frame], texels, PairedOceanMaps.Layer(native.Scene, cascade),
                    PairedOceanMaps.Layer(native.Scene, sea.CascadeCount + cascade));
        }
        CheckValidation(device);
    }

    /// <summary>One scene that draws the frames of the uneven run at their own wave time.</summary>
    sealed class View : IDisposable
    {
        readonly IGpuDevice _device;
        readonly IGpuTexture _texture;
        readonly IGpuFramebuffer _target;
        readonly Action<int, Waters> _draw;
        int _begun;

        internal View(IGpuDevice device, RendererKind renderer)
        {
            _device = device;
            _texture = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(Width, Height,
                GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
            _target = device.Factory.CreateFramebuffer(null, _texture);
            Scene = new Scene3D(device, _target.Outputs, renderer: renderer);
            if (renderer == RendererKind.Managed) Scene.EnableManagedFrameDigestCapture();
            _draw = Arrange(Scene, "hdr_bloom");
            // Foam depends on every frame before, so a fresh scene has none to compare.
            Scene.Post.Water.SeaState.FoamGain = 0f;
        }

        internal Scene3D Scene { get; }

        internal byte[] Draw(int frame, WaterGridMode grid)
        {
            for (; _begun <= frame; _begun++) Scene.Begin();
            _draw(frame, new(grid, Lake: true));
            Scene.EffectTimeSeconds = UnevenTimes[frame];
            Scene.PrepareFrame(Width, Height);
            using var commands = _device.Factory.CreateCommandList();
            using (GpuRecording.Open(_device, commands, nameof(NativeRendererOceanTests)))
                Scene.RenderInternal(commands, Width, Height, _target);
            _device.Submit(commands);
            return GpuReadback.ToRgba(_device, _texture, Width, Height);
        }

        public void Dispose()
        {
            _device.WaitForIdle();
            Scene.Dispose();
            _target.Dispose();
            _texture.Dispose();
        }
    }

    readonly record struct Step(int Seed, int Resolution = 64, int Cascades = 2, WaterGridMode Grid = CameraFocused,
        bool Dry = false, bool Unseen = false, float Jump = 0f, float Choppiness = 1.2f);

    // Managed predicts nothing across a jump, so the two last frames compare exactly while the foam meets both ends of its step.
    static readonly Step[] Path =
    [
        new(4), new(3), new(3), new(3), new(4), new(4), new(3), new(3, 128), new(3, 128), new(3, 128, 3), new(3, 128, 3),
        new(3, Grid: Clipmap), new(3, Grid: Clipmap), new(3, Grid: Clipmap, Dry: true), new(3, Grid: Clipmap, Dry: true),
        new(3, Grid: Clipmap), new(3, Grid: Clipmap, Unseen: true), new(3, Grid: Clipmap), new(3), new(3, Choppiness: -1f),
        new(3, Jump: 60f), new(3, Jump: -30f),
    ];

    [NativeRendererCandidateTheory]
    [InlineData("dropped")]
    [InlineData("refused")]
    [InlineData("later view")]
    public void TheSeaFollowsItsSettingsPastAViewThatNeverDraws(string unrecorded)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        string name = "ocean_path_" + unrecorded.Replace(' ', '_');
        var maps = new PairedOceanMaps(device, output, name);
        int recorded = 0;
        PairedRendererParity.Run(device, name, Width, Height, scene =>
        {
            var draw = Arrange(scene, "hdr_bloom");
            return step =>
            {
                if (step > 0)
                {
                    // Managed counts an ocean as a step of the foam when it prepares it, so its view that is never drawn has none.
                    if (scene.LastFrameRenderer == RendererKind.Native) Unrecorded(scene, step);
                    else if (unrecorded != "later view") scene.Begin();
                    scene.Begin();
                }
                Queue(step, Path[step]);
            };

            void Unrecorded(Scene3D native, int step)
            {
                if (unrecorded == "later view")
                {
                    var refusal = Assert.Throws<NativeRendererException>(() => NativeRendererMotionTests.RecordRepeat(device, native, Width, Height));
                    Assert.Equal((NativeRendererRefusal.LaterWaterView, NativeRendererFeature.Water), (refusal.Reason, refusal.Feature));
                    return;
                }
                native.Begin();
                if (unrecorded == "refused") RefusedNativeView.Request(native);
                Queue(step, new(9, 32, Grid: Clipmap));
                native.EffectTimeSeconds += 5f;
                native.PrepareFrame(Width, Height);
                if (unrecorded == "refused") RefusedNativeView.Refuse(device, native, RendererKind.Native, Width, Height);
            }

            void Queue(int frame, Step step)
            {
                var water = scene.Post.Water;
                var sea = water.SeaState;
                (sea.Seed, sea.CascadeResolution, sea.CascadeCount, sea.Choppiness) = (step.Seed, step.Resolution, step.Cascades, step.Choppiness);
                water.WaveSource = step.Dry ? WaterWaveSource.Procedural : WaterWaveSource.FftOcean;
                draw(frame, new(step.Grid, Lake: step.Dry || step.Unseen, Unseen: step.Unseen));
                // The wave time of the ocean stands while it is off. The foam of the next one grows by one step all the same.
                scene.EffectTimeSeconds = 2f + Path[..frame].Count(earlier => !earlier.Dry) * EvenStep + (step.Dry ? 1f : 0f)
                    + Path[..(frame + 1)].Sum(passed => passed.Jump);
            }
        }, output, compareGolden: false, frames: Path.Length, compareEveryFrame: true, repeatRender: step => step > 0,
            compareBeforePixels: (managed, native, trace) =>
            {
                NativeRendererWaterTests.CompareWaterUploads(managed, native, trace);
                if (!Path[recorded++].Dry) maps.Compare(managed, native);
            });
        CheckValidation(device);
    }

    [NativeRendererCandidateTheory]
    [InlineData(CameraFocused)]
    [InlineData(Clipmap)]
    public void TheShoreShowsInThePixelsAndFollowsItsField(WaterGridMode grid)
    {
        const int Bare = 0, Shoaling = 1, Breaking = 2, Edited = 3, Replaced = 4, Resized = 5, Returned = 6, Off = 7;
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        WaterBathymetry first = NativeRendererWaterFieldTests.Shore(24, default, 0f), second = NativeRendererWaterFieldTests.Shore(24, default, 1.6f),
            third = NativeRendererWaterFieldTests.Shore(40, default, 3.1f);
        bool edited = false;
        List<byte[]> pictures = [];
        PairedRendererParity.Run(device, $"ocean_shore_{grid}", Width, Height, scene =>
        {
            var draw = Arrange(scene, "hdr_bloom");
            var water = scene.Post.Water;
            // Waves this low break in water that is barely deeper than nothing at the usual index.
            water.SurfBreakerIndex = .3f;
            return step =>
            {
                if (step == Edited && !edited)
                {
                    // Both scenes read this one object.
                    edited = true;
                    first.FillFromGround((x, z) => .4f * MathF.Cos(x + z) - .3f, 0f);
                }
                water.Bathymetry = step switch { Bare or Off => null, Replaced => second, Resized => third, _ => first };
                water.SurfStrength = step < Breaking ? 0f : 1f;
                // The wave time and the camera stand, so only the shore can change the picture.
                draw(0, new(grid));
            };
        }, output, compareGolden: false, frames: Off + 1, compareEveryFrame: true, captureComparison: pictures.Add,
            compareBeforePixels: NativeRendererWaterTests.CompareWaterUploads);
        for (int step = Shoaling; step <= Off; step++)
        {
            var change = PairedPixelComparison.Compare(0, 0, pictures[step - 1], pictures[step], Width, Height);
            output.WriteLine($"ocean_shore_{grid} step {step} changed {change.PixelsAboveBar} pixels by up to {change.MaxChannelDifference}/255.");
            Assert.True(change.PixelsAboveBar > Width * Height / 100);
        }
        Assert.Equal(pictures[Bare], pictures[Off]);
        Assert.Equal(pictures[Edited], pictures[Returned]);
        CheckValidation(device);
    }

    [NativeRendererCandidateTheory]
    [InlineData("another shore")]
    [InlineData("no shore")]
    [InlineData("another sea")]
    public void AViewDrawsTheWaterItAsksForPastWhatItsCameraSets(string change)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        string name = "ocean_camera_" + change.Replace(' ', '_');
        var maps = new PairedOceanMaps(device, output, name);
        WaterBathymetry[] shores = [NativeRendererWaterFieldTests.Shore(24, default, 0f), NativeRendererWaterFieldTests.Shore(24, default, 1.6f)];
        var returned = new Dictionary<Scene3D, int>();
        int recorded = 0;
        PairedRendererParity.Run(device, name, Width, Height, scene =>
        {
            var draw = Arrange(scene, "hdr_bloom");
            var camera = scene.CameraOverride!;
            return frame =>
            {
                Ask(scene, frame);
                draw(frame, new(CameraFocused));
                // Only a camera that arrives after Begin gets an origin back that it did not have.
                scene.CameraOverride = new HandedBackCamera(camera)
                {
                    HandedBack = () =>
                    {
                        returned[scene] = frame + 1;
                        if (change == "another sea") scene.Post.Water.SeaState.WindSpeed = Wind(frame + 1);
                        else scene.Post.Water.Bathymetry = change == "no shore" ? null : shores[(frame + 1) % 2];
                    },
                };
            };
        }, output, compareGolden: false, frames: 4, compareEveryFrame: true, compareBeforePixels: (managed, native, trace) =>
        {
            Assert.Equal(recorded + 1, returned[native]);
            // The maps are compared with the settings of the scene, so they have to be the ones the view asked for.
            Ask(native, recorded++);
            NativeRendererWaterTests.CompareWaterUploads(managed, native, trace);
            NativeRendererWaterFieldTests.CompareShore(device, managed, native);
            maps.Compare(managed, native);
        });
        CheckValidation(device);

        void Ask(Scene3D scene, int frame)
        {
            var water = scene.Post.Water;
            (water.Bathymetry, water.SeaState.WindSpeed) = (shores[frame % 2], Wind(frame));
        }

        static float Wind(int frame) => frame % 2 == 0 ? 5f : 9f;
    }

    /// <summary>The ground of the column rows below a sea of small waves, small enough for its tiles to repeat in view.</summary>
    static Action<int, Waters> Arrange(Scene3D scene, string route)
    {
        var at = NativeRendererWaterColumnTests.Centre(route);
        var ground = NativeRendererWaterColumnTests.Ground(scene, route);
        scene.Post.LightDirection = new Vector3(-.4f, -.7f, .6f);
        var water = scene.Post.Water;
        water.WaveSource = WaterWaveSource.FftOcean;
        var sea = water.SeaState = new WaterSeaState
        {
            WindSpeed = 5f, WindDirectionDegrees = 40f, FetchKilometres = .6f, SwellDirectionDegrees = 75f, Choppiness = 1.2f, Seed = 3,
            CascadeCount = 3, CascadeTileMetres = 14f, CascadeTileRatio = 3.3f, CascadeResolution = 64,
            FoamGain = 6f, FoamJacobianBias = .9f, FoamDissipationPerSecond = .7f,
            OnshoreFocusPoint = new Vector2(at.X + 1f, at.Z + 9f), OnshoreFocusSectors = 9, DomainWarpWavelengthMetres = 30f,
        };
        WaterOpticsHandle[] beds = [default, scene.LoadWaterOpticsField(NativeRendererWaterFieldTests.Lattice()),
            scene.LoadWaterOpticsTriangles(NativeRendererWaterFieldTests.Facets())];
        var lake = new WaterLook { WaveSource = WaterWaveSource.Procedural, Clarity = .9f, WaterColor = new Color(.3f, .26f, .14f), FoamStrength = 1.4f };
        var sound = new WaterLook { WaveSource = WaterWaveSource.FftOcean, DeepColor = new Color(.05f, .3f, .12f, 1f), Opacity = .9f };
        var bounded = BoundedWaterMeshes.Load(scene);
        return (frame, waters) =>
        {
            water.GridMode = waters.Grid;
            (water.WaterColumnLight, water.UnderwaterCaustics) = (waters.Lit, waters.Lake);
            (sea.OnshoreFocusStrength, sea.DomainWarpMetres) = waters.Turned ? (.6f, 1.5f) : (0f, 0f);
            sea.CascadeRotationDegrees = waters.Turned ? new Vector3(0f, 19f, 37f) : default;
            ground(frame);
            scene.EffectTimeSeconds = 2f + frame * EvenStep;
            if (waters.Surface != Bounded.SeaAlone) Water(new(0f, 0f, waters.Unseen ? -40f : 3f), 6f, null, Bed.None);
            if (waters.Lake) Water(new(-2f, .3f, 4.6f), 1.3f, lake, waters.Bed);
            if (waters.Surface != Bounded.None)
                scene.DrawWater(new WaterSurfaceMesh(bounded.Raised, new RenderAnchor((long)at.X, (long)at.Y, (long)at.Z),
                    Matrix4x4.CreateScale(1.2f, 1f, 1.2f) * Matrix4x4.CreateTranslation(.4f, .1f, .8f),
                    waters.Surface == Bounded.Lake ? lake : sound));

            void Water(Vector3 offset, float halfExtent, WaterLook? look, Bed bed)
            {
                var centre = at + offset;
                scene.DrawWater(new WaterPlane(centre.X, centre.Y, centre.Z, halfExtent, halfExtent * .8f, look: look,
                    optics: bed == Bed.None ? default : NativeRendererWaterFieldTests.Bind(beds[(int)bed], bed, centre), floorY: at.Y - 2.7f));
            }
        };
    }
}

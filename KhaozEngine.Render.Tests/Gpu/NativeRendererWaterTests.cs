using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.Render3D;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Native.Interop.khaoz_render_diagnostic_kind;
using static KhaozEngine.Native.Interop.khaoz_render_image_kind;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;
using static KhaozEngine.Tests.Gpu.NativeRendererMotionTests;
using PlaneRoute = KhaozEngine.Render3D.Rendering.WaterRenderer.PlaneRoute;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererWaterTests(ITestOutputHelper output)
{
    const int Width = 176, Height = 120;
    const int SlotBytes = 1280, PayloadBytes = 1136, SurfaceSlotBytes = 256;
    const int Dry = 2, Unseen = 3, Crowded = 4, Flat = 5;

    internal const string SnapshotFixture = nameof(GoldenSnapshotTests.Golden3D_Water);

    [NativeRendererCandidateTheory]
    [InlineData("scene3d_water")]
    [InlineData("scene3d_sky_two_discs")]
    [InlineData("scene3d_water_grid_focus")]
    [InlineData("scene3d_fftocean")]
    public void WaterGoldenMatchesManagedAndGolden(string label)
    {
        using var gpu = OpenCandidate();
        int captures = 0;
        byte[] Capture(int width, int height, Action<Scene3D> setup, Action<Scene3D> draw, int frames)
        {
            byte[] pixels = [];
            bool golden = captures++ == 0;
            PairedRendererParity.Run(gpu.GpuDevice, golden ? label : $"{label}_{captures}", width, height, scene =>
            {
                setup(scene);
                return _ => draw(scene);
            }, output, compareGolden: golden, frames: frames, compareEveryFrame: true,
                compareUploads: CompareWaterUploads, captureComparison: native => pixels = native);
            return pixels;
        }
        switch (label)
        {
            case "scene3d_water":
                var snapshots = new GoldenSnapshotTests(output)
                {
                    VerifyCapture = (width, height, setup, draw, frames, _) =>
                    {
                        Capture(width, height, setup, scene => draw(scene, 0), frames);
                        throw new NativeGoldenCapture.Verified();
                    },
                };
                Assert.Throws<NativeGoldenCapture.Verified>(() =>
                    NativeGoldenCapture.Run(snapshots, SnapshotFixture, alternate: false));
                break;
            case "scene3d_sky_two_discs":
                new SkyWorldHorizonGoldenTests { CaptureOverride = Capture }
                    .Golden3D_SkyTwoDiscs_BothShowAndBothReflectInWater();
                break;
            case "scene3d_fftocean":
                new OceanFftGoldenTests { CaptureOverride = Capture }.Golden3D_FftOcean();
                break;
            default:
                new WaterGridFocusGoldenTests { CaptureOverride = Capture }
                    .Golden3D_LargeWaterPlaneUsesTheDefaultOffCentreGridFocus();
                break;
        }
        CheckValidation(gpu.GpuDevice);
    }

    [NativeRendererCandidateTheory]
    [InlineData("palette")]
    [InlineData("atmosphere")]
    [InlineData("msaa_atmosphere")]
    [InlineData("hdr_bloom")]
    [InlineData("ldr_msaa")]
    [InlineData("supersampled")]
    [InlineData("below")]
    [InlineData("far_origin")]
    public void PlanesMatchManagedOnEveryRoute(string route)
    {
        using var gpu = OpenCandidate();
        PairedRendererParity.Run(gpu.GpuDevice, "water_" + route, Width, Height, scene => Arrange(scene, route), output,
            compareGolden: false, frames: Flat + 1, compareEveryFrame: true,
            verifyFrame: scene => Assert.Equal(route.Contains("msaa", StringComparison.Ordinal) ? 4 : 1, scene.RenderTargetSampleCount),
            compareUploads: (managed, native, trace) =>
            {
                CompareWaterUploads(managed, native, trace);
                CompareEnvironmentUploads(managed, native, trace);
                PlaneRoute[] routes = [.. Enumerable.Range(0, managed.WaterPlaneCount).Select(managed.WaterRouteForTests)];
                output.WriteLine($"water_{route} drew [{string.Join(", ", routes)}] with {native.LastFrameStats.DrawCalls} draws.");
                if (routes.Length > 2)
                    Assert.Equal([PlaneRoute.FocusedGrid, PlaneRoute.Culled, PlaneRoute.FlatQuad, PlaneRoute.FocusedGrid,
                        PlaneRoute.FlatQuad], routes[..5]);
            });
        CheckValidation(gpu.GpuDevice);
    }

    [NativeRendererCandidateTheory]
    [InlineData(TemporalUpscale.Native, TemporalHistoryDetail.Display)]
    [InlineData(TemporalUpscale.Quality, TemporalHistoryDetail.Fine)]
    [InlineData(TemporalUpscale.Balanced, TemporalHistoryDetail.Display)]
    [InlineData(TemporalUpscale.Performance, TemporalHistoryDetail.Fine)]
    public void MovingWaterResolvesLikeManaged(TemporalUpscale preset, TemporalHistoryDetail detail)
    {
        using var gpu = OpenCandidate();
        PairedRendererParity.Run(gpu.GpuDevice, $"water_temporal_{preset}_{detail}", Width, Height, scene =>
        {
            var draw = Arrange(scene, "temporal");
            var quality = scene.Post.Quality;
            quality.AntiAliasing = AntiAliasing.Temporal;
            scene.Post.Temporal.Upscale = preset;
            scene.Post.Temporal.HistoryDetail = detail;
            return draw;
        }, output, compareGolden: false, frames: 8, compareEveryFrame: true, compareUploads: (managed, native, trace) =>
        {
            CompareWaterUploads(managed, native, trace);
            var state = PairedResolveState.Compare(managed, native, trace);
            Assert.Equal(detail == TemporalHistoryDetail.Fine, state!.Value.history_detail != 0);
        });
        CheckValidation(gpu.GpuDevice);
    }

    [NativeRendererCandidateTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void WaterCoversLitShadowedAndDecalledGround(bool temporal)
    {
        using var gpu = OpenCandidate();
        PairedRendererParity.Run(gpu.GpuDevice, "water_combined" + (temporal ? "_temporal" : ""), Width, Height, scene =>
        {
            var draw = Arrange(scene, "atmosphere");
            var post = scene.Post;
            post.Bloom.Enabled = true;
            post.Outline = true;
            post.Quality.AntiAliasing = temporal ? AntiAliasing.Temporal : AntiAliasing.Off;
            post.Quality.Shadows.Mode = ShadowMode.ShadowMap;
            post.AmbientOcclusion.Enabled = true;
            post.AmbientOcclusion.RadiusMeters = 1f;
            var tube = SkinnedMeshBuilder.BuildTube(.3f, 1.9f, 8, 8, 4, Axis.Y);
            var wader = scene.LoadSkinnedMesh(tube);
            return frame =>
            {
                draw(frame);
                scene.UseGpuSkinning = frame % 2 == 0;
                scene.DrawSkinned(new SkinnedInstanceDraw(wader, Matrix4x4.CreateTranslation(-2.6f, -1.55f, 1.6f)) { CastsShadows = false },
                    MotionTestScene.Bent(tube, .06f * frame));
                scene.AddLight(new Vector3(1.2f, 1.1f, 3f), new Color(1f, .6f, .3f), 4f, 1.4f);
                for (int i = 0; i < 4; i++)
                {
                    var decal = NativeRendererDecalTests.Decal(i, frame);
                    decal.Center += new Vector3(0f, -1.55f, 3f);
                    scene.DrawGroundDecal(decal);
                }
            };
        }, output, compareGolden: false, frames: 6, compareEveryFrame: true, compareUploads: (managed, native, trace) =>
        {
            CompareWaterUploads(managed, native, trace);
            CompareEnvironmentUploads(managed, native, trace);
            NativeRendererDecalTests.CompareDecalUploads(managed, native, trace);
            NativeRendererAmbientOcclusionTests.CompareOcclusion(managed, native, trace);
            if (temporal) PairedResolveState.Compare(managed, native, trace);
            Assert.True(native.LastShadowPassDiagnostics.Active);
        });
        CheckValidation(gpu.GpuDevice);
    }

    [NativeRendererCandidateTheory]
    [InlineData("dropped")]
    [InlineData("later view")]
    public void AViewOfWaterThatNeverDrawsLeavesTheNextFrameAlone(string unrecorded)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        PairedRendererParity.Run(device, "water_" + unrecorded.Replace(' ', '_'), Width, Height, scene =>
        {
            var draw = Arrange(scene, "palette");
            return frame =>
            {
                if (frame == 1)
                {
                    if (unrecorded == "dropped")
                    {
                        scene.Begin();
                        draw(Crowded);
                        scene.PrepareFrame(Width, Height);
                    }
                    else if (scene.LastFrameRenderer == RendererKind.Native)
                    {
                        ulong prepared = PacketDigest(scene);
                        var refusal = Assert.Throws<NativeRendererException>(() => RecordRepeat(device, scene, Width, Height));
                        Assert.Equal((NativeRendererRefusal.LaterWaterView, NativeRendererFeature.Water),
                            (refusal.Reason, refusal.Feature));
                        Assert.Equal(prepared, PacketDigest(scene));
                    }
                    scene.Begin();
                }
                draw(frame);
            };
        }, output, compareGolden: false, frames: 2, compareEveryFrame: true, compareUploads: CompareWaterUploads,
            repeatRender: frame => frame == 1);
        CheckValidation(device);
    }

    static Action<int> Arrange(Scene3D scene, string route)
    {
        var post = scene.Post;
        post.UseSmoothPreset();
        post.RenderScale = RenderScale.MatchViewport;
        post.Supersample = route == "supersampled" ? 2f : 1f;
        post.Hdr.Enabled = route != "ldr_msaa";
        post.Bloom.Enabled = route == "hdr_bloom";
        post.Outline = route is "hdr_bloom" or "ldr_msaa";
        post.Quality.AntiAliasing = route.Contains("msaa", StringComparison.Ordinal) ? AntiAliasing.Msaa(4) : AntiAliasing.Off;
        post.Background = route is "ldr_msaa" or "temporal" ? BackgroundMode.Sky : BackgroundMode.Solid;
        post.Atmosphere.Enabled = route.EndsWith("atmosphere", StringComparison.Ordinal);
        post.BackgroundColor = new Color(.12f, .16f, .22f, 1f);
        post.LightDirection = new Vector3(-.4f, -.7f, .6f);
        var sky = post.Sky;
        sky.Anchor = SunAnchor.World;
        sky.Horizon = SkyHorizon.World;
        sky.HorizonColor = new Color(.85f, .55f, .35f, 1f);
        sky.ZenithColor = new Color(.12f, .22f, .55f, 1f);
        sky.GroundColor = new Color(.16f, .22f, .12f, 1f);
        sky.SunDirectionOverride = new Vector3(.12f, .22f, 1f);
        sky.SunRadius = .09f;
        sky.HaloStrength = .5f;
        sky.ExtraDiscs.Add(new SkyDisc
        {
            Direction = new Vector3(-.5f, .4f, 2f), Color = new Color(.8f, .86f, 1f, .9f), Radius = .06f, HaloFalloff = .05f,
        });

        var water = post.Water;
        // An Apple GPU did not repeat its pixels at steep crests, probably through the derivatives at mesh edges.
        // So no crest hides water here and no fade reads the footprint.
        water.SwellAmplitude = .03f;
        water.SwellWavelength = 3.4f;
        water.WaveScale = .8f;
        water.ShoreFadeDistance = .3f;
        water.FootprintSamples = 0f;
        water.ShoalingDepthScale = 1.3f;
        water.SurfBandWidth = 1.6f;
        var pond = new WaterLook
        {
            SwellAmplitude = 0f, DeepColor = new Color(.05f, .3f, .12f, 1f), ShallowColor = new Color(.4f, .7f, .3f, 1f),
            WaveScale = .4f, Opacity = .85f, GlintRoughness = .4f, ShoalingStrength = 1.5f, SurfStrength = -.5f,
            SwellComponents = 0, RippleComponents = 20,
        };
        var rapids = new WaterLook
        {
            SwellAmplitude = .04f, SwellWavelength = 1.7f, SwellDirectionDegrees = 110f, SwellComponents = 11,
            SwellSteepness = .45f, SwellSpeed = .8f, SwellSeed = 1.7f, RippleComponents = 0, RippleSeed = 2.9f,
            ShoalingStrength = .7f, SurfStrength = .4f,
            FoamStrength = 1.4f, FoamCrestCoverage = .9f, DeepColor = new Color(.3f, .1f, .35f, 1f),
        };

        var at = route == "far_origin" ? new Vector3(180000f, 40f, -260000f) : Vector3.Zero;
        scene.RenderOrigin = route == "far_origin" ? at + new Vector3(16f, 0f, 16f) : new Vector3(-8f, 1f, 4f);
        bool below = route == "below";
        var camera = new FlyCamera3D
        {
            AspectRatio = (float)Width / Height, NearPlane = .1f, FarPlane = 120f, Pitch = below ? .16f : -.3f,
        };
        scene.CameraOverride = camera;
        var floor = scene.LoadMesh(MeshPrimitives.Tile(14f, .1f));
        var box = scene.LoadMesh(MeshPrimitives.Box(1.4f));
        return frame =>
        {
            camera.Position = at + new Vector3(-.4f + frame * .11f, below ? -.7f : 2.4f, -5f + frame * .05f);
            camera.Yaw = frame * .012f;
            scene.EffectTimeSeconds = .4f + frame * .17f;
            scene.Draw(floor, Matrix4x4.CreateTranslation(at + new Vector3(0f, -1.6f, 3f)), new Color(.5f, .46f, .36f));
            scene.Draw(new RigidInstanceDraw(box, Matrix4x4.CreateRotationY(.5f)
                * Matrix4x4.CreateTranslation(at + new Vector3(1.4f, -.2f + frame * .03f, 2.6f)))
                { Tint = new Color(.8f, .35f, .2f), Motion = MotionKey.From(9) });
            if (frame == Dry) return;
            if (frame == Unseen)
            {
                Water(0f, 0f, -40f, 2f, null);
                return;
            }
            // The rim of the reflected physical sun did the same, so only flat water reflects it.
            if (post.Atmosphere.Enabled) water.SkyReflectionSunStrength = frame == Flat ? 1f : 0f;
            if (frame == Flat)
            {
                Water(0f, 0f, 3f, 6f, pond);
                Water(2.2f, .8f, 6f, 1.4f, pond);
                return;
            }
            Water(0f, 0f, 3f, 6f, null);
            Water(0f, 0f, -40f, 2f, rapids);
            Water(-1.6f, .45f, 3.4f, 1.9f, pond);
            Water(2.9f, .2f, 1.2f, 1.6f, rapids);
            Water(2.2f, .8f, 6f, 1.4f, pond);
            if (frame != Crowded) return;
            for (int i = 0; i < 6; i++)
                Water(-4f + i * 1.6f, .1f + i * .06f, 5f + i * .5f, .7f, i % 2 == 0 ? pond : rapids);

            void Water(float x, float y, float z, float halfExtent, WaterLook? look) =>
                scene.DrawWater(new WaterPlane(at.X + x, at.Y + y, at.Z + z, halfExtent, halfExtent * .8f, look: look));
        };
    }

    internal static void CompareWaterUploads(Scene3D managed, Scene3D native, RecordingGpuCommandList trace)
    {
        byte[] uploaded = Uploaded(KHAOZ_RENDER_IMAGE_WATER_SLOTS), slots = Image(KHAOZ_RENDER_IMAGE_WATER_SLOTS);
        int planes = managed.WaterPlaneCount, bodies = planes + managed.BoundedWaterCount;
        Assert.Equal(bodies * SlotBytes, slots.Length);
        for (int i = 0; i < bodies; i++)
        {
            var slot = slots.AsSpan(i * SlotBytes, SlotBytes);
            if (i < planes && managed.WaterRouteForTests(i) == PlaneRoute.Culled) Assert.False(slot.ContainsAnyExcept((byte)0));
            else Assert.Equal(uploaded.AsSpan(i * SlotBytes, PayloadBytes).ToArray(), slot[..PayloadBytes].ToArray());
        }
        // Managed uploads what its buffer holds, also behind the last surface.
        byte[] transforms = Image(KHAOZ_RENDER_IMAGE_WATER_SURFACE_TRANSFORMS);
        Assert.Equal(managed.BoundedWaterCount * SurfaceSlotBytes, transforms.Length);
        Assert.Equal(Uploaded(KHAOZ_RENDER_IMAGE_WATER_SURFACE_TRANSFORMS).AsSpan(0, transforms.Length).ToArray(), transforms);
        Assert.Equal(Uploaded(KHAOZ_RENDER_IMAGE_WATER_QUADS), Image(KHAOZ_RENDER_IMAGE_WATER_QUADS));
        Assert.Equal(Uploaded(KHAOZ_RENDER_IMAGE_WATER_GRIDS), Image(KHAOZ_RENDER_IMAGE_WATER_GRIDS));
        var clipmap = managed.ManagedClipmapUploadBuffers;
        Assert.Equal(UploadedTo(clipmap.Vertices), Recorded(KHAOZ_RENDER_DIAGNOSTIC_WATER_CLIPMAP_VERTICES));
        Assert.Equal(UploadedTo(clipmap.Indices), Recorded(KHAOZ_RENDER_DIAGNOSTIC_WATER_CLIPMAP_INDICES));

        byte[] Uploaded(khaoz_render_image_kind kind) => UploadedTo(managed.ManagedFrameUploadBuffer(kind));

        byte[] UploadedTo(IGpuBuffer? buffer) =>
            [.. trace.Uploads.Where(upload => buffer is not null && ReferenceEquals(upload.Buffer, buffer))
                .SelectMany(upload => upload.Data!)];

        byte[] Recorded(khaoz_render_diagnostic_kind kind)
        {
            var bytes = new byte[native.CopyNativeRecordedDiagnostics((uint)kind, [])];
            if (bytes.Length != 0) Assert.Equal(bytes.Length, native.CopyNativeRecordedDiagnostics((uint)kind, bytes));
            return bytes;
        }

        byte[] Image(khaoz_render_image_kind kind)
        {
            var bytes = new byte[native.CopyNativePackedImage(kind, [])];
            Assert.Equal(bytes.Length, native.CopyNativePackedImage(kind, bytes));
            return bytes;
        }
    }
}

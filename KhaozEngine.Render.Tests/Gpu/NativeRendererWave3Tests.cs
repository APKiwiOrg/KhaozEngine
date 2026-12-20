using System;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Rendering;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Native.Interop.khaoz_render_diagnostic_kind;
using static KhaozEngine.Native.Interop.khaoz_render_image_kind;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererWave3Tests(ITestOutputHelper output)
{
    private const int Width = 160;
    private const int Height = 112;
    private const int Frames = 4;
    private const int LightCount = 20;
    private const int Cascades = 3;
    private const int FogShadowSamples = 8;

    [NativeRendererCandidateTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void PointShadowsAndSkyMatchManagedWithPostFilters(bool hdr)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        var device = gpu.GpuDevice;
        if (device is CppGpuDevice vulkan) Assert.True(vulkan.ValidationState.Armed);

        string label = hdr ? "wave3_hdr" : "wave3_ldr";
        var shadows = new ShadowSettings
        {
            Mode = hdr ? ShadowMode.ShadowMap : ShadowMode.Off,
            ShadowMapResolution = 256,
            ShadowCascadeCount = Cascades,
            ShadowNearDistance = 8f,
            ShadowMaxDistance = 42f,
        };
        var look = hdr ? NativeRendererPostTests.MakeLook() : null;
        int observed = 0;
        PairedRendererParity.Run(device, label, Width, Height, scene => Setup(scene, look), output,
            compareGolden: false, frames: Frames, shadows: shadows, compareCascadeUploads: hdr,
            compareEveryFrame: true, compareUploads: (managed, native, trace) =>
            {
                PairedPointLightUploads.Compare(managed, native, trace, comparePreparedLights: false);
                PairedPointShadowUploads.Compare(managed, native, trace, compareAtlas: false);
                NativeRendererAtmosphereTests.CompareEnvironmentUploads(managed, native, trace);
                if (hdr)
                {
                    Span<byte> atmosphereUpload = stackalloc byte[(int)AtmosphereRenderer.UboBytes];
                    Assert.Equal(atmosphereUpload.Length,
                        native.CopyNativePackedImage(KHAOZ_RENDER_IMAGE_ATMOSPHERE, atmosphereUpload));
                    Assert.Equal(new Vector4(1, 0, FogShadowSamples, 0),
                        MemoryMarshal.Read<AtmosphereRenderer.AtmosphereUbo>(atmosphereUpload).FogShadow);
                }
                Assert.Equal(hdr, managed.ManagedGradeAtlas is not null);
                NativeRendererPostTests.ComparePostUploads(device, managed, native, trace, fxaa: true);
                Assert.Null(native.ColorGradeFailure);

                var work = native.LastShadowPassDiagnostics;
                var grid = native.PointLightClusters;
                var atlas = native.ResolvedPointShadows;
                var atmosphere = managed.AtmosphereForTests;
                khaoz_render_atmosphere_counts counts = default;
                var bytes = MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref counts, 1));
                Assert.Equal(bytes.Length, native.CopyNativeRecordedDiagnostics((uint)KHAOZ_RENDER_DIAGNOSTIC_ATMOSPHERE_COUNTS, bytes));
                Assert.Equal((uint)atmosphere.StaticBuildCount, counts.static_builds);
                Assert.Equal((uint)atmosphere.SkyViewDrawCount, counts.sky_view_draws);
                Assert.Equal(hdr, counts.sky_view_draws > 0);
                Assert.Equal(hdr ? 4 : 1, native.RenderTargetSampleCount);
                Assert.Equal(hdr, work.Active);
                if (hdr) Assert.Equal(Cascades, work.CascadeCount);
                Assert.Equal(LightCount, grid.SubmittedLightCount);
                Assert.False(grid.HasFallbackClusters);
                Assert.True(grid.LightReferenceCount > 0);
                output.WriteLine($"{label} frame {observed} recorded {native.RenderTargetSampleCount}x MSAA, " +
                    $"{grid.SubmittedLightCount} lights, {grid.ClusterCount} clusters, {grid.LightReferenceCount} references, " +
                    $"{native.PointShadowedLights} shadowed lights, {atlas.MaxShadowedLights} base and " +
                    $"{atlas.TransientAtlasRows} transient rows, {work.PointDynamicRenders} dynamic renders, " +
                    $"{work.PointFaceDrawCalls} point face draws, {work.PointTransientDemand} transient demand, " +
                    $"{work.PointTransientRowsRendered} transient rows rendered, " +
                    $"{work.PointStaticTransientRigidDrawCalls} transient rigid draws, " +
                    $"{work.PointRigidFallbackRowsRendered} fallback and {work.PointRigidTransitionRowsRendered} transition rows, " +
                    $"{counts.static_builds} static LUT builds and {counts.sky_view_draws} sky-view draws.");

                int frame = observed++;
                Assert.Equal(frame > 0, atlas.Enabled);
                Assert.Equal(frame > 1, atlas.TransientAtlasRows > 0);
                Assert.Equal(frame == 0 ? 0 : 2, native.PointShadowedLights);
                if (frame > 0)
                {
                    Assert.True(work.PointDynamicRenders > 0);
                    Assert.True(work.PointTransientDemand > 0);
                    Assert.Equal(frame == 1, work.PointRigidFallbackRowsRendered > 0);
                    Assert.Equal(frame == 2, work.PointRigidTransitionRowsRendered > 0);
                    Assert.Equal(frame > 1, work.PointTransientRowsRendered > 0);
                    Assert.Equal(frame > 1, work.PointStaticTransientRigidDrawCalls > 0);
                }
            });

        Assert.Equal(Frames, observed);
        if (device is CppGpuDevice validated) Assert.Equal(0u, validated.ValidationState.Errors);
    }

    internal static Action<int> Setup(Scene3D scene, ColorGradeLut? look)
    {
        bool hdr = look is not null;
        var post = scene.Post;
        post.UseSmoothPreset();
        post.RenderScale = RenderScale.MatchViewport;
        post.Hdr.Enabled = hdr;
        post.Hdr.Exposure = .92f;
        post.Background = BackgroundMode.Sky;
        post.Sky.Anchor = SunAnchor.World;
        post.Sky.Horizon = SkyHorizon.World;
        post.Sky.HorizonColor = new Color(.58f, .35f, .24f, 1f);
        post.Sky.ZenithColor = new Color(.18f, .34f, .58f, 1f);
        post.Sky.SunColor = new Color(1f, .87f, .56f, 1f);
        post.Sky.SunRadius = hdr ? .045f : .12f;
        var sun = new Vector3(.3f, .12f, 1f);
        post.Sky.SunDirectionOverride = sun;
        post.LightDirection = -sun;
        post.LightColor = new Color(.27f, .22f, .18f, 1f);
        post.AmbientColor = new Color(.14f, .13f, .15f, 1f);

        post.Atmosphere.Enabled = hdr;
        post.Atmosphere.SunAngularRadiusRadians = .045f;
        post.Atmosphere.HazeDensityPerKm = .75f;
        post.Atmosphere.HazeScaleHeightKm = 15f;
        post.Atmosphere.AerialShadowSamples = FogShadowSamples;
        post.Quality.AntiAliasing = hdr ? AntiAliasing.Msaa(4, postFxaa: true) : AntiAliasing.Fxaa;
        var budget = post.Quality.Shadows.PointShadows;
        budget.Enabled = true;
        budget.FaceResolution = 64;
        budget.MaxShadowedLights = 2;
        post.Bloom.Enabled = true;
        post.Bloom.Threshold = hdr ? .7f : .46f;
        post.Bloom.Knee = .18f;
        post.Bloom.Intensity = .6f;
        post.Bloom.Radius = 4;
        post.Outline = hdr;
        if (hdr)
        {
            post.ColorGrade.Look = look;
            post.ColorGrade.Strength = .5f;
        }
        else
        {
            post.Sky.ExtraDiscs.Add(new SkyDisc
            {
                Direction = new Vector3(-.38f, .24f, 1f),
                Radius = .055f,
                Color = new Color(.76f, .86f, 1f, .8f),
                HaloFalloff = .04f,
            });
            post.Quantize = true;
            post.Dither = true;
            post.ActivePalette = new Palette("Wave three",
                [Color.Black, new(.09f, .19f, .28f, 1f), new(.19f, .27f, .36f, 1f),
                 new(.34f, .36f, .29f, 1f), new(.54f, .43f, .37f, 1f),
                 new(.74f, .66f, .47f, 1f), new(.86f, .85f, .71f, 1f), Color.White]);
        }

        var camera = new FlyCamera3D { AspectRatio = (float)Width / Height, NearPlane = .25f, FarPlane = 65f };
        scene.CameraOverride = camera;
        var floor = scene.LoadMesh(MeshPrimitives.Plane(34f, 34f));
        var box = scene.LoadMesh(MeshPrimitives.Box());
        return frame =>
        {
            camera.Position = new Vector3(frame * .32f, 3.4f, -9f + frame * .25f);
            camera.Yaw = frame * .048f;
            camera.Pitch = -.17f;
            scene.Draw(floor, Matrix4x4.Identity, new Color(.59f, .54f, .46f, 1f));
            scene.Draw(box, Matrix4x4.CreateScale(.6f, 2.4f, 3.5f) * Matrix4x4.CreateTranslation(2.1f, 1.2f, 1.5f),
                new Color(.34f, .57f, .67f));
            scene.Draw(new RigidInstanceDraw(box, Matrix4x4.CreateScale(1.3f, 1.7f, 1.1f)
                * Matrix4x4.CreateTranslation(.25f + frame * .28f, .85f, -.5f + frame * .5f))
            {
                ShadowMobility = ShadowCasterMobility.Dynamic,
                Tint = new Color(.66f, .38f, .23f),
            });
            scene.Draw(box, Matrix4x4.CreateScale(.76f) * Matrix4x4.CreateTranslation(-1.8f, .38f, 2.1f),
                Color.Black, Material.Glowing(new Color(hdr ? 2.8f : .96f, .81f, .42f)));
            SubmitLights(scene, frame);
        };
    }

    private static void SubmitLights(Scene3D scene, int frame)
    {
        for (int index = 0; index < LightCount; ++index)
        {
            int light = (index + frame * 7) % LightCount;
            var position = new Vector3((light % 5 - 2) * 1.5f, 2f + (light & 1) * .4f, (light / 5 - 1.5f) * 1.5f);
            if (light == 0)
                scene.AddLightAnchored(position - 2f * Vector3.UnitX, new RenderAnchor(2, 0, 0),
                    new Color(1f, .43f, .24f), 8f, 1.9f, LightShadow.Static(37));
            else if (light == 12)
                scene.AddLight(position, new Color(.28f, .52f, 1f), 6f, 1.4f, LightShadow.Dynamic);
            else
                scene.AddLight(position, new Color(.45f, 1f, .63f), 3.25f, .19f + light * .015f);
        }
    }
}

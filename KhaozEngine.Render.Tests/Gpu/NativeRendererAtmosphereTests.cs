using System;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Native.Interop.khaoz_render_diagnostic_kind;
using static KhaozEngine.Native.Interop.khaoz_render_image_kind;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererAtmosphereTests(ITestOutputHelper output)
{
    internal static readonly string[] SkySnapshotScenes =
        [nameof(GoldenSnapshotTests.Golden3D_Sky), nameof(GoldenSnapshotTests.Golden3D_SkyWorldSun)];

    [NativeRendererCandidateTheory]
    [InlineData(nameof(GoldenSnapshotTests.Golden3D_Sky), "scene3d_sky")]
    [InlineData(nameof(GoldenSnapshotTests.Golden3D_SkyWorldSun), "scene3d_sky_world_sun")]
    public void SkySnapshotMatchesManagedAndGolden(string fixture, string label)
    {
        using var gpu = OpenCandidate();
        var snapshots = new GoldenSnapshotTests(output)
        {
            VerifyCapture = (width, height, setup, draw, frames, shadows) =>
            {
                PairedRendererParity.Run(gpu.GpuDevice, label, width, height, scene =>
                {
                    setup(scene);
                    return frame => draw(scene, frame);
                }, output, frames: frames, shadows: shadows, compareEveryFrame: true,
                    compareUploads: CompareEnvironmentUploads);
                throw new NativeGoldenCapture.Verified();
            },
        };
        Assert.Throws<NativeGoldenCapture.Verified>(() => NativeGoldenCapture.Run(snapshots, fixture, alternate: false));
        CheckValidation(gpu.GpuDevice);
    }

    [NativeRendererCandidateTheory]
    [InlineData("scene3d_sky_world_horizon")]
    [InlineData("scene3d_atmosphere_noon")]
    [InlineData("scene3d_indirect_directional")]
    [InlineData("scene3d_atmosphere_sunset")]
    [InlineData("scene3d_atmosphere_moonlit")]
    [InlineData("scene3d_atmosphere_sunrise")]
    [InlineData("independent_moon")]
    [InlineData("solar_limb")]
    [InlineData("fog_key_shadow")]
    public void AtmosphereFixtureMatchesManaged(string label)
    {
        using var gpu = OpenCandidate();
        int capture = 0;
        byte[] Capture(int width, int height, Action<Scene3D> setup, Action<Scene3D> draw, int frames)
        {
            byte[]? pixels = null;
            PairedRendererParity.Run(gpu.GpuDevice, $"{label}_{capture++}", width, height, scene =>
            {
                setup(scene);
                return _ => draw(scene);
            }, output, compareGolden: false, frames: frames, compareEveryFrame: true,
                compareUploads: CompareEnvironmentUploads, captureComparison: rgba => pixels = rgba);
            if (label.StartsWith("scene3d_", StringComparison.Ordinal))
                GoldenCompare.AssertAgainstFamily(label, pixels!, width, height, gpu.GpuDevice.Backend);
            return pixels!;
        }
        using var fixture = new AtmosphereGoldenScene { CaptureOverride = Capture };
        var atmosphere = new AtmosphereSkyGoldenTests(fixture);
        switch (label)
        {
            case "scene3d_sky_world_horizon":
                new SkyWorldHorizonGoldenTests { CaptureOverride = Capture }.Golden3D_SkyWorldHorizon_SunSetsThroughTheHorizon();
                break;
            case "scene3d_indirect_directional":
                new IndirectDiffuseGoldenTests(fixture).Golden_IndirectDirectionalNoon();
                break;
            case "scene3d_atmosphere_noon":
                atmosphere.Golden_AtmosphereNoon();
                break;
            case "scene3d_atmosphere_sunset":
                atmosphere.Golden_AtmosphereSunset();
                break;
            case "scene3d_atmosphere_moonlit":
                atmosphere.Golden_AtmosphereMoonlitNight();
                break;
            case "scene3d_atmosphere_sunrise":
                new AtmosphereFogPhaseGpuTests(fixture).Golden_AtmosphereSunriseOverTreeLine();
                break;
            case "independent_moon":
                atmosphere.Golden_IndependentMoonAndAzimuthSeam();
                break;
            case "solar_limb":
                atmosphere.PhysicalSolarDiscKeepsItsUpperLimbAfterTheCentreSets();
                break;
            case "fog_key_shadow":
                new AtmosphereFogKeyShadowGpuTests(fixture).RidgeShadow_RemovesTheKeyGlowAndKeepsAmbientFog();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(label), label, null);
        }
        CheckValidation(gpu.GpuDevice);
    }

    [NativeRendererCandidateTheory]
    [InlineData("msaa_post")]
    [InlineData("legacy_ldr")]
    public void EnvironmentMatchesManaged(string route)
    {
        using var gpu = OpenCandidate();

        PairedRendererParity.Run(gpu.GpuDevice, route, 128, 80, scene =>
        {
            var post = scene.Post;
            post.UseSmoothPreset();
            post.RenderScale = RenderScale.MatchViewport;
            post.Quality.AntiAliasing = route == "msaa_post" ? AntiAliasing.Msaa(4, postFxaa: true) : AntiAliasing.Off;
            post.Background = BackgroundMode.Sky;
            post.Hdr.Enabled = route != "legacy_ldr";
            post.Atmosphere.Enabled = true;
            post.Bloom.Enabled = true;
            post.Outline = true;
            post.Sky.Horizon = SkyHorizon.World;
            post.Sky.SunDirectionOverride = new Vector3(0, -.02f, 1);
            post.Sky.SunRadius = .055f;
            post.Atmosphere.SunAngularRadiusRadians = .055f;
            scene.CameraOverride = new FlyCamera3D
            {
                Position = new Vector3(0f, 2f, 0f),
                Pitch = -.08f,
                FieldOfView = 1.1f,
                FarPlane = 500f,
            };
            var box = scene.LoadMesh(MeshPrimitives.Box());
            return _ => scene.Draw(box, Matrix4x4.CreateTranslation(.6f, 0f, 16f), Color.White);
        }, output, compareGolden: false, frames: 2, compareEveryFrame: true,
            compareUploads: CompareEnvironmentUploads);

        CheckValidation(gpu.GpuDevice);
    }

    [NativeRendererCandidateTheory]
    [InlineData(2f)]
    public void AtmosphereLutsKeepStaticTransportThroughViewChanges(float startAltitude)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        int frameIndex = 0;
        PairedRendererParity.Run(device, "atmosphere_lut_updates", 96, 64, scene =>
        {
            scene.Post.UseSmoothPreset();
            scene.Post.Background = BackgroundMode.Sky;
            scene.Post.RenderScale = RenderScale.MatchViewport;
            scene.Post.Quality.AntiAliasing = AntiAliasing.Off;
            var camera = new FlyCamera3D { Position = new Vector3(0f, startAltitude, 9f), Pitch = -.08f };
            scene.CameraOverride = camera;
            return frame =>
            {
                scene.Post.Atmosphere.Enabled = frame != 3;
                camera.Yaw = frame == 1 ? .45f : -.6f;
                camera.Position = new Vector3(0f, frame == 1 ? 514f : startAltitude, 9f);
                scene.RenderOrigin = frame == 1 ? new Vector3(0f, 512f, 0f) : Vector3.Zero;
                scene.Post.Atmosphere.DayTint = frame >= 2 ? new Vector3(.8f, .9f, 1f) : Vector3.One;
                if (frame == 5) scene.Post.Atmosphere.MieScatteringPerKm *= .9f;
                var cycle = SunCycle.Evaluate(frame == 2 ? .747f : .5f, new SunCycleSettings
                {
                    LatitudeDegrees = 0f, SolarDeclinationDegrees = 0f, MoonDeclinationDegrees = 0f,
                    MoonHourOffset = 12f, NightKey = NightKeyMode.Moon,
                });
                SunCycle.Apply(cycle, scene.Post, camera.Eye);
            };
        }, output, compareGolden: false, frames: 7, compareEveryFrame: true, compareUploads: (managed, native, trace) =>
        {
            CompareEnvironmentUploads(managed, native, trace);
            var renderer = managed.AtmosphereForTests;
            khaoz_render_atmosphere_counts counts = default;
            var bytes = MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref counts, 1));
            Assert.Equal(bytes.Length, native.CopyNativeRecordedDiagnostics((uint)KHAOZ_RENDER_DIAGNOSTIC_ATMOSPHERE_COUNTS, bytes));
            Assert.Equal((uint)renderer.StaticBuildCount, counts.static_builds);
            Assert.Equal((uint)renderer.SkyViewDrawCount, counts.sky_view_draws);
            if (managed.Post.Atmosphere.Enabled)
            {
                CheckAvailable(KHAOZ_RENDER_DIAGNOSTIC_ATMOSPHERE_TRANSMITTANCE, renderer.TransmittanceTexture!);
                CheckAvailable(KHAOZ_RENDER_DIAGNOSTIC_ATMOSPHERE_MULTIPLE_SCATTERING, renderer.MultiScatteringTexture!);
                CheckAvailable(KHAOZ_RENDER_DIAGNOSTIC_ATMOSPHERE_SKY_VIEW, renderer.Bindings.SkyView);
            }
            else
            {
                Assert.Equal(0, native.CopyNativeRecordedDiagnostics((uint)KHAOZ_RENDER_DIAGNOSTIC_ATMOSPHERE_TRANSMITTANCE, []));
                Assert.Equal(0, native.CopyNativeRecordedDiagnostics((uint)KHAOZ_RENDER_DIAGNOSTIC_ATMOSPHERE_MULTIPLE_SCATTERING, []));
                Assert.Equal(0, native.CopyNativeRecordedDiagnostics((uint)KHAOZ_RENDER_DIAGNOSTIC_ATMOSPHERE_SKY_VIEW, []));
            }
            frameIndex++;

            void CheckAvailable(khaoz_render_diagnostic_kind kind, IGpuTexture texture)
            {
                int byteCount = checked((int)(texture.Width * texture.Height * 8));
                Assert.Equal(byteCount, native.CopyNativeRecordedDiagnostics((uint)kind, []));
                if (frameIndex is not (0 or 5)) return;
                var expected = OutlineShaderParityReadback.Read(device, texture, 8);
                var actual = new byte[expected.Length];
                Assert.Equal(actual.Length, native.CopyNativeRecordedDiagnostics((uint)kind, actual));
                Assert.Equal(expected, actual);
            }
        });
        CheckValidation(device);
    }

    [NativeRendererCandidateTheory]
    [InlineData(IndirectDiffuseMode.Directional)]
    public void DirectionalIrradianceReachesTheRigidFrame(IndirectDiffuseMode mode)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        using var color = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            32, 24, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
        using var target = device.Factory.CreateFramebuffer(null, color);
        using var managed = new Scene3D(device, target.Outputs, renderer: RendererKind.Managed);
        using var native = new Scene3D(device, target.Outputs, renderer: RendererKind.Native);
        using var commands = device.Factory.CreateCommandList();
        managed.EnableManagedFrameDigestCapture();
        foreach (var scene in new[] { managed, native })
        {
            scene.Post.UseSmoothPreset();
            scene.Post.RenderScale = RenderScale.MatchViewport;
            scene.Post.Atmosphere.Enabled = true;
            scene.Post.IndirectDiffuse = mode;
            scene.Begin();
            scene.PrepareFrame(32, 24);
        }
        using (GpuRecording.Open(device, commands, nameof(DirectionalIrradianceReachesTheRigidFrame)))
            managed.RenderInternal(commands, 32, 24, target);
        device.Submit(commands);
        device.WaitForIdle();
        Assert.Equal(managed.LastManagedPacketDigest, native.LastNativePacketDigest);

        Span<Vector3> coefficients = stackalloc Vector3[IrradianceSH.CoefficientCount];
        var bytes = MemoryMarshal.AsBytes(coefficients);
        Assert.Equal(bytes.Length, native.CopyNativePackedImage(KHAOZ_RENDER_IMAGE_ATMOSPHERE_IRRADIANCE, bytes));
        Assert.NotEqual(IrradianceSH.Zero, managed.Post.AmbientIrradiance);
        Assert.Equal(managed.Post.AmbientIrradiance, new IrradianceSH(coefficients));

        using (GpuRecording.Open(device, commands, nameof(DirectionalIrradianceReachesTheRigidFrame)))
        {
            Assert.True(native.TryRecordNativeFrame(commands, 32, 24, target, out _));
        }
        device.Submit(commands);
        device.WaitForIdle();
        Assert.Equal(managed.Post.AmbientIrradiance, native.Post.AmbientIrradiance);
        CheckValidation(device);
    }

    internal static GpuDeviceContext OpenCandidate()
    {
        var gpu = NativeRendererParityTests.OpenCandidate();
        if (gpu.GpuDevice is CppGpuDevice vulkan) Assert.True(vulkan.ValidationState.Armed);
        return gpu;
    }

    internal static void CheckValidation(IGpuDevice device)
    {
        if (device is CppGpuDevice validated) Assert.Equal(0u, validated.ValidationState.Errors);
    }

    internal static void CompareEnvironmentUploads(Scene3D managed, Scene3D native, RecordingGpuCommandList trace)
    {
        Compare(KHAOZ_RENDER_IMAGE_SKY, managed.Post.Background == BackgroundMode.Sky, 608);
        Compare(KHAOZ_RENDER_IMAGE_ATMOSPHERE, managed.Post.Atmosphere.Enabled, 384);

        var expected = managed.ModelForTests.FrameImage;
        var actual = new byte[expected.Length];
        Assert.Equal(actual.Length, native.CopyNativePackedImage(KHAOZ_RENDER_IMAGE_MODEL_FRAME, actual));
        Assert.Equal(expected.Slice(80, 32).ToArray(), actual.AsSpan(80, 32).ToArray());
        Assert.Equal(expected.Slice(144, 16).ToArray(), actual.AsSpan(144, 16).ToArray());
        Assert.Equal(expected.Slice(992, 16).ToArray(), actual.AsSpan(992, 16).ToArray());
        var frame = managed.ManagedFrameUploadBuffer(KHAOZ_RENDER_IMAGE_MODEL_FRAME);
        var upload = Assert.Single(trace.Uploads, entry => ReferenceEquals(entry.Buffer, frame));
        Assert.Equal(upload.Data!.AsSpan(1376, 160).ToArray(), actual.AsSpan(1376, 160).ToArray());
        Assert.Equal(managed.Post.AmbientIrradiance, native.Post.AmbientIrradiance);
        Assert.Equal(managed.Post.LightColor, native.Post.LightColor);
        Assert.Equal(managed.Post.AmbientColor, native.Post.AmbientColor);
        Assert.Equal(managed.Post.FillLightColor, native.Post.FillLightColor);
        Assert.Equal(managed.Post.Water.HorizonColor, native.Post.Water.HorizonColor);

        void Compare(khaoz_render_image_kind kind, bool active, int size)
        {
            if (!active)
            {
                Assert.Equal(0, native.CopyNativePackedImage(kind, []));
                return;
            }
            var buffer = managed.ManagedFrameUploadBuffer(kind);
            var data = Assert.Single(trace.Uploads, upload => ReferenceEquals(upload.Buffer, buffer)).Data;
            var packed = new byte[size];
            Assert.Equal(size, native.CopyNativePackedImage(kind, packed));
            Assert.Equal(data, packed);
        }
    }
}

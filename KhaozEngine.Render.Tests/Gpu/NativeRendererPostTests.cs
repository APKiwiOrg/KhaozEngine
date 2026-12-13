using System;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Native.Interop.khaoz_render_image_kind;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererPostTests(ITestOutputHelper output)
{
    [NativeRendererCandidateTheory]
    [InlineData("hdr_bloom")]
    [InlineData("ldr_bloom")]
    [InlineData("grade")]
    [InlineData("palette")]
    [InlineData("dither")]
    [InlineData("fxaa")]
    [InlineData("msaa_fxaa")]
    [InlineData("msaa_fallback")]
    [InlineData("combined")]
    [InlineData("ldr_combined")]
    public void PostChainMatchesManaged(string effect)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        bool fallback = effect == "msaa_fallback";
        IGpuDevice device = fallback ? new SingleSampleCandidateDevice(gpu.GpuDevice) : gpu.GpuDevice;
        if (gpu.GpuDevice is CppGpuDevice vulkan) Assert.True(vulkan.ValidationState.Armed);

        bool combined = effect is "combined" or "ldr_combined";
        bool bloom = combined || effect is "hdr_bloom" or "ldr_bloom";
        bool grade = effect is "grade" or "combined";
        bool msaa = effect == "msaa_fxaa";
        var look = grade ? MakeLook() : null;
        const int width = 97, height = 63;
        PairedRendererParity.Run(device, effect, width, height, scene =>
        {
            var post = scene.Post;
            post.UseSmoothPreset();
            post.RenderScale = RenderScale.MatchViewport;
            post.Starfield = false;
            post.Hdr.Enabled = effect is not ("ldr_bloom" or "ldr_combined");
            post.Hdr.Exposure = .85f;
            post.Hdr.ChromaPreservation = .3f;
            post.BackgroundColor = new Color(.22f, .43f, .52f, 1f);
            post.Outline = combined;
            post.Quantize = combined || effect is "palette" or "dither";
            post.Dither = combined || effect == "dither";
            post.ActivePalette = new Palette("Post fixture",
                [Color.Black, new(.12f, .27f, .35f, 1f), new(.49f, .6f, .71f, 1f), Color.White]);
            post.Bloom.Enabled = bloom;
            post.Bloom.Threshold = post.Hdr.Enabled ? .8f : .6f;
            post.Bloom.Knee = .2f;
            post.Bloom.Intensity = .65f;
            post.Bloom.Radius = 5;
            post.Quality.AntiAliasing = effect switch
            {
                "msaa_fxaa" => AntiAliasing.Msaa(4, postFxaa: true),
                "msaa_fallback" => AntiAliasing.Msaa(4),
                "fxaa" or "combined" or "ldr_combined" => AntiAliasing.Fxaa,
                _ => AntiAliasing.Off,
            };
            scene.Camera.Frame(Vector3.Zero, new Vector3(4, 3, 4));
            var mesh = scene.LoadMesh(MeshPrimitives.Box());

            return frame =>
            {
                if (grade)
                {
                    post.ColorGrade.Look = effect == "grade" && frame == 0 ? ColorGradeLut.Identity : look;
                    post.ColorGrade.Strength = effect == "grade" ? frame switch
                    {
                        2 => .29f,
                        3 => 0f,
                        _ => .57f,
                    } : .57f;
                }
                if (bloom)
                {
                    post.Bloom.Radius = frame == 1 ? 0 : 5;
                    post.Bloom.Enabled = frame != 2;
                }
                scene.Draw(mesh, Matrix4x4.CreateScale(.65f, 1.5f, .8f) * Matrix4x4.CreateRotationZ(.44f)
                    * Matrix4x4.CreateTranslation(-.62f, .36f, .11f), Color.Black,
                    Material.Glowing(new Color(post.Hdr.Enabled ? 3.2f : 1f, .89f, .62f, 1f)));
                scene.Draw(mesh, Matrix4x4.CreateScale(1.14f, .6f, .72f) * Matrix4x4.CreateTranslation(.7f, -.5f, 0f),
                    new Color(.58f, .26f, .74f, 1f));
            };
        }, output, compareGolden: false, frames: effect == "grade" ? 5 : bloom ? 4 : 1,
            compareEveryFrame: true, verifyFrame: scene => Assert.Equal(msaa ? 4 : 1, scene.RenderTargetSampleCount),
            compareUploads: (managed, native, trace) =>
                ComparePostUploads(device, managed, native, trace, combined || effect == "fxaa" || msaa || fallback));

        if (gpu.GpuDevice is CppGpuDevice validated) Assert.Equal(0u, validated.ValidationState.Errors);
    }

    [NativeRendererCandidateTheory]
    [InlineData(128, 96)]
    public void BloomReadsTheCurrentFrameBeforeMipDownsample(int internalWidth, int internalHeight)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        if (gpu.GpuDevice is CppGpuDevice vulkan) Assert.True(vulkan.ValidationState.Armed);

        var result = PairedRendererParity.Run(gpu.GpuDevice, "bloom_mip_toggle", 64, 48, scene =>
        {
            var post = scene.Post;
            post.UseSmoothPreset();
            post.Background = BackgroundMode.Solid;
            post.RenderScale = RenderScale.FixedInternal;
            post.RenderWidth = internalWidth;
            post.RenderHeight = internalHeight;
            post.MipFilterFixedInternalDownscale = true;
            post.Hdr.Enabled = false;
            post.Quality.AntiAliasing = AntiAliasing.Off;
            post.Bloom.Threshold = .2f;
            post.Bloom.Knee = 0;
            post.Bloom.Radius = 0;
            post.Bloom.Intensity = 1;

            return frame =>
            {
                post.Bloom.Enabled = frame == 1;
                float level = frame == 0 ? .8f : .4f;
                post.BackgroundColor = new Color(level, level, level, 1f);
            };
        }, output, compareGolden: false, frames: 2, compareEveryFrame: true,
            captureComparison: rgba => Assert.Equal((byte)204, rgba[(24 * 64 + 32) * 4]));

        Assert.Equal(0, result.MaxChannelDifference);
        if (gpu.GpuDevice is CppGpuDevice validated) Assert.Equal(0u, validated.ValidationState.Errors);
    }

    [NativeRendererCandidateTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void ClusteredLightsAndShadowedMsaaMatchWithPostFilters(bool hdr)
    {
        const int width = 160, height = 112, lightCount = 20, cascades = 3;
        using var gpu = NativeRendererParityTests.OpenCandidate();
        var device = gpu.GpuDevice;
        if (device is CppGpuDevice vulkan) Assert.True(vulkan.ValidationState.Armed);

        var shadows = new ShadowSettings
        {
            Mode = ShadowMode.ShadowMap,
            ShadowMapResolution = 256,
            ShadowCascadeCount = cascades,
            ShadowNearDistance = 5f,
            ShadowMaxDistance = 24f,
        };
        var look = hdr ? MakeLook() : null;
        string label = hdr ? "wave2_hdr" : "wave2_ldr";
        int observedFrames = 0;
        PairedRendererParity.Run(device, label, width, height, scene =>
        {
            var post = scene.Post;
            post.UseSmoothPreset();
            post.Background = BackgroundMode.Solid;
            post.BackgroundColor = new Color(.085f, .13f, .17f, 1f);
            post.RenderScale = RenderScale.MatchViewport;
            post.Hdr.Enabled = hdr;
            post.LightDirection = new Vector3(-.55f, -.8f, -.25f);
            post.LightColor = new Color(.6f, .56f, .48f, 1f);
            post.AmbientColor = new Color(.08f, .09f, .12f, 1f);
            post.Quality.AntiAliasing = AntiAliasing.Msaa(4, postFxaa: true);
            post.Quality.Shadows.PointShadows.Enabled = false;
            post.Bloom.Enabled = true;
            post.Bloom.Threshold = .62f;
            post.Bloom.Knee = .15f;
            post.Bloom.Intensity = .6f;
            post.Bloom.Radius = 4;
            post.Outline = true;
            post.Quantize = true;
            post.Dither = true;
            post.ActivePalette = new Palette("Shadow and light",
                [Color.Black, new(.12f, .19f, .26f, 1f), new(.28f, .36f, .42f, 1f),
                 new(.48f, .44f, .35f, 1f), new(.63f, .56f, .48f, 1f), new(.87f, .75f, .62f, 1f), Color.White]);
            if (look is not null)
            {
                post.ColorGrade.Look = look;
                post.ColorGrade.Strength = .5f;
            }

            scene.Camera.AspectRatio = (float)width / height;
            scene.Camera.Distance = 9f;
            scene.Camera.NearPlane = .25f;
            scene.Camera.FarPlane = 26f;
            var floor = scene.LoadMesh(MeshPrimitives.Plane(12f, 12f));
            var box = scene.LoadMesh(MeshPrimitives.Box());
            return frame =>
            {
                scene.Camera.Azimuth = .55f + frame * .23f;
                scene.Camera.Frame(new Vector3(frame * .25f, .5f, -frame * .125f), new Vector3(8f, 4f, 8f));
                scene.Draw(floor, Matrix4x4.Identity, new Color(.64f, .58f, .51f, 1f));
                scene.Draw(box, Matrix4x4.CreateScale(.9f, 2.2f, .9f) * Matrix4x4.CreateTranslation(1f, 1.1f, -.8f),
                    new Color(.34f, .58f, .71f, 1f));
                scene.Draw(box, Matrix4x4.CreateScale(.85f, .9f, .85f) * Matrix4x4.CreateTranslation(-1.1f, .45f, .8f),
                    Color.Black, Material.Glowing(new Color(2.4f, 1.6f, .8f, 1f)));

                for (int slot = 0; slot < lightCount; ++slot)
                {
                    int light = (slot + frame * 7) % lightCount;
                    var position = new Vector3((light % 5 - 2) * 1.25f, 1.5f + (light & 1) * .5f,
                        (light / 5 - 2) * 1.25f + .625f);
                    var color = (light % 3) switch
                    {
                        0 => new Color(1f, .25f, .12f, 1f),
                        1 => new Color(.18f, .8f, .31f, 1f),
                        _ => new Color(.25f, .4f, 1f, 1f),
                    };
                    float intensity = .7f + (light % 4) * .2f;
                    if ((light & 1) != 0)
                        scene.AddLightAnchored(position - 2f * Vector3.UnitX, new RenderAnchor(2, 0, 0),
                            color, 3.25f, intensity, default);
                    else
                        scene.AddLight(position, color, 3.25f, intensity);
                }
            };
        }, output, compareGolden: false, frames: 3, shadows: shadows, compareCascadeUploads: true,
            compareEveryFrame: true, verifyFrame: scene =>
            {
                Assert.Equal(4, scene.RenderTargetSampleCount);
                Assert.True(scene.LastShadowPassDiagnostics.Active);
                Assert.Equal(cascades, scene.LastShadowPassDiagnostics.CascadeCount);
                Assert.Equal(lightCount, scene.PointLightClusters.SubmittedLightCount);
                Assert.False(scene.PointLightClusters.HasFallbackClusters);
                Assert.True(scene.PointLightClusters.LightReferenceCount > 0);
                Assert.Null(scene.ColorGradeFailure);
            },
            compareUploads: (managed, native, trace) =>
            {
                PairedPointLightUploads.Compare(managed, native, trace);
                Assert.Equal(hdr, managed.ManagedGradeAtlas is not null);
                ComparePostUploads(device, managed, native, trace, fxaa: true);
                var grid = native.PointLightClusters;
                output.WriteLine($"{label} frame {observedFrames++} recorded {native.RenderTargetSampleCount}x MSAA, " +
                    $"{grid.SubmittedLightCount} lights, {grid.ClusterCount} clusters, {grid.LightReferenceCount} references, " +
                    $"{grid.OverflowedClusterCount} overflowed clusters.");
            });

        Assert.Equal(3, observedFrames);
        if (device is CppGpuDevice validated) Assert.Equal(0u, validated.ValidationState.Errors);
    }

    [NativeRendererCandidateTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void PostFiltersMatchWithInternalDownscale(bool fixedInternal)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        var device = gpu.GpuDevice;
        if (device is CppGpuDevice vulkan) Assert.True(vulkan.ValidationState.Armed);

        const int width = 97, height = 63;
        int internalWidth = fixedInternal ? 195 : 2 * width;
        int internalHeight = fixedInternal ? 127 : 2 * height;
        string label = fixedInternal ? "post_fixed_mips" : "post_supersample";
        var look = MakeLook();
        PairedRendererParity.Run(device, label, width, height, scene =>
        {
            var post = scene.Post;
            post.UseSmoothPreset();
            post.Background = BackgroundMode.Solid;
            post.BackgroundColor = new Color(.10f, .28f, .34f, 1f);
            post.RenderScale = fixedInternal ? RenderScale.FixedInternal : RenderScale.MatchViewport;
            post.RenderWidth = internalWidth;
            post.RenderHeight = internalHeight;
            post.MipFilterFixedInternalDownscale = fixedInternal;
            post.Supersample = fixedInternal ? 1f : 2f;
            post.Quality.AntiAliasing = AntiAliasing.Fxaa;
            post.Hdr.Enabled = true;
            post.Outline = true;
            post.ColorGrade.Look = look;
            post.ColorGrade.Strength = .5f;
            post.Bloom.Enabled = true;
            post.Bloom.Threshold = .8f;
            post.Bloom.Knee = .2f;
            post.Bloom.Radius = 5;
            post.Bloom.Intensity = .65f;

            scene.Camera.Frame(Vector3.Zero, new Vector3(4f, 3f, 4f));
            var mesh = scene.LoadMesh(MeshPrimitives.Box());
            return frame =>
            {
                scene.Draw(mesh, Matrix4x4.CreateScale(.65f, 1.5f, .8f) * Matrix4x4.CreateRotationZ(.44f)
                    * Matrix4x4.CreateTranslation(-.62f + frame * .18f, .36f, .11f), Color.Black,
                    Material.Glowing(new Color(3.2f, .89f, .62f, 1f)));
                scene.Draw(mesh, Matrix4x4.CreateScale(1.14f, .6f, .72f) * Matrix4x4.CreateTranslation(.7f, -.5f, 0f),
                    new Color(.58f, .26f, .74f, 1f));
            };
        }, output, compareGolden: false, frames: 2, compareEveryFrame: true,
            compareUploads: (managed, native, trace) =>
            {
                Assert.Equal((internalWidth, internalHeight), (managed.RenderTargetWidth, managed.RenderTargetHeight));
                Assert.Equal(1, native.RenderTargetSampleCount);
                Assert.Null(native.ColorGradeFailure);
                Assert.NotNull(managed.ManagedGradeAtlas);
                ComparePostUploads(device, managed, native, trace, fxaa: true);
            });

        if (device is CppGpuDevice validated) Assert.Equal(0u, validated.ValidationState.Errors);
    }

    internal static void ComparePostUploads(IGpuDevice device, Scene3D managed, Scene3D native, RecordingGpuCommandList trace,
        bool fxaa)
    {
        var post = managed.Post;
        Compare(KHAOZ_RENDER_IMAGE_TONE, post.Hdr.Enabled, 16);
        Compare(KHAOZ_RENDER_IMAGE_EDGE, post.Outline, 64);
        Compare(KHAOZ_RENDER_IMAGE_FINAL, true, 16);
        Compare(KHAOZ_RENDER_IMAGE_PALETTE, post.Quantize, 1_040);
        Compare(KHAOZ_RENDER_IMAGE_FXAA, fxaa, 16);
        Compare(KHAOZ_RENDER_IMAGE_BLOOM_BRIGHT, post.Bloom.Enabled, 16);
        Compare(KHAOZ_RENDER_IMAGE_BLOOM_HORIZONTAL, post.Bloom.Enabled, 176);
        Compare(KHAOZ_RENDER_IMAGE_BLOOM_VERTICAL, post.Bloom.Enabled, 176);
        Compare(KHAOZ_RENDER_IMAGE_BLOOM_COMPOSITE, post.Bloom.Enabled, 16);

        if (managed.ManagedGradeAtlas is { } texture)
        {
            var expected = OutlineShaderParityReadback.Read(device, texture, 8);
            var actual = new byte[KhaozNative.KHAOZ_ASSETS_GRADE_ATLAS_BYTES];
            Assert.True(native.ReadNativeGradeAtlas(actual));
            Assert.Equal(expected, actual);
        }
        else
            Assert.False(native.ReadNativeGradeAtlas([]));

        void Compare(khaoz_render_image_kind kind, bool active, int size)
        {
            if (!active)
            {
                if (kind != KHAOZ_RENDER_IMAGE_EDGE)
                    Assert.Equal(0, native.CopyNativePackedImage(kind, []));
                return;
            }

            var buffer = managed.ManagedFrameUploadBuffer(kind);
            var expected = Assert.Single(trace.Uploads, upload => ReferenceEquals(upload.Buffer, buffer)).Data;
            var actual = new byte[size];
            Assert.Equal(size, native.CopyNativePackedImage(kind, actual));
            Assert.Equal(expected, actual);
        }
    }

    internal static ColorGradeLut MakeLook()
    {
        var samples = new Vector3[ColorGradeLut.SampleCount];
        const int size = ColorGradeLut.Size;
        for (int i = 0; i < samples.Length; i++)
        {
            float r = (i % size) / (size - 1f);
            float g = (i / size % size) / (size - 1f);
            float b = (i / (size * size)) / (size - 1f);
            samples[i] = new(.3f * r + .6f * b, .7f * b + .2f * g, .15f + .75f * g);
        }
        return new(samples);
    }
}

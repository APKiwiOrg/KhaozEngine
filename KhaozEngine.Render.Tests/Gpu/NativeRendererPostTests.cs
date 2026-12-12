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

    static void ComparePostUploads(IGpuDevice device, Scene3D managed, Scene3D native, RecordingGpuCommandList trace,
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

    static ColorGradeLut MakeLook()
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

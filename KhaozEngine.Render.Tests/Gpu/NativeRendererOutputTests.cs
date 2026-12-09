using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererOutputTests(ITestOutputHelper output)
{
    internal static readonly string[] GoldenScenes =
    [
        nameof(GoldenSnapshotTests.Golden3D_HdrOff_MatchesLegacyChain),
        nameof(GoldenSnapshotTests.Golden3D_HdrMsaa),
    ];

    [NativeRendererCandidateTheory]
    [InlineData(nameof(GoldenSnapshotTests.Golden3D_HdrOff_MatchesLegacyChain), "scene3d_hdr_off", 1)]
    [InlineData(nameof(GoldenSnapshotTests.Golden3D_HdrMsaa), "scene3d_hdr_msaa", 4)]
    public void OutputRouteMatchesManagedPixels(string fixture, string label, int samples)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        var device = gpu.GpuDevice;
        RequireValidation(device as CppGpuDevice);
        var golden = new GoldenSnapshotTests(output)
        {
            VerifyCapture = (width, height, setup, draw, frames, shadows) =>
            {
                PairedRendererParity.Run(device, label, width, height, scene =>
                {
                    setup(scene);
                    return frame => draw(scene, frame);
                }, output, compareGolden: false, frames: frames, shadows: shadows,
                    verifyFrame: scene => Assert.Equal(samples, scene.RenderTargetSampleCount));
                throw new NativeGoldenCapture.Verified();
            },
        };
        Assert.Throws<NativeGoldenCapture.Verified>(() => NativeGoldenCapture.Run(golden, fixture, alternate: false));
        RequireNoErrors(device as CppGpuDevice);
    }

    [NativeRendererCandidateTheory]
    [InlineData("ssaa_hdr_edge", true, true, 1)]
    [InlineData("fixed_mips_ldr", false, false, 1)]
    [InlineData("fixed_mips_msaa_hdr_edge", false, true, 4)]
    public void DownsampledOutputMatchesManagedPixels(string label, bool supersample, bool hdr, int samples)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        var device = gpu.GpuDevice;
        RequireValidation(device as CppGpuDevice);
        PairedRendererParity.Run(device, label, 97, 63, scene =>
        {
            scene.Post.UseSmoothPreset();
            scene.Post.Starfield = samples > 1;
            scene.Post.Hdr.Enabled = hdr;
            scene.Post.Outline = hdr;
            scene.Post.TransparentBackground = !hdr;
            scene.Post.AmbientColor = Color.White;
            scene.Post.RenderScale = RenderScale.FixedInternal;
            scene.Post.RenderWidth = 291;
            scene.Post.RenderHeight = 189;
            scene.Post.MipFilterFixedInternalDownscale = !supersample;
            scene.Post.Quality.AntiAliasing = (supersample, samples) switch
            {
                (true, _) => AntiAliasing.Ssaa(3),
                (false, 1) => AntiAliasing.Off,
                _ => AntiAliasing.Msaa(samples),
            };
            scene.Camera.Frame(Vector3.Zero, new Vector3(4, 3, 4));
            var mesh = scene.LoadMesh(MeshPrimitives.Box());
            return frame =>
            {
                for (int row = 0; row < 12; row++)
                {
                    var world = Matrix4x4.CreateScale(.06f, 2f, .1f)
                        * Matrix4x4.CreateRotationZ(.52f)
                        * Matrix4x4.CreateTranslation(-1.7f + row * .3f + frame * .018f, 0, 0);
                    scene.Draw(mesh, world, new Color(.9f, .25f, .15f, 1f));
                }
            };
        }, output, compareGolden: false, frames: 2,
            verifyFrame: scene => Assert.Equal(samples, scene.RenderTargetSampleCount));
        RequireNoErrors(device as CppGpuDevice);
    }

    [NativeRendererCandidateTheory]
    [InlineData(4)]
    public void MsaaClearOnlyFrameReplacesThePreviousBackground(int samples)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        var device = gpu.GpuDevice;
        RequireValidation(device as CppGpuDevice);
        const int width = 64, height = 48;
        using var texture = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(width, height,
            GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
        using var target = device.Factory.CreateFramebuffer(null, texture);
        using var scene = new Scene3D(device, target.Outputs, renderer: RendererKind.Native);
        using var commands = device.Factory.CreateCommandList();
        scene.Post.UseSmoothPreset();
        scene.Post.Background = BackgroundMode.Solid;
        scene.Post.RenderScale = RenderScale.MatchViewport;
        scene.Post.Hdr.Enabled = true;
        scene.Post.Hdr.Operator = TonemapOperator.Clamp;
        scene.Post.Hdr.Exposure = 1;
        scene.Post.Hdr.ChromaPreservation = 0;
        scene.Post.Quality.AntiAliasing = AntiAliasing.Msaa(samples);
        scene.Camera.Frame(Vector3.Zero, new Vector3(4, 3, 4));
        var mesh = scene.LoadMesh(MeshPrimitives.Box());

        scene.Post.BackgroundColor = new Color(1, 0, 0, 1);
        scene.Begin();
        scene.Draw(mesh, Matrix4x4.Identity);
        Assert.Equal(new byte[] { 255, 0, 0, 255 }, RecordCorner());

        scene.Post.BackgroundColor = new Color(0, 1, 0, 1);
        scene.Begin();
        var clearOnly = RecordCorner();
        RequireNoErrors(device as CppGpuDevice);
        Assert.Equal(new byte[] { 0, 255, 0, 255 }, clearOnly);

        byte[] RecordCorner()
        {
            scene.PrepareFrame(width, height);
            using (GpuRecording.Open(device, commands, nameof(MsaaClearOnlyFrameReplacesThePreviousBackground)))
                scene.RenderInternal(commands, width, height, target);
            device.Submit(commands);
            Assert.Equal(RendererKind.Native, scene.LastFrameRenderer);
            Assert.Equal(samples, scene.RenderTargetSampleCount);
            return GpuReadback.ToRgba(device, texture, width, height)[..4];
        }
    }

    static void RequireValidation(CppGpuDevice? device)
    {
        if (device is not null) Assert.True(device.ValidationState.Armed);
    }

    static void RequireNoErrors(CppGpuDevice? device)
    {
        if (device is not null) Assert.Equal(0u, device.ValidationState.Errors);
    }
}

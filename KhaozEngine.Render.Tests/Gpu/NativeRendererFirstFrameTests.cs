using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Diagnostics;
using KhaozEngine.Render3D.Rendering;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Native.Interop.khaoz_render_image_kind;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererFirstFrameTests(ITestOutputHelper output)
{
    internal static readonly string[] P1Scenes =
    [
        nameof(GoldenSnapshotTests.Golden3D_TexturedMesh),
        nameof(GoldenSnapshotTests.Golden3D_PerspectiveOutline),
        nameof(GoldenSnapshotTests.Golden3D_FixedAsymmetricScene),
        nameof(GoldenSnapshotTests.Golden_AtmosphereOffMatchesExistingScene),
        nameof(GoldenSnapshotTests.Golden3D_OutlineToggle_DoesNotFlip),
        nameof(GoldenSnapshotTests.DefaultPost_RendersUprightWithoutOutline),
    ];

    public static IEnumerable<object[]> ParityScenes
    {
        get
        {
            foreach (string name in P1Scenes)
            {
                yield return [name, false];
                if (name is nameof(GoldenSnapshotTests.Golden_AtmosphereOffMatchesExistingScene)
                    or nameof(GoldenSnapshotTests.Golden3D_OutlineToggle_DoesNotFlip))
                    yield return [name, true];
            }
        }
    }

    [NativeRendererCandidateTheory]
    [MemberData(nameof(ParityScenes))]
    public void P1SceneMatchesManagedPixels(string name, bool alternate)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        var device = gpu.GpuDevice;
        if (device is CppGpuDevice vulkan)
            Assert.True(vulkan.ValidationState.Armed);

        var fixture = new GoldenSnapshotTests(output)
        {
            VerifyCapture = (width, height, setup, draw, frames, shadows) =>
            {
                string label = alternate ? name + "_alternate" : name;
                PairedRendererParity.Run(device, label, width, height, scene =>
                {
                    setup(scene);
                    return frame => draw(scene, frame);
                }, output, compareGolden: false, frames: frames, shadows: shadows);
                throw new NativeGoldenCapture.Verified();
            },
        };
        Assert.Throws<NativeGoldenCapture.Verified>(() => NativeGoldenCapture.Run(fixture, name, alternate));
        if (device is CppGpuDevice checkedVulkan)
            Assert.Equal(0u, checkedVulkan.ValidationState.Errors);
    }

    public static IEnumerable<object[]> GoldenScenes
    {
        get
        {
            foreach (string name in P1Scenes) yield return [name];
        }
    }

    [NativeRendererCandidateTheory]
    [MemberData(nameof(GoldenScenes))]
    public void P1SceneMatchesGolden(string name)
    {
        string? previous = Environment.GetEnvironmentVariable("KE_RENDERER");
        Environment.SetEnvironmentVariable("KE_RENDERER", "native");
        try
        {
            var fixture = new GoldenSnapshotTests(output) { ExpectedSnapshotRenderer = RendererKind.Native };
            switch (name)
            {
                case nameof(GoldenSnapshotTests.Golden_AtmosphereOffMatchesExistingScene):
                    fixture.Golden_AtmosphereOffMatchesExistingScene();
                    break;
                case nameof(GoldenSnapshotTests.Golden3D_OutlineToggle_DoesNotFlip):
                    fixture.Golden3D_OutlineToggle_DoesNotFlip();
                    break;
                default:
                    NativeGoldenCapture.Run(fixture, name, alternate: false);
                    break;
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("KE_RENDERER", previous);
        }
    }

    [NativeRendererCandidateTheory]
    [InlineData("far_close_up")]
    public void TheCloseUpAtRangeKeepsItsPrecision(string label)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        var device = gpu.GpuDevice;
        if (device is CppGpuDevice vulkan)
            Assert.True(vulkan.ValidationState.Armed);

        new FarFromOriginGoldenTests
        {
            Capture = (view, width, height, setup, draw, frames) =>
            {
                byte[]? pixels = null;
                PairedRendererParity.Run(device, $"{label}_{view}", width, height, scene =>
                {
                    setup(scene);
                    return _ => draw(scene);
                }, output, compareGolden: false, frames: frames, captureComparison: native => pixels = native);
                return Assert.IsType<byte[]>(pixels);
            },
        }.Golden3D_FarFromOrigin_CloseUpIsPreciseAndTheAbsolutePathIsNot();
        if (device is CppGpuDevice checkedVulkan)
            Assert.Equal(0u, checkedVulkan.ValidationState.Errors);
    }

    [NativeRendererCandidateTheory]
    [InlineData(RendererArm.Managed)]
    [InlineData(RendererArm.Native)]
    public void AnObserverFailureIsReportedOnceTheFrameIsRecorded(RendererArm renderer)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        var device = gpu.GpuDevice;
        using var texture = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            32, 24, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
        using var target = device.Factory.CreateFramebuffer(null, texture);
        using var scene = new Scene3D(device, target.Outputs, renderer: (RendererKind)renderer);
        using var commands = device.Factory.CreateCommandList();
        var failure = new NotSupportedException();
        scene.PassObserver = new FailingObserver(failure);
        scene.Begin();
        scene.PrepareFrame(32, 24);

        using (GpuRecording.Open(device, commands, nameof(AnObserverFailureIsReportedOnceTheFrameIsRecorded)))
        {
            // A later view of the same Begin reports it again.
            for (int view = 0; view < 2; view++)
            {
                var reported = Assert.Throws<InvalidOperationException>(
                    () => scene.RenderInternal(commands, 32, 24, target));
                Assert.Same(failure, reported.InnerException);
            }
        }
        device.Submit(commands);
        device.WaitForIdle();
        Assert.Same(failure, scene.PassObserverFailure);
        Assert.Equal((RendererKind)renderer, scene.LastFrameRenderer);
    }

    sealed class FailingObserver(Exception failure) : IRenderPassObserver
    {
        public void BeginPass(IGpuCommandList commands, RenderPassKey key) { }
        public void EndPass(IGpuCommandList commands, RenderPassKey key) { }
        public void SkipPass(IGpuCommandList commands, RenderPassKey key) { }
        public void BeginCpuPhase(string id) => throw failure;
        public void EndCpuPhase(string id) { }
    }

    [NativeRendererCandidateTheory]
    [InlineData(GpuPixelFormat.B8G8R8A8UNorm)]
    public void HostTargetMismatchRefusesBeforeRecording(GpuPixelFormat format)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        var device = gpu.GpuDevice;
        using var texture = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            32, 24, format, GpuTextureUsage.RenderTarget));
        using var actual = device.Factory.CreateFramebuffer(null, texture);
        using var scene = new Scene3D(device, new GpuOutputDescription(null, GpuPixelFormat.R8G8B8A8UNorm),
            renderer: RendererKind.Native);
        using var commands = device.Factory.CreateCommandList();
        scene.Begin();
        scene.PrepareFrame(32, 24);

        using (GpuRecording.Open(device, commands, nameof(HostTargetMismatchRefusesBeforeRecording)))
        {
            var refusal = Assert.Throws<NativeRendererException>(() => scene.RenderInternal(commands, 32, 24, actual));
            Assert.Equal(NativeRendererRefusal.HostTargetMismatch, refusal.Reason);
            Assert.Equal(NativeRendererHostTargetField.ColorFormat, refusal.HostTargetField);
            Assert.Equal(0, refusal.HostColorAttachment);
            Assert.Equal((ulong)GpuPixelFormat.R8G8B8A8UNorm, refusal.Expected);
            Assert.Equal((ulong)format, refusal.Actual);
            Assert.Equal(((INativeGpuToken)actual).NativeToken, refusal.HostTargetToken);
            Assert.Equal(((INativeGpuToken)commands).NativeToken, refusal.HostCommandListToken);
            Assert.Equal(device.Backend, refusal.Backend);
        }
    }

    [NativeRendererCandidateTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void OffscreenCasterStaysInUpload(bool frustumCulling)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        PairedRendererParity.Run(gpu.GpuDevice, $"offscreen_caster_{frustumCulling}", 64, 48, scene =>
        {
            scene.Post.Background = BackgroundMode.Solid;
            scene.Post.RenderScale = RenderScale.MatchViewport;
            scene.FrustumCulling = frustumCulling;
            scene.Camera.Frame(Vector3.Zero, new Vector3(5f));
            MeshHandle box = scene.LoadMesh(MeshPrimitives.Box());
            MeshHandle retiring = scene.LoadMesh(MeshPrimitives.Box());
            return _ =>
            {
                scene.Draw(box, Matrix4x4.CreateTranslation(-1f, 0f, 0f));
                scene.Draw(box, Matrix4x4.CreateTranslation(10_000f, 0f, 0f));
                scene.Draw(box, Matrix4x4.CreateTranslation(1f, 0f, 0f));
                scene.DrawShadowOnly(box, Matrix4x4.Identity);
                scene.Draw(retiring, Matrix4x4.Identity);
                scene.UnloadMesh(retiring);
            };
        }, output, compareGolden: false, verifyNativeDraws: (scene, draws) =>
        {
            Assert.Equal(5 * (int)ModelRenderer.InstanceData.SizeInBytes,
                scene.CopyNativePackedImage(KHAOZ_RENDER_IMAGE_RIGID_INSTANCES, []));
            Assert.Equal(frustumCulling ? 4u : 3u, draws);
        });
    }

    [NativeRendererCandidateTheory]
    [InlineData(TemporalUpscale.Performance)]
    public void TemporalSizingUpscalesWithAaOff(TemporalUpscale preset)
    {
        const int width = 64, height = 48;
        using var gpu = NativeRendererParityTests.OpenCandidate();
        PairedRendererParity.Run(gpu.GpuDevice, nameof(TemporalSizingUpscalesWithAaOff), width, height, scene =>
        {
            scene.Post.Background = BackgroundMode.Solid;
            scene.Post.RenderScale = RenderScale.Temporal;
            scene.Post.Temporal.Upscale = preset;
            scene.Post.Quality.AntiAliasing = AntiAliasing.Off;
            scene.Camera.Frame(Vector3.Zero, new Vector3(3f));
            MeshHandle box = scene.LoadMesh(MeshPrimitives.Box());
            return _ => scene.Draw(box, Matrix4x4.Identity);
        }, output, compareGolden: false, verifyNativeDraws: (scene, _) =>
        {
            Assert.InRange(scene.CurrentFrameView.Width, 1, width - 1);
            Assert.InRange(scene.CurrentFrameView.Height, 1, height - 1);
        });
    }

    [NativeRendererCandidateTheory]
    [InlineData(32)]
    public void NativeSnapshotReturnsTheSecondFrameByDefault(int width)
    {
        string? previous = Environment.GetEnvironmentVariable("KE_RENDERER");
        Environment.SetEnvironmentVariable("KE_RENDERER", "native");
        try
        {
            bool firstFrame = true;
            byte[] rgba = Render3DSnapshot.Capture(width, 24, scene =>
            {
                scene.Post.Background = BackgroundMode.Solid;
                scene.Post.RenderScale = RenderScale.MatchViewport;
            }, scene =>
            {
                scene.Post.BackgroundColor = firstFrame ? new Color(1f, 0f, 0f, 1f) : new Color(0f, 0f, 1f, 1f);
                firstFrame = false;
            });

            int center = 4 * (width * 12 + width / 2);
            Assert.True(rgba[center + 2] > rgba[center]);
        }
        finally
        {
            Environment.SetEnvironmentVariable("KE_RENDERER", previous);
        }
    }
}

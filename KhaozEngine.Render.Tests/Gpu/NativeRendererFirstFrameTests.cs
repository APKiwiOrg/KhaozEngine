using System;
using System.Collections.Generic;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Render3D;
using Xunit;
using Xunit.Abstractions;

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
            var fixture = new GoldenSnapshotTests(output);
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
}

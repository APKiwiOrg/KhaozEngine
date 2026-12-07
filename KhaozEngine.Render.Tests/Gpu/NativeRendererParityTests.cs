using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Render3D;
using Xunit;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
public sealed class NativeRendererParityTests(ITestOutputHelper output)
{
    [NativeRendererCandidateTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void PairedCaptureChecksTheRealPacketsBeforeRecordingNative(bool changeNativeInput)
    {
        using var gpu = GpuDeviceContext.CreateHeadless();
        var device = gpu.GpuDevice;
        Assert.True(device is CppGpuDevice or CppMetalDevice, $"Expected a C++ candidate, got {device.GetType()}.");

        int scenes = 0;
        void Capture() => PairedRendererParity.Run(device, "paired_rigid", 64, 48, scene =>
        {
            var mesh = scene.LoadMesh(MeshPrimitives.Box());
            bool change = ++scenes == 2 && changeNativeInput;
            return _ =>
            {
                scene.CameraCut();
                scene.EffectTimeSeconds = 2.5f;
                scene.Draw(mesh, Matrix4x4.CreateTranslation(change ? 1 : 0, 0, 0));
            };
        }, output, compareGolden: false);

        if (changeNativeInput)
            Assert.Throws<EqualException>(Capture);
        else
        {
            var refusal = Assert.Throws<NativeRendererException>(Capture);
            Assert.Equal(NativeRendererRefusal.FeatureUnported, refusal.Reason);
            Assert.Equal(NativeRendererFeature.FrameRecording, refusal.Feature);
        }
    }
}

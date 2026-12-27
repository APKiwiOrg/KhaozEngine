using System;
using System.Numerics;
using System.Threading;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererParityTests(ITestOutputHelper output)
{
    [NativeRendererCandidateTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ManagedCaptureControlReachesFullResolutionComparison(bool differentMesh)
    {
        using var gpu = OpenCandidate();
        int scenes = 0;
        PairedPixelComparison Capture() => PairedRendererParity.Run(gpu.GpuDevice, "paired_control", 64, 48, scene =>
        {
            scene.Post.Starfield = false;
            scene.Post.BackgroundColor = Color.Black;
            bool change = ++scenes == 2 && differentMesh;
            var mesh = scene.LoadMesh(MeshPrimitives.Box(change ? .05f : 2f));
            scene.Camera.Frame(Vector3.Zero, new Vector3(3f));
            return _ => scene.Draw(mesh, Matrix4x4.Identity);
        }, output, compareGolden: false, comparisonRenderer: RendererKind.Managed);

        if (differentMesh)
            Assert.Throws<TrueException>(() => Capture());
        else
        {
            var comparison = Capture();
            Assert.Equal(0, comparison.MaxChannelDifference);
            Assert.Equal(0, comparison.PixelsAboveOne);
            Assert.Null(comparison.WorstPixel);
        }
    }

    [NativeRendererCandidateTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void PairedCaptureChecksTheRealPacketsBeforeRecordingNative(bool changeNativeInput)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;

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
            Capture();
    }

    static int s_deviceNamed;

    internal static GpuDeviceContext OpenCandidate()
    {
        var gpu = GpuDeviceContext.CreateHeadless();
        if (gpu.GpuDevice is CppGpuDevice or CppMetalDevice)
        {
            // CI reads the device of a test host from its output (scripts/native_renderer_provider.py).
            if (Interlocked.Exchange(ref s_deviceNamed, 1) == 0)
                Console.WriteLine($"KE_NATIVE_RENDERER_DEVICE {gpu.GpuDevice.Capabilities.DeviceName}");
            return gpu;
        }

        var actual = gpu.GpuDevice.GetType();
        gpu.Dispose();
        throw new XunitException($"Expected a C++ candidate, got {actual}.");
    }
}

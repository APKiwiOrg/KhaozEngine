using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    [NativeFact]
    [Trait("VulkanFixture", "Window")]
    public async Task ManagedWindowPresentRoutesTheBorrowedFramebufferAndRejectsStaleRecordings()
    {
        var probe = Directory.CreateTempSubdirectory("ke-gpu-window-frame-");
        try
        {
            string native = NativeFileName("khaoz_native");
            foreach (string source in Directory.EnumerateFiles(AppContext.BaseDirectory))
            {
                string name = Path.GetFileName(source);
                if (name != native)
                    File.Copy(source, Path.Combine(probe.FullName, name));
            }

            string assetFolder = probe.CreateSubdirectory(
                Path.Combine("runtimes", RuntimeInformation.RuntimeIdentifier, "native")).FullName;
            File.Copy(FixturePath("KE_GPU_WINDOW_FIXTURE_LIBRARY"), Path.Combine(assetFolder, native));
            await VerifyLoaderProbe(ProbeStartInfo(probe, "window-frame-fixture"));
        }
        finally
        {
            probe.Delete(recursive: true);
        }
    }

    static unsafe int VerifyWindowFrameFixture()
    {
        nint fixture = NativeLibraryGate.Require();
        var begin = (delegate* unmanaged[Cdecl]<uint, void>)
            NativeLibrary.GetExport(fixture, "khaoz_test_begin_window_admission");
        var open = (delegate* unmanaged[Cdecl]<khaoz_gpu_device_windowed_desc*, ulong*, khaoz_gpu_refusal*, int>)
            NativeLibrary.GetExport(fixture, "khaoz_test_create_windowed");
        var end = (delegate* unmanaged[Cdecl]<void>)NativeLibrary.GetExport(fixture, "khaoz_test_end_window_admission");
        begin(4);
        try
        {
            var provider = new CppVulkanProvider(createWindow: (request, device, refusal) => open(request, device, refusal));
            var request = new GpuWindowHostRequest(WindowRequest());
            using var device = Assert.IsType<CppGpuDevice>(provider.OpenWindowFixture(in request).Device);
            var framebuffer = Assert.IsAssignableFrom<IGpuFramebuffer>(device.SwapchainFramebuffer);
            var initial = device.ReadPresentation();
            Assert.True(device.SyncToVerticalBlank);
            Assert.Equal(640u, framebuffer.Width);
            Assert.Equal(480u, framebuffer.Height);
            Assert.Null(framebuffer.Outputs.Depth);
            Assert.Equal(1, framebuffer.Outputs.SampleCount);
            Assert.Equal(GpuPixelFormat.B8G8R8A8UNorm, Assert.Single(framebuffer.Outputs.Colour));

            framebuffer.Dispose();
            using var writer = RecordClear(device, framebuffer);
            using var stale = RecordClear(device, framebuffer);
            device.Submit(writer);
            device.Present();
            var current = device.ReadPresentation();
            Assert.Same(framebuffer, device.SwapchainFramebuffer);
            Assert.Equal(1ul, current.presents);
            var refusal = Assert.Throws<VulkanPresentationException>(() => device.Submit(stale));
            Assert.Equal(VulkanPresentationRefusal.StaleFrame, refusal.Reason);
            Assert.Equal(nameof(IGpuDevice.Submit), refusal.Command);
            Assert.Equal(Assert.IsType<CppGpuCommands>(stale).Handle, refusal.SubjectHandle);
            Assert.Equal(initial.sequence, refusal.RecordedSequence);
            Assert.Equal(current.sequence, refusal.CurrentSequence);
            return 0;
        }
        finally
        {
            end();
        }
    }

    static IGpuCommandList RecordClear(IGpuDevice device, IGpuFramebuffer framebuffer)
    {
        var commands = device.Factory.CreateCommandList();
        commands.Begin();
        commands.SetFramebuffer(framebuffer);
        commands.ClearColorTarget(0, new Color(0.5f, 0.25f, 1f, 1f));
        commands.End();
        return commands;
    }
}

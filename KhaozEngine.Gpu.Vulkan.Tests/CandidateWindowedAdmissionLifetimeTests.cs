using System;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    [NativeTheory]
    [Trait("VulkanFixture", "Window")]
    [InlineData(false)]
    [InlineData(true)]
    public unsafe void WindowAdmissionReturnsTheLeaseWithoutADevice(bool idleFails)
    {
        WithWindowFixture(idleFails ? 1u : 0u, create =>
        {
            var startup = new khaoz_gpu_device_diagnostic_desc
            {
                size = (uint)sizeof(khaoz_gpu_device_diagnostic_desc),
                version = KhaozNative.KHAOZ_GPU_DESCRIPTOR_VERSION,
                legacy = new()
                {
                    size = (uint)sizeof(khaoz_gpu_device_desc),
                    version = KhaozNative.KHAOZ_GPU_DESCRIPTOR_VERSION,
                },
                backend = (uint)khaoz_gpu_backend.KHAOZ_GPU_BACKEND_VULKAN,
                frames_in_flight = 2,
            };
            var wire = CppVulkanWindowedDevice.BuildRequest(new GpuWindowHostRequest(WindowRequest()), startup);
            wire.flags |= (uint)khaoz_gpu_window_flag.KHAOZ_GPU_WINDOW_ADMISSION_ONLY;
            ulong device = 1;
            khaoz_gpu_refusal refusal;
            Assert.Equal((int)khaoz_status_code.KHAOZ_OK, create(&wire, &device, &refusal));
            Assert.Equal(0ul, device);
        });
    }

    [NativeFact]
    [Trait("VulkanFixture", "Window")]
    public void ManagedWindowAdmissionKeepsEachAdapterRefusal()
    {
        WithWindowFixture(2, create =>
        {
            var provider = new CppVulkanProvider(createWindow: create);
            var failure = Assert.Throws<VulkanBackendCreationStateException>(() => provider.CreateForWindow(WindowRequest()));
            Assert.Equal(VulkanBackendCreationRefusal.WindowAdaptersRejected, failure.Reason);
            Assert.Equal(GpuWindowKind.X11, failure.WindowKind);
            Assert.Equal(new[] { "Discrete", "llvmpipe" }, failure.CandidateNames);
            Assert.Equal(new VulkanBackendCreationRefusal?[]
            {
                VulkanBackendCreationRefusal.WindowSwapchainExtensionMissing,
                VulkanBackendCreationRefusal.WindowPresentQueueMissing,
            }, failure.CandidateWindowRefusals);
        });
    }

    [NativeTheory]
    [Trait("VulkanFixture", "Window")]
    [InlineData(false)]
    [InlineData(true)]
    public void ManagedWindowCreationNamesTheMissingDriver(bool driverWithoutDevice)
        => WithWindowFixture(driverWithoutDevice ? 12u : 11u, create => Assert.Equal(VulkanBackendCreationRefusal.DriverMissing, CreationReason(
            Record.Exception(() => new CppVulkanProvider(createWindow: create).CreateForWindow(WindowRequest())))));

    static GpuWindowedDeviceRequest WindowRequest()
        => new(new(GpuWindowKind.X11, 1, 2), 320, 240, true);

    static unsafe void WithWindowFixture(uint scenario, Action<CppVulkanWindowedDevice.NativeCreate> check)
    {
        nint fixture = NativeLibrary.Load(FixturePath("KE_GPU_WINDOW_FIXTURE_LIBRARY"));
        try
        {
            var begin = (delegate* unmanaged[Cdecl]<uint, void>)
                NativeLibrary.GetExport(fixture, "khaoz_test_begin_window_admission");
            var open = (delegate* unmanaged[Cdecl]<khaoz_gpu_device_windowed_desc*, ulong*, khaoz_gpu_refusal*, int>)
                NativeLibrary.GetExport(fixture, "khaoz_test_create_windowed");
            var released = (delegate* unmanaged[Cdecl]<uint>)
                NativeLibrary.GetExport(fixture, "khaoz_test_window_admission_released");
            var end = (delegate* unmanaged[Cdecl]<void>)
                NativeLibrary.GetExport(fixture, "khaoz_test_end_window_admission");
            begin(scenario);
            try
            {
                check((request, device, refusal) => open(request, device, refusal));
                Assert.Equal(1u, released());
            }
            finally
            {
                end();
            }
        }
        finally
        {
            NativeLibrary.Free(fixture);
        }
    }
}

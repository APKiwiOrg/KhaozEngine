using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Tests.Gpu;
using KhaozEngine.Tests.Native;
using Xunit;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_gpu_reason;
using static KhaozEngine.Native.Interop.khaoz_render_reason;
using static KhaozEngine.Native.Interop.khaoz_status_code;

namespace KhaozEngine.Tests.Render3D;

[Collection("GpuBackendProvidersSerial")]
public sealed class NativeBundleProgramTests
{
    [NativeFact]
    [Trait("GpuCandidate", "Required")]
    [Trait("NativeRendererGpu", "Required")]
    public unsafe void RealBundleWarmsRigidAndPrecisePrograms()
    {
        var (backend, device, handle) = OpenCandidate();
        using var owner = device;
        var desc = new khaoz_render_renderer_desc
        {
            size = (uint)sizeof(khaoz_render_renderer_desc),
            version = KHAOZ_RENDER_DESCRIPTOR_VERSION,
            device = handle,
            backend = (uint)NativeBundlePrograms.DeclaredBackend(backend),
            host_color_count = 1,
            host_depth_format = KhaozNative.KHAOZ_RENDER_NO_DEPTH,
            host_sample_count = 1,
        };
        ulong renderer;
        Assert.Equal((int)KHAOZ_OK, khaoz_render_renderer_create(&desc, &renderer, null));
        try
        {
            var bundle = (GpuShaderBundle)Render3DShaderBundle.Source;
            var results = NativeBundlePrograms.Register(renderer, backend, eager: true);
            Assert.Equal(bundle.Programs.Count + bundle.ComputePrograms.Count, results.Length);
            var rigid = bundle.Get("model.rigid");
            AssertCreated(results, rigid.Id, rigid.Variant);
            var precise = bundle.Get("coverage.model");
            Assert.True(precise.VertexPreciseMath);
            AssertCreated(results, precise.Id, precise.Variant);
            var compute = bundle.GetCompute("ocean.row", "n32");
            AssertCreated(results, compute.Id, compute.Variant);
        }
        finally
        {
            Assert.Equal((int)KHAOZ_OK, khaoz_render_renderer_destroy(renderer, null));
        }
    }

    static (GpuBackendKind Backend, IGpuDevice Device, ulong Handle) OpenCandidate()
    {
        if (VulkanTestProvider.ExplicitMode == "candidate")
        {
            const GpuBackendKind backend = GpuBackendKind.VulkanNative;
            var device = Assert.IsType<CppGpuDevice>(GpuBackendProviders.Require(backend).CreateHeadless().Device);
            return (backend, device, device.Handle);
        }
        if (MetalTestProvider.IsCandidate)
        {
            const GpuBackendKind backend = GpuBackendKind.MetalNative;
            var device = Assert.IsType<CppMetalDevice>(GpuBackendProviders.Require(backend).CreateHeadless().Device);
            return (backend, device, device.RequireHandle());
        }
        throw new InvalidOperationException("Select the Vulkan or Metal candidate for this native GPU test.");
    }

    static void AssertCreated(NativeBundleProgramResult[] results, string id, string variant)
    {
        var result = Assert.Single(results, row => row.Id == id && row.Variant == variant);
        Assert.Equal((KHAOZ_RENDER_REASON_NONE, (int)KHAOZ_OK, KHAOZ_GPU_REASON_NONE),
            (result.Reason, result.GpuStatus, result.GpuReason));
        Assert.NotEqual(0ul, result.Program);
    }
}

using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using Xunit;
using static KhaozEngine.Native.Interop.khaoz_render_reason;
using static KhaozEngine.Native.Interop.khaoz_status_code;

namespace KhaozEngine.Tests.Render3D;

public sealed class NativeRendererRefusalTests
{
    [Fact]
    public void StatusOnlyRegistrationFailureHasNoProgramIdentity()
    {
        var bundle = (GpuShaderBundle)Render3DShaderBundle.Source;
        var refusal = NativeBundlePrograms.ToRegistrationException((int)KHAOZ_ERROR_OUT_OF_MEMORY,
            default, GpuBackendKind.VulkanNative, bundle);

        Assert.Equal(NativeRendererRefusal.OutOfMemory, refusal.Reason);
        Assert.Equal((int)KHAOZ_ERROR_OUT_OF_MEMORY, refusal.NativeStatus);
        Assert.Null(refusal.ProgramIndex);
        Assert.Null(refusal.ProgramId);
        Assert.Null(refusal.ProgramVariant);
    }

    [Theory]
    [InlineData((uint)KHAOZ_RENDER_REASON_DESCRIPTOR_BACKEND, NativeRendererRefusal.DescriptorBackend, 77u)]
    [InlineData((uint)KHAOZ_RENDER_REASON_RESOURCE_RETIREMENT, NativeRendererRefusal.ResourceRetirement, null)]
    public void MapsRendererRefusalAndItsIdentifiers(uint reason, NativeRendererRefusal expected, uint? backendValue)
    {
        var details = new khaoz_render_refusal { reason = reason, device = 21, renderer = 37, descriptor_value = 77 };
        var refusal = new NativeRenderFailure(-1, details, GpuBackendKind.VulkanNative).ToException();

        Assert.Equal(expected, refusal.Reason);
        Assert.Equal(backendValue, refusal.DescriptorValue);
        Assert.Equal(reason, refusal.NativeReasonCode);
        Assert.Equal(21ul, refusal.DeviceToken);
        Assert.Equal(37ul, refusal.RendererToken);
    }
}

using System;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    [NativeTheory]
    [InlineData(GpuPixelFormat.R32Float, 4, false)]
    [InlineData(GpuPixelFormat.D32FloatS8UInt, 5, false)]
    [InlineData(GpuPixelFormat.R32Float, 4, true)]
    [InlineData(GpuPixelFormat.D32FloatS8UInt, 5, true)]
    public void DepthUploadAndCopyReadBackTheDepthAspect(GpuPixelFormat format, int bytesPerTexel, bool managed)
    {
        using var device = OpenTextureParityDevice(managed);
        using var source = device.Factory.CreateTexture(new(2, 1, format, GpuTextureUsage.DepthStencil));
        using var destination = device.Factory.CreateTexture(new(2, 1, format, GpuTextureUsage.DepthStencil));
        using var staging = device.Factory.CreateTexture(new(2, 1, format, GpuTextureUsage.Staging));
        float[] expected = [0.375f, 0.625f];
        byte[] upload = new byte[2 * bytesPerTexel];
        MemoryMarshal.AsBytes(expected.AsSpan()).CopyTo(upload);
        device.UpdateTexture(source, upload, 0, 0, 2, 1);

        using var commands = device.Factory.CreateCommandList();
        using (GpuRecording.Open(device, commands, nameof(DepthUploadAndCopyReadBackTheDepthAspect)))
        {
            commands.CopyTexture(source, destination);
            commands.CopyTexture(destination, staging);
        }
        device.Submit(commands);
        var map = device.Map(staging, GpuMapMode.Read);
        try
        {
            Assert.Equal((uint)(2 * bytesPerTexel), map.RowPitch);
            var observed = new float[expected.Length];
            Marshal.Copy(map.Data, observed, 0, observed.Length);
            Assert.Equal(expected, observed);
        }
        finally
        {
            device.Unmap(staging);
        }
        AssertTextureParityValidated(device);
    }

    [NativeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void CubeAttachmentWritesTheFirstFaceOnly(bool managed)
    {
        using var device = OpenTextureParityDevice(managed);
        using var texture = device.Factory.CreateTexture(new(1, 1, MipFormat,
            GpuTextureUsage.Cubemap | GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
        using var framebuffer = device.Factory.CreateFramebuffer(null, texture);
        using var commands = device.Factory.CreateCommandList();
        using (GpuRecording.Open(device, commands, nameof(CubeAttachmentWritesTheFirstFaceOnly)))
        {
            commands.SetFramebuffer(framebuffer);
            commands.ClearColorTarget(0, Color.FromBytes(255, 0, 255));
        }
        device.Submit(commands);

        Assert.Equal(new byte[] { 255, 0, 255, 255 }, GpuReadback.ToRgbaMip(device, texture, 0, 0, 1, 1));
        Assert.Equal(new byte[4], GpuReadback.ToRgbaMip(device, texture, 0, 5, 1, 1));
        AssertTextureParityValidated(device);
    }

    [NativeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void StorageAndSampledUsageCanShareATexture(bool managed)
    {
        using var device = OpenTextureParityDevice(managed);
        const GpuTextureUsage usage = GpuTextureUsage.Storage | GpuTextureUsage.Sampled;
        using var texture = device.Factory.CreateTexture(new(1, 1, MipFormat, usage));
        byte[] pixels = [13, 31, 47, 255];
        device.UpdateTexture(texture, pixels, 0, 0, 1, 1);

        Assert.Equal(pixels, GpuReadback.ToRgbaMip(device, texture, 0, 0, 1, 1));
        AssertTextureParityValidated(device);
    }

    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public void TextureAdmissionRefusesTheUnsupportedUsageCombination()
    {
        using var fixture = new CandidateFixture();
        fixture.Invoke(CandidateFixture.Command.DenySampledStorageCombination);
        using var device = Open();
        using var sampled = device.Factory.CreateTexture(new(1, 1, MipFormat, GpuTextureUsage.Sampled));
        using var storage = device.Factory.CreateTexture(new(1, 1, MipFormat, GpuTextureUsage.Storage));
        AssertTextureFeatureRefusal(() => device.Factory.CreateTexture(new(1, 1, MipFormat,
            GpuTextureUsage.Sampled | GpuTextureUsage.Storage)));
        AssertValidated(device);
    }

    static IGpuDevice OpenTextureParityDevice(bool managed)
        => managed ? new VulkanBackendProvider().CreateHeadless().Device : Open();

    static void AssertTextureParityValidated(IGpuDevice device)
    {
        if (device is VulkanGpuDevice control)
            Assert.Equal(0, Assert.IsType<VulkanValidationPump>(control.EnabledValidationPump).ErrorCount);
        else
            AssertValidated(device);
    }
}

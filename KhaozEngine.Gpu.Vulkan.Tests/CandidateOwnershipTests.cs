using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    [NativeTheory]
    [InlineData("command-list", "cl")]
    [InlineData("single-fence", "fence")]
    [InlineData("fence-span", "completions")]
    [InlineData("readback", "completion")]
    [InlineData("readback-staging", "staging")]
    [InlineData("copy-source", "src")]
    [InlineData("copy-destination", "dst")]
    [InlineData("subresource-source", "src")]
    [InlineData("resolve-source", "src")]
    [InlineData("mip-texture", "texture")]
    [InlineData("map-texture", "staging")]
    [InlineData("unmap-texture", "staging")]
    [InlineData("fenced-map-texture", "staging")]
    [InlineData("fenced-map-fence", "fence")]
    [InlineData("update-texture", "texture")]
    public void CrossDeviceRefusalIdentifiesTheOffendingArgument(string operation, string parameter)
    {
        using var device = Open();
        using var foreign = Open();
        using var ownList = device.Factory.CreateCommandList();
        using var otherList = foreign.Factory.CreateCommandList();
        using var ownFence = device.Factory.CreateFence();
        using var otherFence = foreign.Factory.CreateFence();
        using var target = Staging(device);
        using var otherBuffer = Staging(foreign);
        const GpuTextureUsage chain = GpuTextureUsage.Sampled | GpuTextureUsage.GenerateMipmaps;
        using var ownImage = device.Factory.CreateTexture(new(2, 2, MipFormat, GpuTextureUsage.RenderTarget));
        using var ownStaging = device.Factory.CreateTexture(new(2, 2, MipFormat, GpuTextureUsage.Staging));
        using var otherImage = foreign.Factory.CreateTexture(new(2, 2, MipFormat, GpuTextureUsage.RenderTarget));
        using var otherStaging = foreign.Factory.CreateTexture(new(2, 2, MipFormat, GpuTextureUsage.Staging));
        using var otherChain = foreign.Factory.CreateTexture(new(2, 2, MipFormat, chain, mipLevels: 2));
        using var recording = device.Factory.CreateCommandList();
        var fenced = Assert.IsAssignableFrom<IGpuFencedReadback>(device);

        RecordTransfer(device, target, ownList);
        otherList.Begin();
        otherList.End();
        recording.Begin();
        IGpuTexture? texture = operation switch
        {
            "copy-source" or "resolve-source" or "update-texture" => otherImage,
            "copy-destination" or "subresource-source" or "map-texture" or "unmap-texture" or "fenced-map-texture" => otherStaging,
            "mip-texture" => otherChain,
            _ => null,
        };
        ulong offender = texture is not null ? Assert.IsType<CppGpuTexture>(texture).Handle
            : operation == "readback-staging" ? Assert.IsType<CppGpuBuffer>(otherBuffer).Handle : operation == "command-list"
            ? Assert.IsType<CppGpuCommands>(otherList).Handle : Assert.IsType<CppGpuFence>(otherFence).Handle;

        void Attempt()
        {
            switch (operation)
            {
                case "command-list": device.Submit(otherList); break;
                case "single-fence": device.Submit(ownList, otherFence); break;
                case "fence-span": device.Submit(ownList, new[] { ownFence, otherFence }); break;
                case "readback": device.TryReadBuffer(target, otherFence, 0, new byte[sizeof(uint)]); break;
                case "readback-staging": device.TryReadBuffer(otherBuffer, ownFence, 0, new byte[sizeof(uint)]); break;
                case "copy-source": recording.CopyTexture(otherImage, ownStaging); break;
                case "copy-destination": recording.CopyTexture(ownImage, otherStaging); break;
                case "subresource-source": recording.CopyTextureSubresource(otherStaging, 0, 0, ownImage, 0, 0, 2, 2); break;
                case "resolve-source": recording.ResolveTexture(otherImage, ownImage, preserveSource: true); break;
                case "mip-texture": recording.GenerateMipmaps(otherChain); break;
                case "map-texture": device.Map(otherStaging, GpuMapMode.Read); break;
                case "unmap-texture": device.Unmap(otherStaging); break;
                case "fenced-map-texture": fenced.MapForRead(otherStaging, ownFence); break;
                case "fenced-map-fence": fenced.MapForRead(ownStaging, otherFence); break;
                case "update-texture": device.UpdateTexture(otherImage, new byte[16], 0, 0, 2, 2); break;
                default: throw new ArgumentOutOfRangeException(nameof(operation));
            }
        }

        var error = Assert.Throws<GpuResourceOwnershipArgumentException>((Action)Attempt);
        Assert.Equal(GpuResourceOwnershipRefusal.DifferentDevice, error.Reason);
        Assert.Equal(parameter, error.ParamName);
        Assert.Equal(offender, error.ResourceHandle);
        Assert.Equal(Assert.IsType<CppGpuDevice>(device).Handle, error.ExpectedOwner);
        Assert.Equal(Assert.IsType<CppGpuDevice>(foreign).Handle, error.ActualOwner);
        Assert.Equal(GpuBackendKind.VulkanNative, error.ExpectedBackend);
        Assert.Equal(texture is not null ? "texture" : operation == "command-list" ? "command list"
            : operation == "readback-staging" ? "buffer" : "fence", error.ResourceKind);
        Assert.False(string.IsNullOrEmpty(error.Context));
        recording.End();
        device.Submit(ownList, ownFence);
        device.WaitForIdle();
        Assert.Equal(Data, Read(device, target, ownFence));
        AssertValidated(device);
        AssertValidated(foreign);
    }
}

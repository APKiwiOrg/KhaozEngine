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
    public void CrossDeviceRefusalIdentifiesTheOffendingArgument(string operation, string parameter)
    {
        using var device = Open();
        using var foreign = Open();
        using var ownList = device.Factory.CreateCommandList();
        using var otherList = foreign.Factory.CreateCommandList();
        using var ownFence = device.Factory.CreateFence();
        using var otherFence = foreign.Factory.CreateFence();
        using var target = Staging(device);

        RecordTransfer(device, target, ownList);
        otherList.Begin();
        otherList.End();
        ulong offender = operation == "command-list"
            ? Assert.IsType<CppGpuCommands>(otherList).Handle : Assert.IsType<CppGpuFence>(otherFence).Handle;

        void Attempt()
        {
            switch (operation)
            {
                case "command-list": device.Submit(otherList); break;
                case "single-fence": device.Submit(ownList, otherFence); break;
                case "fence-span": device.Submit(ownList, new[] { ownFence, otherFence }); break;
                case "readback": device.TryReadBuffer(target, otherFence, 0, new byte[sizeof(uint)]); break;
                default: throw new ArgumentOutOfRangeException(nameof(operation));
            }
        }

        var error = Assert.Throws<GpuResourceOwnershipArgumentException>((Action)Attempt);
        Assert.Equal(GpuResourceOwnershipRefusal.DifferentDevice, error.Reason);
        Assert.Equal(parameter, error.ParamName);
        Assert.Equal(offender, error.ResourceHandle);
        Assert.Equal(Assert.IsType<CppGpuDevice>(device).Handle, error.ExpectedOwner);
        Assert.Equal(Assert.IsType<CppGpuDevice>(foreign).Handle, error.ActualOwner);
        device.Submit(ownList, ownFence);
        device.WaitForIdle();
        Assert.Equal(Data, Read(device, target, ownFence));
        AssertValidated(device);
        AssertValidated(foreign);
    }
}

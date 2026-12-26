using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Windowing;
using Xunit;

namespace KhaozEngine.Tests.Windowing;

public sealed class StartupFailureCauseTests
{
    [Theory]
    [InlineData(VulkanBackendCreationRefusal.DriverMissing, nameof(StartupFailureCause.DriverMissing))]
    [InlineData(VulkanBackendCreationRefusal.DriverTooOld, nameof(StartupFailureCause.DriverTooOld))]
    [InlineData(VulkanBackendCreationRefusal.MachineUnsupported, nameof(StartupFailureCause.DriverLacksFeature))]
    [InlineData(VulkanBackendCreationRefusal.LoaderUnavailable, nameof(StartupFailureCause.DriverLacksFeature))]
    [InlineData(VulkanBackendCreationRefusal.PhysicalDevicesMissing, nameof(StartupFailureCause.DriverLacksFeature))]
    [InlineData(VulkanBackendCreationRefusal.EligibleDeviceMissing, nameof(StartupFailureCause.DriverLacksFeature))]
    [InlineData(VulkanBackendCreationRefusal.WindowInstanceExtensionMissing, nameof(StartupFailureCause.DriverLacksFeature))]
    [InlineData(VulkanBackendCreationRefusal.WindowSwapchainExtensionMissing, nameof(StartupFailureCause.DriverLacksFeature))]
    [InlineData(VulkanBackendCreationRefusal.WindowPresentQueueMissing, nameof(StartupFailureCause.DriverLacksFeature))]
    [InlineData(VulkanBackendCreationRefusal.WindowSurfaceProfileUnsupported, nameof(StartupFailureCause.DriverLacksFeature))]
    [InlineData(VulkanBackendCreationRefusal.WindowAdaptersRejected, nameof(StartupFailureCause.DriverLacksFeature))]
    [InlineData(VulkanBackendCreationRefusal.WindowAdapterSelectionDeclined, nameof(StartupFailureCause.DriverLacksFeature))]
    [InlineData(VulkanBackendCreationRefusal.NativeLibraryUnavailable, nameof(StartupFailureCause.GameFilesIncomplete))]
    [InlineData(VulkanBackendCreationRefusal.WindowKindUnsupported, nameof(StartupFailureCause.Other))]
    [InlineData(VulkanBackendCreationRefusal.PinnedAdapterUnavailable, nameof(StartupFailureCause.Other))]
    public void Both_Vulkan_refusals_have_the_cause_of_their_reason(VulkanBackendCreationRefusal reason, string expected)
    {
        Assert.Equal(expected, Cause(new VulkanBackendCreationUnsupportedException(reason, "")));
        Assert.Equal(expected, Cause(new VulkanBackendCreationStateException(reason, "")));
    }

    [Theory]
    [InlineData("vkCreateWin32SurfaceKHR", nameof(StartupFailureCause.DriverLacksFeature))]
    [InlineData(null, nameof(StartupFailureCause.Other))]
    public void A_missing_window_surface_blames_the_driver_only_for_a_command_it_lacks(string? command, string expected)
        => Assert.Equal(expected, Cause(new VulkanBackendCreationUnsupportedException(
            VulkanBackendCreationRefusal.WindowSurfaceUnavailable, "") { MissingRequirement = command }));

    [Theory]
    [InlineData(VulkanFeatureRefusal.RequiredFeatureMissing, nameof(StartupFailureCause.DriverLacksFeature))]
    [InlineData(VulkanFeatureRefusal.TextureFormatUsageUnsupported, nameof(StartupFailureCause.Other))]
    public void A_missing_Vulkan_feature_blames_the_driver(VulkanFeatureRefusal reason, string expected)
        => Assert.Equal(expected, Cause(new VulkanFeatureException(reason, "")));

    [Theory]
    [InlineData(MetalBackendCreationRefusal.CandidateUnavailable, nameof(StartupFailureCause.GameFilesIncomplete))]
    [InlineData(MetalBackendCreationRefusal.NativeLibraryUnavailable, nameof(StartupFailureCause.GameFilesIncomplete))]
    [InlineData(MetalBackendCreationRefusal.MachineUnsupported, nameof(StartupFailureCause.Other))]
    public void Both_Metal_refusals_have_the_cause_of_their_reason(MetalBackendCreationRefusal reason, string expected)
    {
        Assert.Equal(expected, Cause(new MetalBackendCreationUnsupportedException(reason, "")));
        Assert.Equal(expected, Cause(new MetalBackendCreationStateException(reason, "")));
    }

    [Theory]
    [InlineData(NativeWindowBackendStatus.LoadFailed, nameof(StartupFailureCause.GameFilesIncomplete))]
    [InlineData(NativeWindowBackendStatus.MissingExport, nameof(StartupFailureCause.GameFilesIncomplete))]
    [InlineData(NativeWindowBackendStatus.AbiMismatch, nameof(StartupFailureCause.GameFilesIncomplete))]
    [InlineData(NativeWindowBackendStatus.UnsupportedRid, nameof(StartupFailureCause.Other))]
    public void A_window_without_its_library_blames_the_game_files(NativeWindowBackendStatus status, string expected)
        => Assert.Equal(expected, Cause(new NativeWindowException(new NativeWindowBackendFailure(status, "win-x64", 2, 1),
            "", new InvalidOperationException())));

    [Fact]
    public void A_window_or_error_without_a_known_reason_has_no_cause_of_its_own()
    {
        Assert.Equal(StartupFailureCause.Other, StartupFailureCauses.Of(new NativeWindowException(WindowPlatformFailureReason.NoDisplay, "")));
        Assert.Equal(StartupFailureCause.Other, StartupFailureCauses.Of(new InvalidOperationException("no Vulkan driver")));
    }

    [Fact]
    public void A_failed_fallback_counts_instead_of_the_stored_choice()
    {
        var stored = new VulkanBackendCreationStateException(VulkanBackendCreationRefusal.EligibleDeviceMissing, "");
        var fallback = new VulkanBackendCreationUnsupportedException(VulkanBackendCreationRefusal.NativeLibraryUnavailable, "");
        Assert.Equal(StartupFailureCause.GameFilesIncomplete, StartupFailureCauses.Of(new GpuNoUsableBackendException(
            GpuNoUsableBackendRefusal.RequestedCreationFailed, "", stored) { FallbackFailure = fallback }));
        Assert.Equal(StartupFailureCause.Other, StartupFailureCauses.Of(new GpuNoUsableBackendException(
            GpuNoUsableBackendRefusal.RequestedCreationFailed, "", stored) { FallbackFailure = new TimeoutException() }));
    }

    [Fact]
    public void A_refusal_that_a_window_factory_wrapped_keeps_its_cause()
        => Assert.Equal(StartupFailureCause.DriverLacksFeature, StartupFailureCauses.Of(new InvalidOperationException("window",
            new VulkanBackendCreationUnsupportedException(VulkanBackendCreationRefusal.MachineUnsupported, ""))));

    static string Cause(Exception failure) => StartupFailureCauses.Of(failure).ToString();
}

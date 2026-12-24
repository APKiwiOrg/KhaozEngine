using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using KhaozEngine.Gpu.Metal;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Native.Interop;
using KhaozEngine.Windowing;

namespace KhaozEngine.Gpu.Qualification;

[JsonDerivedType(typeof(VulkanStartupRefusal), "vulkanCreation")]
[JsonDerivedType(typeof(VulkanDriverStartupRefusal), "vulkanDriver")]
[JsonDerivedType(typeof(MetalStartupRefusal), "metalCreation")]
[JsonDerivedType(typeof(NativeStartupRefusal), "nativeLibrary")]
[JsonDerivedType(typeof(WindowStartupRefusal), "nativeWindow")]
[JsonDerivedType(typeof(WindowHandleStartupRefusal), "nativeWindowHandle")]
[JsonDerivedType(typeof(StockDefaultRefusal), "stockDefault")]
public abstract record StartupRefusal(string Family)
{
    internal static StartupRefusal? From(Exception error) => error switch
    {
        VulkanBackendCreationUnsupportedException e => new VulkanStartupRefusal(nameof(VulkanBackendCreationUnsupportedException), e.Reason)
        {
            WindowKind = e.WindowKind, RequiredTranslationLayer = e.RequiredTranslationLayer, RequiredExtension = e.RequiredExtension,
            MissingRequirement = e.MissingRequirement, Probe = e.Probe, DriverPackage = e.DriverPackage,
            LoaderExceptionType = e.LoaderExceptionType?.FullName, RuntimeIdentifier = e.RuntimeIdentifier,
            ExpectedAbi = e.ExpectedAbi, ActualAbi = e.ActualAbi, Cause = NativeCause(e),
        },
        VulkanBackendCreationStateException e => new VulkanStartupRefusal(nameof(VulkanBackendCreationStateException), e.Reason)
        {
            WindowKind = e.WindowKind, RequiredExtension = e.RequiredExtension, AdapterKey = e.AdapterKey,
            PhysicalDeviceCount = e.PhysicalDeviceCount, CandidateCount = e.CandidateCount, CandidateNames = e.CandidateNames,
            CandidateRejections = e.CandidateRejections, CandidateWindowRefusals = e.CandidateWindowRefusals,
        },
        VulkanResultException e => new VulkanDriverStartupRefusal(e.Reason, e.Call, e.ResultCode, e.ResultToken,
            e.FenceHandle, e.DeviceHandle, e.WindowKind),
        MetalBackendCreationUnsupportedException e => new MetalStartupRefusal(nameof(MetalBackendCreationUnsupportedException), e.Reason)
        {
            WindowKind = e.WindowKind, Backend = e.Backend, MissingRequirement = e.MissingRequirement,
            Operation = e.Operation, RuntimeIdentifier = e.RuntimeIdentifier, ExpectedAbi = e.ExpectedAbi,
            ActualAbi = e.ActualAbi, Cause = NativeCause(e),
        },
        MetalBackendCreationStateException e => new MetalStartupRefusal(nameof(MetalBackendCreationStateException), e.Reason)
        {
            WindowKind = e.WindowKind, Operation = e.Operation, NativeOperation = e.NativeOperation,
            NativeClass = e.NativeClass, DeviceName = e.DeviceName, AdapterKey = e.AdapterKey,
            DriverCall = e.Reason == MetalBackendCreationRefusal.CommandQueueUnavailable ? e.Detail : null,
        },
        MetalBackendCreationArgumentException e => new MetalStartupRefusal(nameof(MetalBackendCreationArgumentException), e.Reason)
        {
            WindowKind = e.WindowKind, ActualWindowKind = e.ActualWindowKind, RequiredWindowKind = e.RequiredWindowKind,
            Operation = e.Operation, NativeOperation = e.NativeOperation, Parameter = e.ParamName,
        },
        MetalBackendCreationPlatformException e => new MetalStartupRefusal(nameof(MetalBackendCreationPlatformException), e.Reason)
        {
            ResourceKind = e.ResourceKind, RequiredOperatingSystem = e.RequiredOperatingSystem, CreationPath = e.CreationPath,
        },
        NativeLibraryUnavailableException e => NativeStartupRefusal.Read(e),
        NativeWindowException e => new WindowStartupRefusal(e.Reason, NativeCause(e)),
        NativeWindowHandleException e => new WindowHandleStartupRefusal(e.Reason),
        _ => null,
    };

    static NativeStartupRefusal? NativeCause(Exception error) => error.InnerException is NativeLibraryUnavailableException native
        ? NativeStartupRefusal.Read(native) : null;
}

public sealed record VulkanStartupRefusal(string Family, VulkanBackendCreationRefusal Reason) : StartupRefusal(Family)
{
    public GpuWindowKind? WindowKind { get; init; }
    public string? RequiredTranslationLayer { get; init; }
    public string? RequiredExtension { get; init; }
    public string? MissingRequirement { get; init; }
    public string? Probe { get; init; }
    public string? DriverPackage { get; init; }
    public string? LoaderExceptionType { get; init; }
    public string? RuntimeIdentifier { get; init; }
    public uint? ExpectedAbi { get; init; }
    public uint? ActualAbi { get; init; }
    public string? AdapterKey { get; init; }
    public uint? PhysicalDeviceCount { get; init; }
    public int? CandidateCount { get; init; }
    public IReadOnlyList<string>? CandidateNames { get; init; }
    public IReadOnlyList<string?>? CandidateRejections { get; init; }
    public IReadOnlyList<VulkanBackendCreationRefusal?>? CandidateWindowRefusals { get; init; }
    public NativeStartupRefusal? Cause { get; init; }
}

public sealed record VulkanDriverStartupRefusal(VulkanResultRefusal Reason, string? Call, int? ResultCode,
    string? ResultToken, ulong? FenceHandle, ulong? DeviceHandle, GpuWindowKind? WindowKind)
    : StartupRefusal(nameof(VulkanResultException));

public sealed record MetalStartupRefusal(string Family, MetalBackendCreationRefusal Reason) : StartupRefusal(Family)
{
    public GpuWindowKind? WindowKind { get; init; }
    public GpuWindowKind? ActualWindowKind { get; init; }
    public GpuWindowKind? RequiredWindowKind { get; init; }
    public GpuBackendKind? Backend { get; init; }
    public string? MissingRequirement { get; init; }
    public string? Operation { get; init; }
    public string? NativeOperation { get; init; }
    public string? NativeClass { get; init; }
    public string? DeviceName { get; init; }
    public string? DriverCall { get; init; }
    public string? Parameter { get; init; }
    public string? RequiredOperatingSystem { get; init; }
    public string? ResourceKind { get; init; }
    public string? CreationPath { get; init; }
    public string? AdapterKey { get; init; }
    public string? RuntimeIdentifier { get; init; }
    public uint? ExpectedAbi { get; init; }
    public uint? ActualAbi { get; init; }
    public NativeStartupRefusal? Cause { get; init; }
}

public enum NativeStartupReason { UnsupportedRid, LoadFailed, MissingExport, AbiMismatch }

public sealed record NativeStartupRefusal(NativeStartupReason Reason, string RuntimeIdentifier, uint ExpectedAbi, uint? ActualAbi)
    : StartupRefusal(nameof(NativeLibraryUnavailableException))
{
    internal static NativeStartupRefusal Read(NativeLibraryUnavailableException error) => new(error.Reason switch
    {
        NativeProbeStatus.UnsupportedRid => NativeStartupReason.UnsupportedRid,
        NativeProbeStatus.LoadFailed => NativeStartupReason.LoadFailed,
        NativeProbeStatus.MissingExport => NativeStartupReason.MissingExport,
        NativeProbeStatus.AbiMismatch => NativeStartupReason.AbiMismatch,
        _ => throw new InvalidOperationException("Unexpected native image refusal."),
    }, error.RuntimeIdentifier, error.ExpectedAbi, error.ActualAbi);
}

public sealed record WindowStartupRefusal(WindowPlatformFailureReason Reason, NativeStartupRefusal? Cause)
    : StartupRefusal(nameof(NativeWindowException));

public sealed record WindowHandleStartupRefusal(NativeWindowHandleFailureReason Reason)
    : StartupRefusal(nameof(NativeWindowHandleException));

/// <summary>The stock start opened a device that is not one of the engine's C++ devices.</summary>
public sealed record StockDefaultRefusal(GpuBackendSource SelectionSource, string Provider, string Device)
    : StartupRefusal("StockDefault");

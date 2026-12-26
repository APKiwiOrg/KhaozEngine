using System;
using System.Linq;
using System.Text.Json.Serialization;
using KhaozEngine.Gpu.Metal.Internal;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;

namespace KhaozEngine.Gpu.Qualification;

public sealed record StartupValidation(bool ApiRequested, bool ApiArmed, uint? ErrorCount,
    string? DeviceClass = null, bool? MetalShadersRequested = null, bool? MetalShadersArmed = null,
    string? RequestedMode = null, string? ObservedMode = null)
{
    [JsonIgnore]
    public bool MeetsRequest => (!ApiRequested || ApiArmed) && ErrorCount is null or 0
        && (MetalShadersRequested != true || MetalShadersArmed == true);

    internal StartupValidation AfterClose(IGpuDevice device)
        => device is CppGpuDevice vulkan
            ? this with { ErrorCount = Math.Max(ErrorCount.GetValueOrDefault(), vulkan.ValidationState.Errors) }
            : this;

    internal static StartupValidation Read(IGpuDevice device) => device switch
    {
        CppGpuDevice vulkan => ReadVulkan(vulkan),
        CppMetalDevice metal => ReadMetal(metal),
        _ => throw new InvalidOperationException("Validation evidence requires a qualification device."),
    };

    static StartupValidation ReadVulkan(CppGpuDevice device)
    {
        var (armed, errors) = device.ValidationState;
        var requested = VulkanValidation.FromEnvironment(out _);
        var selected = device.DiagnosticConfiguration.ObservationOptions.Single(option => option.Key == "validation.actual");
        var expected = VulkanInstanceValidation.Select(requested, armed ? [VulkanValidation.LayerName] : []);
        return new(VulkanValidation.WantsMessenger(requested), armed, errors, RequestedMode: requested.ToString(),
            ObservedMode: selected.Value == expected.DiagnosticConfiguration ? requested.ToString() : null);
    }

    static StartupValidation ReadMetal(CppMetalDevice device)
    {
        string deviceClass = device.ObservedIdentity.DeviceClass
            ?? throw new InvalidOperationException("The native Metal backend did not report its device class.");
        var actual = MetalValidation.ClassifyDevice(deviceClass);
        var launch = MetalValidationReader.Current();
        bool debugDevice = actual == MetalDeviceClass.Debug;
        bool shaderDevice = actual == MetalDeviceClass.ShaderValidation;
        return new(launch.DebugLayerArmed || launch.Requested >= MetalValidationMode.On, debugDevice, null, deviceClass,
            launch.ShaderValidationArmed || launch.Requested == MetalValidationMode.Shaders,
            shaderDevice || (debugDevice && launch.ShaderValidationArmed));
    }
}

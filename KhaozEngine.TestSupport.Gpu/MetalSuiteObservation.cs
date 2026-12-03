using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Gpu.Metal.Internal.ObjC;
using KhaozEngine.Tests.Native;

namespace KhaozEngine.Tests.Gpu;

internal static class MetalSuiteObservation
{
    internal static string? EvidenceDirectory { get; } = Environment.GetEnvironmentVariable("KE_METAL_SUITE_EVIDENCE");

    internal static bool UsesSelectedProvider(string? assembly)
        => assembly is "KhaozEngine.Render.Tests" or "KhaozEngine.TileEdit.Tests";

    internal static void ObserveExecution(string assembly)
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("Metal evidence requires macOS.");
        string directory = EvidenceDirectory!;
        Directory.CreateDirectory(directory);
        var provider = GpuBackendProviders.Require(GpuBackendKind.MetalNative);
        DeviceProof proof;
        using (var context = GpuDeviceContext.CreateHeadless(GpuBackendKind.MetalNative))
        {
            IGpuDevice device = context.GpuDevice;
            bool candidate = device is CppMetalDevice;
            var caps = device.Capabilities;
            var (deviceClass, family) = ReadMetalIdentity(device);
            proof = new(provider.GetType().Name, device.GetType().Name, caps.DeviceName, deviceClass, family,
                ValidationClass(deviceClass), RuntimeInformation.OSDescription, RuntimeInformation.ProcessArchitecture.ToString(),
                caps.SupportsCompletionFences, caps.SupportsCompute, caps.SupportsTimestamps,
                device is CppMetalDevice cpp ? cpp.ReportedSampleMask : (uint)caps.SupportedMsaaSampleCounts,
                device is CppMetalDevice native ? native.ReportedColorAttachments : (uint)caps.MaxColorAttachments,
                caps.MaxRenderTexture2DDimension,
                device.Diagnostics.DeviceLossReason, Environment.GetEnvironmentVariable("MTL_DEBUG_LAYER") == "1",
                Environment.GetEnvironmentVariable("MTL_SHADER_VALIDATION") == "1",
                Environment.GetEnvironmentVariable("MTL_CAPTURE_ENABLED") == "1",
                candidate ? MacNativeTestImage.Read() : null);
        }

        File.WriteAllText(Path.Combine(directory, $"{assembly}-{Environment.ProcessId}.device.json"),
            JsonSerializer.Serialize(proof, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }

    [SupportedOSPlatform("macos")]
    static (string Class, int AppleFamily) ReadMetalIdentity(IGpuDevice device)
    {
        if (device is MetalGpuDevice control) return Describe(control.Handle);

        // The candidate opens the system default Metal device and accepts no adapter override.
        var handle = new MTLDevice(MTLDevice.CreateSystemDefault());
        try
        {
            return handle.IsNull ? (string.Empty, 0) : Describe(handle);
        }
        finally
        {
            if (!handle.IsNull) handle.Release();
        }
    }

    [SupportedOSPlatform("macos")]
    static (string Class, int AppleFamily) Describe(MTLDevice device)
    {
        for (var family = MTLGPUFamily.Apple9; family >= MTLGPUFamily.Apple1; family--)
            if (device.SupportsFamily(family)) return (device.ClassName(), (int)family - (int)MTLGPUFamily.Apple1 + 1);
        return (device.ClassName(), 0);
    }

    static string ValidationClass(string deviceClass)
    {
        var kind = MetalValidation.ClassifyDevice(deviceClass);
        return MetalValidation.IsValidationDevice(kind) ? "Validation" : kind.ToString();
    }

    sealed record DeviceProof(string Provider, string Device, string Adapter, string DeviceClass, int AppleFamily, string ValidationClass, string OperatingSystem, string Architecture,
        bool CompletionFences, bool Compute, bool Timestamps, uint SampleMask, uint ColorAttachmentCount, uint RenderTextureLimit, string? Fault,
        bool ApiValidationRequested, bool ShaderValidationRequested, bool CaptureRequested, MacNativeTestImage? Native);
}

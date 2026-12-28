using System;
using System.Text.Json;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Gpu;

internal sealed class TexturedGoldenVulkanRun : IDisposable
{
    internal const string ProviderVariable = "KE_VULKAN_TEXTURED_GOLDEN_PROVIDER";

    readonly BackendProviderScope _scope;
    readonly ObservedProvider _provider;
    readonly ITestOutputHelper _output;

    TexturedGoldenVulkanRun(string adapter, bool software, ITestOutputHelper output)
    {
        _output = output;
        _provider = new ObservedProvider(adapter, software, output);
        _scope = new BackendProviderScope(GpuBackendKind.VulkanNative, _provider);
    }

    internal static TexturedGoldenVulkanRun? Begin(ITestOutputHelper output)
    {
        if (VulkanTestProvider.ExplicitMode is not null) return null;
        if (Environment.GetEnvironmentVariable(ProviderVariable) is null) return null;

        Require(ProviderVariable, "candidate");
        Require("KE_GPU_TESTS", "1");
        Require(GpuBackendSelector.EnvVarName, "vulkan-native");
        if (Environment.GetEnvironmentVariable("KE_UPDATE_GOLDENS") == "1")
            throw new InvalidOperationException("The textured Vulkan gate compares against the checked-in grid.");
        if (!VulkanValidation.WantsMessenger(VulkanValidation.FromEnvironment(out _)))
            throw new InvalidOperationException("The textured Vulkan gate requires validation.");

        var adapter = VulkanPhysicalDeviceSelection.FromEnvironment();
        bool software = adapter.Kind == VulkanDeviceRequestKind.Llvmpipe;
        if (!software && adapter.Kind != VulkanDeviceRequestKind.NameSubstring)
            throw new ArgumentOutOfRangeException(VulkanPhysicalDeviceSelection.EnvVarName, adapter.RawValue,
                "Pin llvmpipe or a substring of the required adapter name.");
        return new TexturedGoldenVulkanRun(software ? "llvmpipe" : adapter.Name, software, output);
    }

    static void Require(string name, string required)
    {
        string? value = Environment.GetEnvironmentVariable(name);
        if (value != required)
            throw new ArgumentOutOfRangeException(name, value, $"The textured Vulkan gate requires {required}.");
    }

    internal void VerifyCompleted()
    {
        var device = Assert.IsType<CppGpuDevice>(_provider.Device);
        Assert.True(device.IsDisposed);
        uint errors = device.ValidationState.Errors;
        Assert.Equal(0u, errors);
        _output.WriteLine("KE_TEXTURED_GOLDEN_PROOF " + JsonSerializer.Serialize(new
        {
            mode = "candidate",
            provider = nameof(CppVulkanProvider),
            device = nameof(CppGpuDevice),
            adapter = device.Capabilities.DeviceName,
            software_adapter = device.Diagnostics.SoftwareAdapter,
            validation_armed = true,
            validation_errors = errors,
            disposed = true,
        }));
    }

    public void Dispose() => _scope.Dispose();

    sealed class ObservedProvider(string adapter, bool software, ITestOutputHelper output) : IGpuBackendProvider
    {
        readonly CppVulkanProvider _provider = new();
        internal CppGpuDevice? Device { get; private set; }

        public bool IsSupported() => _provider.IsSupported();

        public GpuProviderDevice CreateForWindow(in GpuWindowedDeviceRequest request)
            => throw new NotSupportedException("The textured Vulkan gate creates one headless device.");

        public GpuProviderDevice CreateHeadless()
        {
            Assert.Null(Device);
            GpuProviderDevice created = _provider.CreateHeadless();
            var device = (CppGpuDevice)created.Device;
            try
            {
                Assert.True(device.ValidationState.Armed);
                Assert.Contains(adapter, device.Capabilities.DeviceName, StringComparison.OrdinalIgnoreCase);
                if (software) Assert.True(device.Diagnostics.SoftwareAdapter);
                Device = device;
                output.WriteLine($"Textured scene on {device.Capabilities.DeviceName}");
                return created;
            }
            catch
            {
                device.Dispose();
                throw;
            }
        }
    }
}

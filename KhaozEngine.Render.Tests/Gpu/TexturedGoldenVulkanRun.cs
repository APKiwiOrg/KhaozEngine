using System;
using System.Text.Json;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.TestKit;
using KhaozEngine.Gpu.Vulkan;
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
    readonly string _mode;
    readonly int _controlLeaseCount;

    TexturedGoldenVulkanRun(string mode, string adapter, bool software, IGpuBackendProvider provider, ITestOutputHelper output)
    {
        _mode = mode;
        _output = output;
        _controlLeaseCount = VulkanInstance.LeaseCount;
        _provider = new ObservedProvider(provider, adapter, software, output);
        _scope = new BackendProviderScope(GpuBackendKind.VulkanNative, _provider);
    }

    internal static TexturedGoldenVulkanRun? Begin(ITestOutputHelper output)
    {
        if (VulkanTestProvider.ExplicitMode is not null) return null;
        string? mode = Environment.GetEnvironmentVariable(ProviderVariable);
        if (mode is null) return null;
        IGpuBackendProvider provider = mode switch
        {
            "candidate" => Assert.IsType<CppVulkanProvider>(KhaozEngineVulkan.CreateCandidate()),
            "control" => new VulkanBackendProvider(),
            _ => throw new ArgumentOutOfRangeException(ProviderVariable, mode, "Select candidate or control."),
        };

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
        return new TexturedGoldenVulkanRun(mode, software ? "llvmpipe" : adapter.Name, software, provider, output);
    }

    static void Require(string name, string required)
    {
        string? value = Environment.GetEnvironmentVariable(name);
        if (value != required)
            throw new ArgumentOutOfRangeException(name, value, $"The textured Vulkan gate requires {required}.");
    }

    internal void VerifyCompleted()
    {
        IGpuDevice device = Assert.IsAssignableFrom<IGpuDevice>(_provider.Device);
        uint errors;
        if (device is CppGpuDevice candidate)
        {
            Assert.True(candidate.IsDisposed);
            errors = candidate.ValidationState.Errors;
        }
        else
        {
            Assert.Equal(_controlLeaseCount, VulkanInstance.LeaseCount);
            errors = (uint)Assert.IsType<VulkanValidationPump>(_provider.ControlPump).ErrorCount;
        }

        Assert.Equal(0u, errors);
        _output.WriteLine("KE_TEXTURED_GOLDEN_PROOF " + JsonSerializer.Serialize(new
        {
            mode = _mode,
            provider = _provider.Identity,
            device = device.GetType().Name,
            adapter = device.Capabilities.DeviceName,
            software_adapter = device.Diagnostics.SoftwareAdapter,
            validation_armed = true,
            validation_errors = errors,
            disposed = true,
        }));
    }

    public void Dispose() => _scope.Dispose();

    sealed class ObservedProvider(IGpuBackendProvider provider, string adapter, bool software, ITestOutputHelper output)
        : IGpuBackendProvider
    {
        internal string Identity => provider.GetType().Name;
        internal IGpuDevice? Device { get; private set; }
        internal VulkanValidationPump? ControlPump { get; private set; }

        public bool IsSupported() => provider.IsSupported();

        public GpuProviderDevice CreateForWindow(in GpuWindowedDeviceRequest request)
            => throw new NotSupportedException("The textured Vulkan gate creates one headless device.");

        public GpuProviderDevice CreateHeadless()
        {
            Assert.Null(Device);
            GpuProviderDevice created = provider.CreateHeadless();
            IGpuDevice device = created.Device;
            try
            {
                if (provider is CppVulkanProvider)
                    Assert.True(Assert.IsType<CppGpuDevice>(device).ValidationState.Armed);
                else
                    ControlPump = Assert.IsType<VulkanValidationPump>(Assert.IsType<VulkanGpuDevice>(device).EnabledValidationPump);

                Assert.Contains(adapter, device.Capabilities.DeviceName, StringComparison.OrdinalIgnoreCase);
                if (software) Assert.True(device.Diagnostics.SoftwareAdapter);
                Device = device;
                output.WriteLine($"Textured scene provider {Identity} device {device.GetType().Name} adapter {device.Capabilities.DeviceName}");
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

using System;
using System.Runtime.CompilerServices;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Windowing;

namespace KhaozEngine.Gpu.Qualification;

public sealed class CandidateStartup
{
    static readonly CppVulkanProvider Vulkan = new(qualifyWindows: true);
    static readonly CppMetalProvider Metal = new(observeIdentity: true);

    readonly string _pin;
    readonly GpuBackendKind _backend;
    readonly IGpuBackendProvider _candidate;

    CandidateStartup(string pin, GpuBackendKind backend, IGpuBackendProvider candidate)
        => (_pin, _backend, _candidate) = (pin, backend, candidate);

    public static CandidateStartup RegisterPinned()
    {
        var startup = Environment.GetEnvironmentVariable(GpuBackendSelector.EnvVarName) switch
        {
            "vulkan-native" => new CandidateStartup("vulkan-native", GpuBackendKind.VulkanNative, Vulkan),
            "metal-native" => new CandidateStartup("metal-native", GpuBackendKind.MetalNative, Metal),
            _ => throw new InvalidOperationException("Qualification requires a Vulkan or Metal environment pin."),
        };
        GpuBackendProviders.RegisterIfAbsent(startup._backend, startup._candidate);
        return startup;
    }

    public StartupResult<GpuDeviceContext> OpenHeadless()
        => Open(GpuDeviceContext.CreateHeadless, host => (host.GpuDevice, host.Selection, null));

    internal void RequireRegisteredProvider() => VerifyProvider(GpuBackendProviders.Require(_backend));

    public StartupResult<AppWindow> OpenWindow(Func<AppWindow> createWindow)
        => Open(createWindow, host => (host.GpuDevice, host.BackendSelection, host.WindowHandleKind));

    StartupResult<T> Open<T>(Func<T> create,
        Func<T, (IGpuDevice Device, GpuBackendSelection Selection, GpuWindowKind? Window)> describe) where T : class, IDisposable
    {
        VerifySelection(GpuBackendSelector.Resolve());
        var provider = GpuBackendProviders.Require(_backend);
        T host;
        try
        {
            host = create();
        }
        catch (Exception error) when (ReferenceEquals(provider, _candidate) && StartupRefusal.From(error) is { } refusal)
        {
            VerifyProvider(provider);
            return new(null, new(1, _pin, _backend, RuntimeMode, Refusal: refusal));
        }

        try
        {
            var (device, selection, window) = describe(host);
            VerifyProvider(provider);
            VerifySelection(selection);
            if (device.Backend != _backend || device.GetType() != ExpectedDevice(window is not null))
                throw new InvalidOperationException("The created device did not match the qualification candidate.");

            return new(host, new(1, _pin, _backend, RuntimeMode, Started: StartupSuccess.Read(provider, device, selection, window)));
        }
        catch
        {
            host.Dispose();
            throw;
        }
    }

    void VerifyProvider(IGpuBackendProvider provider)
    {
        var current = GpuBackendProviders.Require(_backend);
        if (!ReferenceEquals(provider, _candidate))
            throw new StartupProviderMismatchException(StartupProviderRefusal.WrongProvider, _pin, _candidate.GetType(), provider.GetType());
        if (!ReferenceEquals(provider, current))
            throw new StartupProviderMismatchException(StartupProviderRefusal.WrongProvider, _pin, _candidate.GetType(), current.GetType());
    }

    void VerifySelection(GpuBackendSelection selection)
    {
        if (selection.Backend != _backend || selection.Source != GpuBackendSource.EnvironmentOverride
            || selection.RequestedOverride != _pin)
            throw new InvalidOperationException("The graphics selection did not honour the qualification pin.");
    }

    Type ExpectedDevice(bool windowed) => (_backend, windowed) switch
    {
        (GpuBackendKind.VulkanNative, false) => typeof(CppGpuDevice),
        (GpuBackendKind.VulkanNative, true) => typeof(CppGpuWindowDevice),
        (GpuBackendKind.MetalNative, false) => typeof(CppMetalDevice),
        (GpuBackendKind.MetalNative, true) => typeof(CppMetalWindowDevice),
        _ => throw new InvalidOperationException("Unknown qualification backend."),
    };

    static StartupRuntimeMode RuntimeMode => RuntimeFeature.IsDynamicCodeSupported
        ? StartupRuntimeMode.Jit : StartupRuntimeMode.NativeAot;
}

using System;
using KhaozEngine.Gpu.Metal.Internal;
using KhaozEngine.Windowing;

namespace KhaozEngine.Gpu.Qualification;

/// <summary>Starts a host with the engine's own registration and selection, as a game does, and reports what that gave it.</summary>
public static class StockStartup
{
    /// <summary>Refuses a process that already named a backend or registered a provider, since its start would not show the default.</summary>
    public static void RequireUntouched()
    {
        var selection = GpuBackendSelector.Resolve();
        if (selection.Source != GpuBackendSource.OsProbe)
            throw new StockStartupException(StockStartupRefusal.BackendPinned) { Pin = selection.RequestedOverride };

        foreach (var backend in Enum.GetValues<GpuBackendKind>())
            if (GpuBackendProviders.TryGet(backend, out var provider))
                throw new StockStartupException(StockStartupRefusal.ProviderRegistered)
                {
                    Backend = backend,
                    Provider = provider!.GetType().FullName,
                };
    }

    public static StartupResult<GpuDeviceContext> OpenHeadless()
    {
        GpuBackends.RegisterResolvedIfUnregistered();
        // The stock Metal provider reads the device class only while something observes the creation.
        using var observed = MetalDeviceObservation.Use(static (_, _) => { });
        return Open(GpuDeviceContext.CreateHeadless, host => (host.GpuDevice, host.Selection, null));
    }

    public static StartupResult<AppWindow> OpenWindow(Func<AppWindow> createWindow)
        => Open(createWindow, host => (host.GpuDevice, host.BackendSelection, host.WindowHandleKind));

    static StartupResult<T> Open<T>(Func<T> create,
        Func<T, (IGpuDevice Device, GpuBackendSelection Selection, GpuWindowKind? Window)> describe) where T : class, IDisposable
    {
        T host;
        try
        {
            host = create();
        }
        catch (Exception error) when (StartupRefusal.From(error) is { } refusal)
        {
            return new(null, Report(GpuBackendSelector.Resolve()) with { Refusal = refusal });
        }

        StartupReport report;
        try
        {
            var (device, selection, window) = describe(host);
            var provider = GpuBackendProviders.Require(selection.Backend);
            report = device is INativeGpuToken
                ? Report(selection) with { Started = StartupSuccess.Read(provider, device, selection, window) }
                : Report(selection) with
                {
                    Refusal = new StockDefaultRefusal(selection.Source, provider.GetType().FullName!, device.GetType().FullName!),
                };
        }
        catch
        {
            host.Dispose();
            throw;
        }
        if (report.Started is not null) return new(host, report);

        host.Dispose();
        return new(null, report);
    }

    static StartupReport Report(GpuBackendSelection selection)
        => new(1, selection.RequestedOverride, selection.Backend, StartupReport.CurrentRuntimeMode);
}

/// <summary>The reason a process cannot show the engine's stock start.</summary>
public enum StockStartupRefusal
{
    /// <summary>KE_GRAPHICS_BACKEND names a backend.</summary>
    BackendPinned = 0,

    /// <summary>The process registered a provider before the engine did.</summary>
    ProviderRegistered = 1,
}

/// <summary>The process set up its own graphics backend before the stock start.</summary>
public sealed class StockStartupException(StockStartupRefusal reason)
    : InvalidOperationException("A stock start needs a process without a backend variable or a registered provider.")
{
    /// <summary>The rule that refused the start.</summary>
    public StockStartupRefusal Reason { get; } = reason;

    /// <summary>The value of KE_GRAPHICS_BACKEND.</summary>
    public string? Pin { get; init; }

    /// <summary>The backend that already had a provider.</summary>
    public GpuBackendKind? Backend { get; init; }

    /// <summary>The full type name of that provider.</summary>
    public string? Provider { get; init; }
}

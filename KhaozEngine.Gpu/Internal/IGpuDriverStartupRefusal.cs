using System.Collections.Generic;

namespace KhaozEngine.Gpu.Internal;

internal interface IGpuDriverStartupRefusal
{
    bool CanReportRedirect { get; }
    void ReportRedirect(GpuBackendKind requestedBackend);
}

internal static class Direct3D11RedirectMessage
{
    internal static string Describe(IReadOnlyList<string>? adapters, string detail)
    {
        string cards = adapters is { Count: > 0 } ? $" Detected graphics cards: {string.Join(", ", adapters)}." : "";
        return $"Direct3D 11 is no longer supported.{cards} {detail}";
    }
}

using KhaozEngine.Diagnostics;

namespace KhaozEngine.Gpu.Metal.Internal.Cpp;

/// <summary>Reads and reports the environment of one ordinary C++ Metal device, as the managed backend does.</summary>
internal static class CppMetalStartup
{
    internal static bool ReadsDeviceClass => MetalValidationReader.Current().Armed != MetalValidationMode.Off;

    /// <summary>Warns about every setting the backend cannot use and returns the frame depth it takes.</summary>
    internal static int ReportRequest(ILogger log, bool presenting)
    {
        MetalValidationReport.ReportRequest(log, MetalValidationReader.Current());
        CppMetalDeviceRequest.WarnUnlessSystemDefault(MetalDeviceSelection.FromEnvironment(), log);
        int framesInFlight = MetalFramesInFlight.FromEnvironment(out string? unrecognized, presenting);
        if (unrecognized is not null) log.Warn(MetalFramesInFlight.UnrecognizedWarning(unrecognized, presenting));
        return framesInFlight;
    }

    internal static void ReportOpened(ILogger log, int framesInFlight, string? deviceClass)
    {
        log.Info(MetalFramesInFlight.ActiveDescription(framesInFlight));
        if (deviceClass is not null)
            MetalValidationReport.ReportDeviceClass(log, MetalValidationReader.Current(), deviceClass);
    }
}

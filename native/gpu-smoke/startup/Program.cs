#if !PACKED_GPU_SMOKE
using System;
using System.IO;
using KhaozEngine.Gpu.Qualification;

namespace KhaozEngine.Smoke.GpuStartup;

internal static class Program
{
    static int Main(string[] args)
    {
        if (args is not ["headless", var path])
        {
            Console.Error.WriteLine("Usage: DesktopGpuStartupSmoke headless REPORT.json");
            return 1;
        }

        using var result = CandidateStartup.RegisterPinned().OpenHeadless();
        using var file = File.Create(path);
        result.Report.Write(file);
        if (result.Report.Started is not { } started) return 2;
        if (started.Validation.MeetsRequest) return 0;
        Console.Error.WriteLine("The graphics startup did not meet the requested validation profile.");
        return 1;
    }
}
#endif

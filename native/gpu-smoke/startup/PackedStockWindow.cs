#if PACKED_GPU_WINDOW
using KhaozEngine.Gpu.Qualification;

namespace KhaozEngine.Smoke.GpuStartup;

/// <summary>Opens the packed window on the host and the backend the engine picks, as a game does.</summary>
internal static class PackedStockWindow
{
    // The receipt check knows the engine's stock host. The player only records the one it got.
    internal static int Run(string version, string path)
        => PackedWindowProgram.Exercise(StockStartup.OpenWindow(PackedWindowProgram.Create), static opened => opened.Host,
            version, path);
}
#endif

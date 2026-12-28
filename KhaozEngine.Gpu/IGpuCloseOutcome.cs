namespace KhaozEngine.Gpu;

internal interface IGpuCloseOutcome
{
    bool CloseInconclusive { get; }

    /// <summary>Whether the GPU still works on a frame.</summary>
    bool GpuWorkPending => false;
}

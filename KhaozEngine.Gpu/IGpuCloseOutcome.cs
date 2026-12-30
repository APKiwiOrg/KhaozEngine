namespace KhaozEngine.Gpu;

internal interface IGpuCloseOutcome
{
    GpuCloseRefusal? CloseRefusal { get; }

    GpuWindowKind? WindowKind => null;

    /// <summary>Whether the window can be hidden without losing a frame that the close still waits for.</summary>
    bool MayHideWindow => true;
}

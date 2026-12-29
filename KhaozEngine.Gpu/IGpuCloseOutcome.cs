namespace KhaozEngine.Gpu;

internal interface IGpuCloseOutcome
{
    bool CloseInconclusive { get; }

    /// <summary>Whether the window can be hidden without losing a frame that the close still waits for.</summary>
    bool MayHideWindow => true;
}

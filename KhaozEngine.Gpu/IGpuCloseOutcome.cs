namespace KhaozEngine.Gpu;

internal interface IGpuCloseOutcome
{
    bool CloseInconclusive { get; }

    /// <summary>Whether the close waits only for frames that come back once the window is hidden.</summary>
    bool HidingReturnsFrames => true;
}

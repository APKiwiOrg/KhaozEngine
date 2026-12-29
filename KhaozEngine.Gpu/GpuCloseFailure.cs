using System;

namespace KhaozEngine.Gpu;

internal sealed class GpuCloseFailure(Exception error, GpuCloseRefusal reason, bool mayHideWindow, GpuWindowKind? windowKind)
    : Exception(error.Message, error), IGpuCloseOutcome
{
    internal Exception Error { get; } = error;
    public GpuCloseRefusal? CloseRefusal => reason;
    public bool MayHideWindow => mayHideWindow;
    public GpuWindowKind? WindowKind => windowKind;
}

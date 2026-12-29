using System;
using System.Diagnostics;

namespace KhaozEngine.TileWorld;

internal enum TileWaterPublicationPhase { Capture, Comparison, Upload }

internal readonly struct TileWaterPhaseMeasurement(Action<TileWaterPublicationPhase, long, int>? report,
    TileWaterPublicationPhase phase, TileGroundReadValidation? reads = null) : IDisposable
{
    readonly long _start = report is null ? 0 : Stopwatch.GetTimestamp();

    public void Dispose() => report?.Invoke(phase, Stopwatch.GetTimestamp() - _start, reads?.Reads ?? 0);
}

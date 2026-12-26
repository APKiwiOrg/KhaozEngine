using System;

namespace KhaozEngine.Windowing;

/// <summary>The number of frames after which a smoke run ends by itself.</summary>
internal static class FrameLimit
{
    /// <summary>The positive number in <c>KE_MAX_FRAMES</c>, or 0 for a run without a limit.</summary>
    internal static int Read()
        => int.TryParse(Environment.GetEnvironmentVariable("KE_MAX_FRAMES"), out int limit) && limit > 0 ? limit : 0;
}

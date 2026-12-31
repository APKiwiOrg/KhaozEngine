using System;

namespace KhaozEngine.Tests.Gpu;

/// <summary>The follow runs of a test class, all on one device. A trail walk draws its pictures on one scene.</summary>
public sealed class TemporalFollowRuns : IDisposable
{
    public TemporalFollowRuns()
    {
        Ortho = new TemporalFollowCameraRuns(Scenes);
        Perspective = new TemporalPerspectiveFollowRuns(Scenes);
        Lines = new TemporalFollowLinesRuns(Scenes);
        Stops = new TemporalFollowStopRuns(Scenes);
    }

    internal TemporalSharedScenes Scenes { get; } = new();

    internal TemporalFollowCameraRuns Ortho { get; }

    internal TemporalPerspectiveFollowRuns Perspective { get; }

    internal TemporalFollowLinesRuns Lines { get; }

    internal TemporalFollowStopRuns Stops { get; }

    public void Dispose() => Scenes.Dispose();
}

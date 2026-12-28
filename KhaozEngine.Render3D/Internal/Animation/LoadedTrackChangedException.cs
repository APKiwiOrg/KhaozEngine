using System;

namespace KhaozEngine.Render3D.Internal.Animation;

/// <summary>A loaded track's keys changed after their upload, seen by the check that only tests turn on.</summary>
internal sealed class LoadedTrackChangedException(string clipName, int trackIndex, string channel)
    : InvalidOperationException($"Clip '{clipName}', track {trackIndex}, {channel}: a loaded key array was written after its first use.")
{
    internal string ClipName { get; } = clipName;
    internal int TrackIndex { get; } = trackIndex;
    internal string Channel { get; } = channel;
}

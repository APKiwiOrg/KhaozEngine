using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace KhaozEngine.Render3D;

/// <summary>A loader-owned track list with a revision shared by its joint channels.</summary>
internal sealed class LoadedJointTracks : IReadOnlyList<JointTrack>
{
    readonly JointTrack[] _tracks;
    readonly ChannelRevision _revision = new();

    internal LoadedJointTracks(IEnumerable<JointTrack> tracks)
    {
        _tracks = tracks.ToArray();
        foreach (JointTrack track in _tracks)
            track.TrackChannelChanges(_revision);
    }

    internal long Revision => _revision.Value;

    public int Count => _tracks.Length;
    public JointTrack this[int index] => _tracks[index];

    public IEnumerator<JointTrack> GetEnumerator() => ((IEnumerable<JointTrack>)_tracks).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    internal sealed class ChannelRevision
    {
        long _revision;

        internal long Value => Volatile.Read(ref _revision);
        internal void Advance() => Interlocked.Increment(ref _revision);
    }
}

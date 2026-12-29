using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Render3D.Internal.Animation;

/// <summary>A clip's native copy bound to one skeleton's nodes, checked against the clip on every use.</summary>
internal sealed unsafe class NativeClipUpload
{
    const uint TranslationBit = (uint)khaoz_animation_channel_bits.KHAOZ_ANIMATION_CHANNEL_TRANSLATION;
    const uint RotationBit = (uint)khaoz_animation_channel_bits.KHAOZ_ANIMATION_CHANNEL_ROTATION;
    const uint ScaleBit = (uint)khaoz_animation_channel_bits.KHAOZ_ANIMATION_CHANNEL_SCALE;

    readonly NativeAnimationToken _token = new();

    // What the upload was made from: the track entries and, three per track, their channel objects.
    JointTrack[]? _tracks;
    object?[] _channels = [];
    bool[] _loadedOnly = [];
    khaoz_animation_track[] _rows = [];
    bool _built;
    LoadedJointTracks? _loadedTracks;
    long _loadedTrackRevision;

    // The keys as uploaded. Dropped for a clip of loaded channels alone unless the check below is on.
    float[]? _times;
    Vector3[]? _vectors;
    Quaternion[]? _quaternions;

    /// <summary>Compare every loaded channel on every use and throw on a change. The engine's tests turn it on.</summary>
    internal static bool VerifyLoadedTracks { get; set; }

    internal ulong Token => _token.Value;
    internal long Stamp { get; private set; }

    /// <summary>The current upload, or null for a clip with a null track entry, which only the C# loops refuse.</summary>
    internal static NativeClipUpload? Of(AnimationClip clip, Skeleton skeleton)
    {
        ConditionalWeakTable<Skeleton, NativeClipUpload> uploads = clip.NativeUploads
            ?? Interlocked.CompareExchange(ref clip.NativeUploads, new(), null)
            ?? clip.NativeUploads!;
        NativeClipUpload upload = uploads.GetValue(skeleton, static _ => new NativeClipUpload());
        lock (upload) return upload.Sync(clip, skeleton) ? upload : null;
    }

    bool Sync(AnimationClip clip, Skeleton skeleton)
    {
        if (_built)
        {
            long revision = _loadedTracks?.Revision ?? 0;
            if ((_loadedTracks is not null && !VerifyLoadedTracks && revision == _loadedTrackRevision) || Matches(clip))
            {
                _loadedTrackRevision = revision;
                return true;
            }
        }

        IReadOnlyList<JointTrack> tracks = clip.Tracks;
        var loadedTracks = tracks as LoadedJointTracks;
        long loadedRevision = loadedTracks?.Revision ?? 0;
        int count = tracks.Count;
        int times = 0, vectors = 0, quaternions = 0;
        bool allLoaded = true;
        for (int k = 0; k < count; k++)
        {
            JointTrack track = tracks[k];
            if (track is null) return false;
            if (track.Translation is { } t) { times += t.Times.Length; vectors += t.Values.Length; allLoaded &= t.Loaded; }
            if (track.Rotation is { } r) { times += r.Times.Length; quaternions += r.Values.Length; allLoaded &= r.Loaded; }
            if (track.Scale is { } s) { times += s.Times.Length; vectors += s.Values.Length; allLoaded &= s.Loaded; }
        }

        _built = false;
        if (_tracks is null || _tracks.Length != count)
        {
            _tracks = new JointTrack[count];
            _channels = new object?[count * 3];
            _loadedOnly = new bool[count];
            _rows = new khaoz_animation_track[count];
        }
        if (_times is null || _times.Length != times) _times = new float[times];
        if (_vectors is null || _vectors.Length != vectors) _vectors = new Vector3[vectors];
        if (_quaternions is null || _quaternions.Length != quaternions) _quaternions = new Quaternion[quaternions];

        int time = 0, vector = 0, quaternion = 0;
        for (int k = 0; k < count; k++)
        {
            JointTrack track = tracks[k];
            Vector3Track? translation = track.Translation, scale = track.Scale;
            QuaternionTrack? rotation = track.Rotation;
            _tracks[k] = track;
            _channels[3 * k] = translation;
            _channels[3 * k + 1] = rotation;
            _channels[3 * k + 2] = scale;
            _loadedOnly[k] = (translation?.Loaded ?? true) && (rotation?.Loaded ?? true) && (scale?.Loaded ?? true);

            ref khaoz_animation_track row = ref _rows[k];
            row = default;
            row.node = skeleton.NodeForLogicalIndex(track.TargetNode);
            if (translation is not null)
            {
                row.channels |= TranslationBit;
                row.translation = Append(translation.Times, translation.Values, translation.Mode, _vectors, ref time, ref vector);
            }
            if (rotation is not null)
            {
                row.channels |= RotationBit;
                row.rotation = Append(rotation.Times, rotation.Values, rotation.Mode, _quaternions, ref time, ref quaternion);
            }
            if (scale is not null)
            {
                row.channels |= ScaleBit;
                row.scale = Append(scale.Times, scale.Values, scale.Mode, _vectors, ref time, ref vector);
            }
        }

        Publish();
        _loadedTracks = allLoaded ? loadedTracks : null;
        _loadedTrackRevision = loadedRevision;
        _built = true;
        if (allLoaded && !VerifyLoadedTracks) (_times, _vectors, _quaternions) = (null, null, null);
        return true;
    }

    khaoz_animation_channel Append<T>(float[] times, T[] values, InterpolationMode mode, T[] into, ref int time, ref int value)
    {
        var channel = new khaoz_animation_channel
        {
            first_time = (uint)time,
            first_value = (uint)value,
            count = (uint)times.Length,
            step = mode == InterpolationMode.Step ? 1u : 0u,
        };
        times.CopyTo(_times!, time);
        values.CopyTo(into, value);
        time += times.Length;
        value += values.Length;
        return channel;
    }

    void Publish()
    {
        fixed (khaoz_animation_track* rows = _rows)
        fixed (float* times = _times)
        fixed (Vector3* vectors = _vectors)
        fixed (Quaternion* quaternions = _quaternions)
        {
            var desc = new khaoz_animation_clip_desc
            {
                size = (uint)sizeof(khaoz_animation_clip_desc),
                version = KhaozNative.KHAOZ_ANIMATION_DESCRIPTOR_VERSION,
                tracks = rows,
                times = times,
                vectors = (float*)vectors,
                quaternions = (float*)quaternions,
                track_count = (uint)_rows.Length,
                track_stride = (uint)sizeof(khaoz_animation_track),
                time_count = (uint)_times!.Length,
                vector_count = (uint)_vectors!.Length,
                quaternion_count = (uint)_quaternions!.Length,
            };
            khaoz_animation_refusal refusal;
            int status;
            if (_token.IsInvalid)
            {
                ulong token;
                status = KhaozNative.khaoz_animation_clip_create(&desc, &token, &refusal);
                if (status == (int)khaoz_status_code.KHAOZ_OK) _token.Own(token);
            }
            else
            {
                status = KhaozNative.khaoz_animation_clip_replace(_token.Value, &desc, &refusal);
            }

            AnimationCall.ThrowIfFailed(status, refusal);
        }

        GC.KeepAlive(this);
        Stamp = NativeAnimationToken.NextStamp();
    }

    // A loaded channel is compared by its references and length alone, every other channel key by key.
    bool Matches(AnimationClip clip)
    {
        IReadOnlyList<JointTrack> tracks = clip.Tracks;
        if (tracks.Count != _tracks!.Length) return false;
        for (int k = 0; k < _tracks.Length; k++)
        {
            JointTrack track = tracks[k];
            if (!ReferenceEquals(track, _tracks[k])
                || !ReferenceEquals(track.Translation, _channels[3 * k])
                || !ReferenceEquals(track.Rotation, _channels[3 * k + 1])
                || !ReferenceEquals(track.Scale, _channels[3 * k + 2]))
                return false;

            // A channel's arrays are get-only, so the references above already decide a track the loader made.
            if (_loadedOnly[k] && !VerifyLoadedTracks) continue;

            ref readonly khaoz_animation_track row = ref _rows[k];
            if (track.Translation is { } t
                && !Unchanged(clip, k, "translation", t.Loaded, t.Times, t.Values, _vectors, row.translation)) return false;
            if (track.Rotation is { } r
                && !Unchanged(clip, k, "rotation", r.Loaded, r.Times, r.Values, _quaternions, row.rotation)) return false;
            if (track.Scale is { } s
                && !Unchanged(clip, k, "scale", s.Loaded, s.Times, s.Values, _vectors, row.scale)) return false;
        }
        return true;
    }

    bool Unchanged<T>(AnimationClip clip, int track, string name, bool loaded, float[] times, T[] values, T[]? kept,
        in khaoz_animation_channel channel) where T : unmanaged
    {
        if (loaded && (!VerifyLoadedTracks || kept is null)) return true;
        bool same = Same(times.AsSpan(), _times.AsSpan((int)channel.first_time, (int)channel.count))
            && Same(values.AsSpan(), kept.AsSpan((int)channel.first_value, (int)channel.count));
        if (!same && loaded) throw new LoadedTrackChangedException(clip.Name, track, name);
        return same;
    }

    // By bits, so a write that only flips a sign of zero or a NaN payload is still a change.
    static bool Same<T>(ReadOnlySpan<T> left, ReadOnlySpan<T> right) where T : unmanaged =>
        MemoryMarshal.AsBytes(left).SequenceEqual(MemoryMarshal.AsBytes(right));
}

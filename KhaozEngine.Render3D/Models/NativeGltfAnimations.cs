using System;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.khaoz_animation_channel_bits;

namespace KhaozEngine.Render3D;

internal static unsafe class NativeGltfAnimations
{
    internal static AnimationClip[] Read(NativeGltfDocument document)
    {
        var counts = document.Build(khaoz_gltf_kind.KHAOZ_GLTF_CLIPS, default);
        var clips = new khaoz_gltf_clip[counts.clips];
        var tracks = new khaoz_animation_track[counts.tracks];
        using var times = new PackedKeys<float>(counts.times);
        using var vectors = new PackedKeys<Vector3>(counts.vectors);
        using var quaternions = new PackedKeys<Quaternion>(counts.quaternions);
        var text = new byte[counts.text_bytes];
        fixed (khaoz_gltf_clip* clip = clips)
        fixed (khaoz_animation_track* track = tracks)
        fixed (byte* bytes = text)
            document.Read(new()
            {
                capacity = counts, clips = clip, tracks = track, text_bytes = bytes, times = times.Data,
                vectors = (khaoz_gltf_vec3*)vectors.Data, quaternions = (khaoz_gltf_vec4*)quaternions.Data,
            });

        document.Dispose();
        var result = new AnimationClip[clips.Length];
        for (int i = 0; i < clips.Length; i++)
        {
            var clip = clips[i];
            var joints = new JointTrack[clip.tracks.count];
            for (int j = 0; j < joints.Length; j++)
            {
                var track = tracks[clip.tracks.first + j];
                var joint = new JointTrack(track.node);
                var channels = (khaoz_animation_channel_bits)track.channels;
                if ((channels & KHAOZ_ANIMATION_CHANNEL_TRANSLATION) != 0)
                    joint.Translation = VectorTrack(track.translation, clip, times, vectors);
                if ((channels & KHAOZ_ANIMATION_CHANNEL_ROTATION) != 0)
                {
                    var rotation = track.rotation;
                    joint.Rotation = new(times.Channel(clip.times, rotation.first_time, rotation.count),
                        quaternions.Channel(clip.quaternions, rotation.first_value, rotation.count),
                        Interpolation(rotation)) { Loaded = true };
                }
                if ((channels & KHAOZ_ANIMATION_CHANNEL_SCALE) != 0)
                    joint.Scale = VectorTrack(track.scale, clip, times, vectors);
                joints[j] = joint;
            }
            result[i] = new(NativeGltfDocument.DecodeText(text, clip.name), clip.duration, new LoadedJointTracks(joints));
        }
        return result;
    }

    static Vector3Track VectorTrack(khaoz_animation_channel channel, khaoz_gltf_clip clip, PackedKeys<float> times,
        PackedKeys<Vector3> values) =>
        new(times.Channel(clip.times, channel.first_time, channel.count),
            values.Channel(clip.vectors, channel.first_value, channel.count), Interpolation(channel)) { Loaded = true };

    static InterpolationMode Interpolation(khaoz_animation_channel channel) =>
        channel.step == 0 ? InterpolationMode.Linear : InterpolationMode.Step;

    readonly struct PackedKeys<T>(uint count) : IDisposable where T : unmanaged
    {
        internal readonly T* Data = count == 0 ? null : (T*)NativeMemory.Alloc(count, (nuint)sizeof(T));

        internal T[] Channel(khaoz_gltf_range clip, uint start, uint length) =>
            new ReadOnlySpan<T>(Data + clip.first + start, (int)length).ToArray();

        public void Dispose() => NativeMemory.Free(Data);
    }
}

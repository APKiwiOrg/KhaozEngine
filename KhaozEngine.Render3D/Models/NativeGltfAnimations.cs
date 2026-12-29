using System;
using System.Numerics;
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
        var times = new float[counts.times];
        var vectors = new Vector3[counts.vectors];
        var quaternions = new Quaternion[counts.quaternions];
        var text = new byte[counts.text_bytes];
        fixed (khaoz_gltf_clip* clip = clips)
        fixed (khaoz_animation_track* track = tracks)
        fixed (float* time = times)
        fixed (Vector3* vector = vectors)
        fixed (Quaternion* quaternion = quaternions)
        fixed (byte* bytes = text)
            document.Read(new()
            {
                capacity = counts, clips = clip, tracks = track, times = time, vectors = (khaoz_gltf_vec3*)vector,
                quaternions = (khaoz_gltf_vec4*)quaternion, text_bytes = bytes,
            });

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
                    joint.Rotation = new(Channel(times, clip.times, rotation.first_time, rotation.count),
                        Channel(quaternions, clip.quaternions, rotation.first_value, rotation.count),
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

    static Vector3Track VectorTrack(khaoz_animation_channel channel, khaoz_gltf_clip clip, float[] times, Vector3[] values) =>
        new(Channel(times, clip.times, channel.first_time, channel.count),
            Channel(values, clip.vectors, channel.first_value, channel.count), Interpolation(channel)) { Loaded = true };

    static T[] Channel<T>(T[] values, khaoz_gltf_range clip, uint start, uint count) =>
        values.AsSpan((int)(clip.first + start), (int)count).ToArray();

    static InterpolationMode Interpolation(khaoz_animation_channel channel) =>
        channel.step == 0 ? InterpolationMode.Linear : InterpolationMode.Step;
}

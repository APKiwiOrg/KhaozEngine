using System;
using System.Numerics;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Render3D;

internal sealed unsafe class NativeGltfRig(khaoz_gltf_counts counts)
{
    internal Matrix4x4[] InverseBinds { get; } = new Matrix4x4[counts.inverse_binds];
    internal Matrix4x4[] RestWorlds { get; } = new Matrix4x4[counts.rest_worlds];
    internal Skeleton? Skeleton { get; private set; }

    internal void Read(NativeGltfDocument document, khaoz_gltf_buffers buffers)
    {
        if (counts.rigs == 0)
        {
            document.Read(buffers);
            return;
        }

        var parents = new int[counts.parents];
        var poses = new JointPose[counts.rest_poses];
        var logical = new int[counts.logical_nodes];
        var jointToNode = new int[counts.joint_to_node];
        var names = new khaoz_gltf_range[counts.node_names];
        var text = new byte[counts.text_bytes];
        khaoz_gltf_rig rig;
        fixed (int* parent = parents, node = logical, joint = jointToNode)
        fixed (JointPose* pose = poses)
        fixed (khaoz_gltf_range* name = names)
        fixed (Matrix4x4* binds = InverseBinds, worlds = RestWorlds)
        fixed (byte* bytes = text)
        {
            buffers.rigs = &rig;
            buffers.parents = parent;
            buffers.rest_poses = (khaoz_animation_pose*)pose;
            buffers.logical_nodes = (uint*)node;
            buffers.joint_to_node = (uint*)joint;
            buffers.node_names = name;
            buffers.inverse_binds = (khaoz_gltf_matrix*)binds;
            buffers.rest_worlds = (khaoz_gltf_matrix*)worlds;
            buffers.text_bytes = bytes;
            document.Read(buffers);
        }
        var strings = new string[names.Length];
        for (int i = 0; i < names.Length; i++) strings[i] = NativeGltfDocument.DecodeText(text, names[i]);
        Skeleton = new(parents, poses, logical, jointToNode, strings);
    }
}

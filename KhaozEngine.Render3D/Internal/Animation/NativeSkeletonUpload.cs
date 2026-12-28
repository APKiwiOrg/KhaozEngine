using System;
using System.Runtime.InteropServices;
using System.Threading;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Render3D.Internal.Animation;

/// <summary>A skeleton's native copy. Its arrays are public, so every use compares them in full.</summary>
internal sealed unsafe class NativeSkeletonUpload
{
    readonly NativeAnimationToken _token = new();
    int[]? _parents;
    JointPose[]? _rest;
    int[]? _joints;
    khaoz_animation_node[]? _nodes;

    internal ulong Token => _token.Value;
    internal long Stamp { get; private set; }

    /// <summary>False for a skeleton the C# compose refuses, which keeps it and still samples natively.</summary>
    internal bool Composable { get; private set; }

    internal static NativeSkeletonUpload Of(Skeleton skeleton)
    {
        NativeSkeletonUpload upload = skeleton.NativeUpload
            ?? Interlocked.CompareExchange(ref skeleton.NativeUpload, new NativeSkeletonUpload(), null)
            ?? skeleton.NativeUpload!;
        lock (upload) upload.Sync(skeleton);
        return upload;
    }

    void Sync(Skeleton skeleton)
    {
        if (_parents is not null
            && skeleton.ParentIndices.AsSpan().SequenceEqual(_parents)
            && skeleton.JointToNode.AsSpan().SequenceEqual(_joints)
            && MemoryMarshal.AsBytes(skeleton.RestLocal.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(_rest.AsSpan())))
            return;

        int count = skeleton.NodeCount;
        _parents ??= new int[count];
        _rest ??= new JointPose[count];
        _joints ??= new int[skeleton.BoneCount];
        _nodes ??= new khaoz_animation_node[count];
        skeleton.ParentIndices.CopyTo(_parents, 0);
        skeleton.RestLocal.CopyTo(_rest, 0);
        skeleton.JointToNode.CopyTo(_joints, 0);

        bool composable = true;
        for (int i = 0; i < count; i++) composable &= _parents[i] < i;
        foreach (int node in _joints) composable &= (uint)node < (uint)count;
        for (int i = 0; i < count; i++)
        {
            _nodes[i].parent = composable ? _parents[i] : -1;
            _nodes[i].rest = MemoryMarshal.Cast<JointPose, khaoz_animation_pose>(_rest.AsSpan(i, 1))[0];
        }

        fixed (khaoz_animation_node* nodes = _nodes)
        fixed (int* joints = _joints)
        {
            var desc = new khaoz_animation_skeleton_desc
            {
                size = (uint)sizeof(khaoz_animation_skeleton_desc),
                version = KhaozNative.KHAOZ_ANIMATION_DESCRIPTOR_VERSION,
                nodes = nodes,
                joints = joints,
                node_count = (uint)count,
                node_stride = (uint)sizeof(khaoz_animation_node),
                joint_count = composable ? (uint)_joints.Length : 0,
            };
            khaoz_animation_refusal refusal;
            int status;
            if (_token.IsInvalid)
            {
                ulong token;
                status = KhaozNative.khaoz_animation_skeleton_create(&desc, &token, &refusal);
                if (status == (int)khaoz_status_code.KHAOZ_OK) _token.Own(token);
            }
            else
            {
                status = KhaozNative.khaoz_animation_skeleton_replace(_token.Value, &desc, &refusal);
            }

            if (status != (int)khaoz_status_code.KHAOZ_OK) _parents = null;
            AnimationCall.ThrowIfFailed(status, refusal);
        }

        GC.KeepAlive(this);
        Composable = composable;
        Stamp = NativeAnimationToken.NextStamp();
    }
}

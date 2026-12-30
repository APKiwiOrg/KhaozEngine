using System;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed unsafe class GltfAbiLayoutTests
{
    [Fact]
    public void Mesh_records_have_the_native_size_and_lane_order()
    {
        Vector3 position = new(1, 2, 3);
        Vector3 normal = new(4, 5, 6);
        Vector4 color = new(7, 8, 9, 10);
        Vector2 uv = new(11, 12);
        Vector4 tangent = new(13, 14, 15, 16);
        Vector4 joints = new(17, 18, 19, 20);
        Vector4 weights = new(21, 22, 23, 24);

        khaoz_gltf_vertex rigid = default;
        Write(rigid.position, 1);
        Write(rigid.normal, 4);
        Write(rigid.color, 7);
        Write(rigid.uv, 11);
        Write(rigid.tangent, 13);
        SameLayout(new ModelVertex(position, normal, color, uv, tangent), rigid);

        khaoz_gltf_skinned_vertex skin = default;
        Write(skin.position, 1);
        Write(skin.normal, 4);
        Write(skin.color, 7);
        Write(skin.uv, 11);
        Write(skin.joints, 17);
        Write(skin.weights, 21);
        Write(skin.tangent, 13);
        SameLayout(new SkinnedVertex
        {
            Position = position, Normal = normal, Color = color, Uv = uv, Tangent = tangent,
            BoneIndices = joints, BoneWeights = weights,
        }, skin);

        khaoz_gltf_coverage_influence influence = default;
        Write(influence.joints.values, 17);
        Write(influence.weights.values, 21);
        SameLayout(new CoverageSkinInfluence(joints, weights), influence);
    }

    [Fact]
    public void Animation_records_have_the_native_size_and_lane_order()
    {
        khaoz_animation_pose pose = default;
        Write(pose.translation, 1);
        Write(pose.rotation, 4);
        Write(pose.scale, 8);
        SameLayout(new JointPose
        {
            Translation = new(1, 2, 3), Rotation = new(4, 5, 6, 7), Scale = new(8, 9, 10),
        }, pose);

        khaoz_gltf_matrix matrix = default;
        Write(matrix.values, 1);
        SameLayout(new Matrix4x4(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16), matrix);

        khaoz_gltf_vec3 vector = default;
        Write(vector.values, 1);
        SameLayout(new Vector3(1, 2, 3), vector);
        khaoz_gltf_vec4 quaternion = default;
        Write(quaternion.values, 4);
        SameLayout(new Quaternion(4, 5, 6, 7), quaternion);
    }

    static void Write(Span<float> lanes, int first)
    {
        for (int i = 0; i < lanes.Length; i++) lanes[i] = first + i;
    }

    static void SameLayout<TManaged, TNative>(TManaged managed, TNative native)
        where TManaged : unmanaged where TNative : unmanaged
    {
        Assert.Equal(sizeof(TNative), sizeof(TManaged));
        Assert.Equal(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref native, 1)).ToArray(),
            MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref managed, 1)).ToArray());
    }
}

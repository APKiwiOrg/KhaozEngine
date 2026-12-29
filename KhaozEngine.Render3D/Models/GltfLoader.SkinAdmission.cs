using System.Numerics;

namespace KhaozEngine.Render3D;

public static partial class GltfLoader
{
    internal static void ValidateSkinJointIndicesForTests(Vector4 boneIndices, int jointCount,
        string identity, int vertexIndex, int partIndex)
    {
        if (!SkinningMath.AreBoneIndicesValid(boneIndices, jointCount))
            throw NativeGltfRefusals.SkinJointIndex(identity, jointCount, boneIndices, vertexIndex, partIndex);
    }
}

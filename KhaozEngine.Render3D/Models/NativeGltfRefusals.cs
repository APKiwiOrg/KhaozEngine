using System;
using System.IO;
using System.Numerics;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.khaoz_gltf_reason;
using static KhaozEngine.Native.Interop.khaoz_status_code;

namespace KhaozEngine.Render3D;

internal static class NativeGltfRefusals
{
    internal static void Check(int status, in khaoz_gltf_refusal refusal, string identity, string? entryId = null,
        khaoz_gltf_kind kind = default, string? refusedPath = null)
    {
        if (status == (int)KHAOZ_OK) return;
        if (status == (int)KHAOZ_ERROR_OUT_OF_MEMORY) throw new OutOfMemoryException();

        var reason = (khaoz_gltf_reason)refusal.reason;
        string message = $"glTF asset '{identity}' was refused with {reason} at table {refusal.table}, index {refusal.index}.";
        if (status != (int)KHAOZ_ERROR_INVALID_ARGUMENT || reason is KHAOZ_GLTF_REASON_NONE or >= KHAOZ_GLTF_REASON_ARGUMENT)
            throw new InvalidOperationException($"Native glTF operation returned {(khaoz_status_code)status}. {message}");

        switch (reason)
        {
            case KHAOZ_GLTF_REASON_FILE_TOO_LARGE:
            case KHAOZ_GLTF_REASON_JSON_TOO_LARGE:
            case KHAOZ_GLTF_REASON_BUFFERS_TOO_LARGE:
            case KHAOZ_GLTF_REASON_JSON_TOO_DEEP:
            case KHAOZ_GLTF_REASON_TABLE_TOO_LONG:
            case KHAOZ_GLTF_REASON_TOO_MANY_PRIMITIVES:
            case KHAOZ_GLTF_REASON_TOO_MANY_ATTRIBUTES:
            case KHAOZ_GLTF_REASON_NODE_TOO_DEEP:
            case KHAOZ_GLTF_REASON_ACCESSOR_TOO_LONG:
            case KHAOZ_GLTF_REASON_DECODED_BYTES_OVER_BUDGET:
            case KHAOZ_GLTF_REASON_VISITS_OVER_BUDGET:
            case KHAOZ_GLTF_REASON_STRING_TOO_LONG:
            case KHAOZ_GLTF_REASON_EXTERNAL_FILES_TOO_LARGE:
            case KHAOZ_GLTF_REASON_CORNERS_OVER_BUDGET:
            case KHAOZ_GLTF_REASON_WELD_PROBES_OVER_BUDGET:
            case KHAOZ_GLTF_REASON_VERTICES_OVER_BUDGET:
            case KHAOZ_GLTF_REASON_KEYS_OVER_BUDGET:
                throw Limit(identity, refusal.found, refusal.bound);

            case KHAOZ_GLTF_REASON_ACCESSOR_VALUE_OUTSIDE_BOUNDS:
            case KHAOZ_GLTF_REASON_ACCESSOR_VALUE_NOT_FINITE:
            case KHAOZ_GLTF_REASON_ACCESSOR_BOUNDS_SIZE:
            case KHAOZ_GLTF_REASON_SPARSE_EMPTY:
            case KHAOZ_GLTF_REASON_POSITION_NOT_FINITE:
            case KHAOZ_GLTF_REASON_NORMAL_NOT_UNIT:
            case KHAOZ_GLTF_REASON_TANGENT_SIGN:
            case KHAOZ_GLTF_REASON_TANGENT_NOT_UNIT:
            case KHAOZ_GLTF_REASON_WEIGHT_SET_MISSING:
            case KHAOZ_GLTF_REASON_WEIGHT_SETS_DIFFER:
            case KHAOZ_GLTF_REASON_WEIGHT_SUM:
            case KHAOZ_GLTF_REASON_JOINT_INVALID:
            case KHAOZ_GLTF_REASON_JOINT_OUT_OF_RANGE:
            case KHAOZ_GLTF_REASON_INDEX_PAST_VERTICES_UNDRAWN:
            case KHAOZ_GLTF_REASON_INDEX_RESTART_VALUE:
            case KHAOZ_GLTF_REASON_NODE_MATRIX_NOT_AFFINE:
            case KHAOZ_GLTF_REASON_NODE_MATRIX_NOT_INVERTIBLE:
            case KHAOZ_GLTF_REASON_NODE_MATRIX_NOT_DECOMPOSABLE:
            case KHAOZ_GLTF_REASON_NODE_ROTATION_NOT_UNIT:
            case KHAOZ_GLTF_REASON_INVERSE_BIND_MATRIX:
                throw new GltfImportStateException(GltfImportRefusal.ValidationFailed, message, new InvalidDataException(message))
                { Identity = identity };

            case KHAOZ_GLTF_REASON_INDEX_PAST_VERTICES:
                throw new MeshIndexStateException(MeshIndexRefusal.SourceIndexOutsideVertexCount, message)
                { Identity = identity, EntryId = entryId, Index = unchecked((int)refusal.found), VertexCount = (int)refusal.bound };

            case KHAOZ_GLTF_REASON_ARITHMETIC_OVERFLOW when kind == khaoz_gltf_kind.KHAOZ_GLTF_PART_INDICES:
                throw new MeshIndexStateException(MeshIndexRefusal.RebasedIndexOverflow, message)
                { Identity = identity, EntryId = entryId };

            case KHAOZ_GLTF_REASON_ARITHMETIC_OVERFLOW when refusal.table == (uint)khaoz_gltf_table.KHAOZ_GLTF_TABLE_NODES:
                throw new GltfImportDataException(GltfImportRefusal.MalformedModel,
                    $"glTF asset '{identity}' produced a transformed vertex value that is not finite.",
                    new InvalidDataException(message)) { Identity = identity };

            case KHAOZ_GLTF_REASON_NO_TRIANGLES:
                throw new GltfImportStateException(GltfImportRefusal.NoTriangles, $"glTF asset '{identity}' has no triangles.")
                { Identity = identity };

            case KHAOZ_GLTF_REASON_NO_SKINNED_MESH:
                throw new GltfImportStateException(GltfImportRefusal.NoSkinnedMesh, message) { Identity = identity };

            case KHAOZ_GLTF_REASON_SKIN_JOINT_LIMIT:
                throw new GltfImportStateException(GltfImportRefusal.SkinJointLimitExceeded, message)
                { Identity = identity, JointCount = (int)refusal.found, MaximumJointCount = (int)refusal.bound };

            case KHAOZ_GLTF_REASON_SKIN_JOINT_INDEX:
                var joints = refusal.joints;
                throw SkinJointIndex(identity, (int)refusal.bound, new(joints[0], joints[1], joints[2], joints[3]),
                    (int)refusal.vertex, (int)refusal.part);

            case KHAOZ_GLTF_REASON_INCOMPATIBLE_SKIN:
                throw new HostCoverageDataException(HostCoverageRefusal.IncompatibleSkin, message)
                { Identity = identity, Mesh = (int)refusal.index };

            default:
                throw Malformed(identity, new InvalidDataException(message), refusedPath);
        }
    }

    internal static GltfImportDataException Malformed(string identity, Exception diagnostic, string? refusedPath = null) =>
        new(GltfImportRefusal.MalformedModel, refusedPath is null ? $"glTF asset '{identity}' is malformed."
            : $"glTF asset '{identity}' names a refused external path {refusedPath}.", diagnostic) { Identity = identity };

    internal static GltfImportStateException Limit(string identity, ulong found, ulong bound) =>
        new(GltfImportRefusal.LimitExceeded, $"glTF asset '{identity}' exceeds its reader limit of {bound} with {found}.")
        { Identity = identity, Found = found, Bound = bound };

    internal static GltfImportStateException SkinJointIndex(string identity, int jointCount, Vector4 joints,
        int vertex, int part) =>
        new(GltfImportRefusal.SkinJointIndexOutsideRange,
            $"glTF asset '{identity}' references a joint outside the imported skin.")
        { Identity = identity, JointCount = jointCount, BoneIndices = joints, VertexIndex = vertex, PartIndex = part };
}

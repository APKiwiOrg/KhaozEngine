using System.Runtime.InteropServices;

namespace KhaozEngine.Native.Interop;

internal enum khaoz_shape_kind
{
    KHAOZ_SHAPE_BOX = 1,
    KHAOZ_SHAPE_SPHERE = 2,
    KHAOZ_SHAPE_CAPSULE = 3,
    KHAOZ_SHAPE_CYLINDER = 4,
    KHAOZ_SHAPE_HULL = 5,
    KHAOZ_SHAPE_MESH = 6,
}

internal enum khaoz_shape_refusal_reason
{
    KHAOZ_SHAPE_REFUSAL_NONE = 0,
    KHAOZ_SHAPE_REFUSAL_UNSUPPORTED_SHAPE = 1,
    KHAOZ_SHAPE_REFUSAL_INVALID_MESH_INPUT = 2,
    KHAOZ_SHAPE_REFUSAL_COOKING_TRIANGLE_LOSS = 3,
    KHAOZ_SHAPE_REFUSAL_GEOMETRY_AUDIT_FAILED = 4,
    KHAOZ_SHAPE_REFUSAL_HULL_PARTITION_UNAVAILABLE = 5,
}

internal enum khaoz_mobility
{
    KHAOZ_MOBILITY_STATIC = 1,
    KHAOZ_MOBILITY_KINEMATIC = 2,
    KHAOZ_MOBILITY_DYNAMIC = 4,
}

internal enum khaoz_geometry_kind
{
    KHAOZ_GEOMETRY_LEAF = 1,
    KHAOZ_GEOMETRY_FACE = 2,
    KHAOZ_GEOMETRY_VERTEX = 3,
    KHAOZ_GEOMETRY_TRIANGLE = 4,
    KHAOZ_GEOMETRY_MANIFEST = 5,
}

internal enum khaoz_leaf_record_kind
{
    KHAOZ_RECORD_LEAF_BOUNDS = 3,
    KHAOZ_RECORD_LIVE_LEAF_BOUNDS = 4,
    KHAOZ_RECORD_LEAF_EVIDENCE = 5,
    KHAOZ_RECORD_LIVE_LEAF_EVIDENCE = 6,
    KHAOZ_RECORD_REBASE_LEAF_EVIDENCE = 7,
}

internal enum khaoz_query_kind
{
    KHAOZ_QUERY_RAY = 1,
    KHAOZ_QUERY_CAPSULE_SWEEP = 2,
    KHAOZ_QUERY_CAPSULE_PENETRATION = 3,
}

internal enum khaoz_query_flags
{
    KHAOZ_QUERY_CULL_BACK_FACES = 1,
}

internal enum khaoz_hit_field
{
    KHAOZ_HIT_IDENTITY = 1,
    KHAOZ_HIT_DISTANCE = 2,
    KHAOZ_HIT_NORMAL = 4,
    KHAOZ_HIT_WITNESS = 8,
    KHAOZ_HIT_FEATURE = 16,
}

internal partial struct khaoz_shape_leaf_desc
{
    [NativeTypeName("uint32_t")]
    public uint kind;

    [NativeTypeName("uint32_t")]
    public uint first_vertex;

    [NativeTypeName("uint32_t")]
    public uint vertex_count;

    [NativeTypeName("uint32_t")]
    public uint first_index;

    [NativeTypeName("uint32_t")]
    public uint index_count;

    public khaoz_pose pose;

    public khaoz_vec3 parameters;
}

internal unsafe partial struct khaoz_shape_desc
{
    [NativeTypeName("const khaoz_shape_leaf_desc *")]
    public khaoz_shape_leaf_desc* leaves;

    [NativeTypeName("const khaoz_vec3 *")]
    public khaoz_vec3* vertices;

    [NativeTypeName("const uint32_t *")]
    public uint* indices;

    [NativeTypeName("uint32_t")]
    public uint leaf_count;

    [NativeTypeName("uint32_t")]
    public uint vertex_count;

    [NativeTypeName("uint32_t")]
    public uint index_count;
}

internal partial struct khaoz_body_install
{
    [NativeTypeName("uint64_t")]
    public ulong logical_id;

    public khaoz_pose pose;

    [NativeTypeName("uint32_t")]
    public uint mobility;

    [NativeTypeName("uint32_t")]
    public uint layer_mask;

    public float friction;

    public float restitution;

    public float mass;
}

internal partial struct khaoz_installed_shape
{
    [NativeTypeName("khaoz_token")]
    public ulong body;

    [NativeTypeName("khaoz_token")]
    public ulong shape;

    [NativeTypeName("uint64_t")]
    public ulong generation;
}

internal partial struct khaoz_geometry_leaf
{
    [NativeTypeName("uint32_t")]
    public uint leaf_id;

    [NativeTypeName("uint32_t")]
    public uint kind;

    public khaoz_pose pose;

    public khaoz_vec3 parameters;

    public float convex_radius;

    public float max_vertex_error;
}

internal partial struct khaoz_geometry_face
{
    [NativeTypeName("uint32_t")]
    public uint leaf_id;

    [NativeTypeName("uint32_t")]
    public uint feature_id;

    [NativeTypeName("uint32_t")]
    public uint first_vertex;

    [NativeTypeName("uint32_t")]
    public uint vertex_count;

    public khaoz_vec3 normal;
}

internal partial struct khaoz_geometry_vertex
{
    [NativeTypeName("uint32_t")]
    public uint feature_id;

    public khaoz_vec3 position;
}

internal partial struct khaoz_geometry_triangle
{
    [NativeTypeName("uint32_t")]
    public uint leaf_id;

    [NativeTypeName("uint32_t")]
    public uint feature_id;

    public khaoz_vec3 a;

    public khaoz_vec3 b;

    public khaoz_vec3 c;
}

internal partial struct khaoz_geometry_manifest
{
    [NativeTypeName("uint32_t")]
    public uint leaf_id;

    [NativeTypeName("uint32_t")]
    public uint kind;

    [NativeTypeName("uint32_t")]
    public uint feature_count;

    [NativeTypeName("uint32_t")]
    public uint vertex_entries;
}

internal partial struct khaoz_leaf_bounds
{
    [NativeTypeName("uint64_t")]
    public ulong logical_id;

    [NativeTypeName("khaoz_token")]
    public ulong shape;

    [NativeTypeName("uint64_t")]
    public ulong generation;

    [NativeTypeName("uint32_t")]
    public uint leaf_id;

    [NativeTypeName("uint32_t")]
    public uint mobility;

    public khaoz_pose pose;

    public khaoz_vec3 minimum;

    public khaoz_vec3 maximum;

    [NativeTypeName("uint32_t")]
    public uint layer_mask;
}

internal partial struct khaoz_leaf_evidence
{
    public khaoz_leaf_bounds bounds;

    public float authored_drift;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal unsafe partial struct khaoz_rebase_evidence
{
    public khaoz_vec3 origin;

    public khaoz_leaf_evidence* rows;
}

internal unsafe partial struct khaoz_selection
{
    [NativeTypeName("const uint64_t *")]
    public ulong* excluded_ids;

    [NativeTypeName("uint64_t")]
    public ulong expected_generation;

    [NativeTypeName("uint32_t")]
    public uint excluded_count;

    [NativeTypeName("uint32_t")]
    public uint mobility_mask;

    [NativeTypeName("uint32_t")]
    public uint layer_mask;
}

internal partial struct khaoz_query
{
    [NativeTypeName("uint32_t")]
    public uint kind;

    [NativeTypeName("uint32_t")]
    public uint flags;

    public khaoz_pose pose;

    public khaoz_vec3 direction;

    public float max_distance;

    public float radius;

    public float length;
}

internal partial struct khaoz_query_result
{
    [NativeTypeName("uint64_t")]
    public ulong logical_id;

    [NativeTypeName("uint64_t")]
    public ulong generation;

    [NativeTypeName("uint32_t")]
    public uint fields;

    [NativeTypeName("uint32_t")]
    public uint mobility;

    [NativeTypeName("uint32_t")]
    public uint leaf_id;

    [NativeTypeName("uint32_t")]
    public uint feature_id;

    public float distance;

    public khaoz_vec3 normal;

    public khaoz_vec3 witness;
}

internal static unsafe partial class KhaozNative
{
    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_physics_install_shape([NativeTypeName("khaoz_token")] ulong world, [NativeTypeName("const khaoz_shape_desc *")] khaoz_shape_desc* shape, [NativeTypeName("const khaoz_body_install *")] khaoz_body_install* body, khaoz_installed_shape* output, khaoz_operation_error* error);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_physics_shape_geometry([NativeTypeName("khaoz_token")] ulong world, [NativeTypeName("khaoz_token")] ulong shape, [NativeTypeName("uint32_t")] uint record_kind, void* dst, [NativeTypeName("uint32_t")] uint cap, khaoz_counts* counts);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_physics_query([NativeTypeName("khaoz_token")] ulong world, [NativeTypeName("const khaoz_selection *")] khaoz_selection* selection, [NativeTypeName("const khaoz_query *")] khaoz_query* requests, [NativeTypeName("uint32_t")] uint count, khaoz_query_result* results, [NativeTypeName("uint32_t")] uint cap, khaoz_counts* counts);
}

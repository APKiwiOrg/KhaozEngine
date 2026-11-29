using System.Runtime.InteropServices;

namespace KhaozEngine.Native.Interop;

internal partial struct khaoz_cloth_node
{
    public khaoz_vec3 rest;

    public khaoz_vec3 fitted;

    public float inverse_mass;

    public float max_distance;

    public float backstop_distance;

    public float backstop_radius;

    [NativeTypeName("uint64_t")]
    public ulong source_id;
}

internal partial struct khaoz_cloth_triangle
{
    [NativeTypeName("uint32_t")]
    public uint a;

    [NativeTypeName("uint32_t")]
    public uint b;

    [NativeTypeName("uint32_t")]
    public uint c;
}

internal partial struct khaoz_cloth_edge
{
    [NativeTypeName("uint32_t")]
    public uint a;

    [NativeTypeName("uint32_t")]
    public uint b;

    public float rest_length;

    public float compliance;
}

internal partial struct khaoz_cloth_bend
{
    [NativeTypeName("uint32_t")]
    public uint a;

    [NativeTypeName("uint32_t")]
    public uint b;

    [NativeTypeName("uint32_t")]
    public uint opposite_a;

    [NativeTypeName("uint32_t")]
    public uint opposite_b;

    public float rest_angle;

    public float compliance;
}

internal unsafe partial struct khaoz_cloth_bind_desc
{
    [NativeTypeName("const khaoz_cloth_node *")]
    public khaoz_cloth_node* nodes;

    [NativeTypeName("const khaoz_cloth_triangle *")]
    public khaoz_cloth_triangle* triangles;

    [NativeTypeName("const khaoz_cloth_edge *")]
    public khaoz_cloth_edge* edges;

    [NativeTypeName("const khaoz_cloth_bend *")]
    public khaoz_cloth_bend* bends;

    [NativeTypeName("uint32_t")]
    public uint node_count;

    [NativeTypeName("uint32_t")]
    public uint triangle_count;

    [NativeTypeName("uint32_t")]
    public uint edge_count;

    [NativeTypeName("uint32_t")]
    public uint bend_count;

    public float half_thickness;

    public float static_friction;

    public float kinetic_friction;

    public float damping;

    [NativeTypeName("uint32_t")]
    public uint solver_iterations;

    [NativeTypeName("uint64_t")]
    public ulong epoch;

    public float normal_air_drag;

    public float density;

    [NativeTypeName("const khaoz_vec3 *")]
    public khaoz_vec3* material_coordinates;

    public khaoz_vec3 stiffness;
}

internal partial struct khaoz_cloth_support
{
    [NativeTypeName("khaoz_token")]
    public ulong body;

    public khaoz_pose opening;

    public khaoz_pose closing;
}

internal unsafe partial struct khaoz_cloth_pose_batch
{
    [NativeTypeName("const khaoz_vec3 *")]
    public khaoz_vec3* opening;

    [NativeTypeName("const khaoz_vec3 *")]
    public khaoz_vec3* closing;

    [NativeTypeName("const khaoz_cloth_support *")]
    public khaoz_cloth_support* supports;

    [NativeTypeName("uint64_t")]
    public ulong epoch;

    [NativeTypeName("uint64_t")]
    public ulong generation;

    [NativeTypeName("uint32_t")]
    public uint node_count;

    [NativeTypeName("uint32_t")]
    public uint support_count;
}

internal enum khaoz_cloth_reset_kind
{
    KHAOZ_CLOTH_REBASE = 1,
    KHAOZ_CLOTH_TELEPORT = 2,
    KHAOZ_CLOTH_RETAIN = 3,
}

internal unsafe partial struct khaoz_cloth_reset_desc
{
    [NativeTypeName("const khaoz_vec3 *")]
    public khaoz_vec3* skin;

    [NativeTypeName("const khaoz_cloth_support *")]
    public khaoz_cloth_support* supports;

    [NativeTypeName("uint64_t")]
    public ulong epoch;

    public khaoz_vec3 translation;

    [NativeTypeName("uint32_t")]
    public uint kind;

    [NativeTypeName("uint32_t")]
    public uint node_count;

    [NativeTypeName("uint32_t")]
    public uint support_count;
}

internal partial struct khaoz_cloth_contact
{
    [NativeTypeName("khaoz_token")]
    public ulong support;

    public khaoz_vec3 normal;

    public khaoz_vec3 before_friction;

    public khaoz_vec3 friction_delta;

    public khaoz_vec3 friction_velocity_delta;

    public float normal_response;
}

internal partial struct khaoz_cloth_vertex
{
    public khaoz_vec3 previous;

    public khaoz_vec3 current;

    [NativeTypeName("uint64_t")]
    public ulong source_id;

    public khaoz_cloth_contact contact;

    public khaoz_vec3 velocity;
}

internal partial struct khaoz_cloth_face_response
{
    public khaoz_vec3 normal;

    public khaoz_vec3 velocity_delta;

    public khaoz_vec3 friction_velocity_delta;

    public float load;
}

internal static unsafe partial class KhaozNative
{
    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_cloth_bind([NativeTypeName("khaoz_token")] ulong world, [NativeTypeName("const khaoz_cloth_bind_desc *")] khaoz_cloth_bind_desc* desc, [NativeTypeName("khaoz_token *")] ulong* cloth);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_cloth_pose([NativeTypeName("khaoz_token")] ulong world, [NativeTypeName("khaoz_token")] ulong cloth, [NativeTypeName("const khaoz_cloth_pose_batch *")] khaoz_cloth_pose_batch* pose);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_cloth_read([NativeTypeName("khaoz_token")] ulong world, [NativeTypeName("khaoz_token")] ulong cloth, [NativeTypeName("uint64_t")] ulong generation, khaoz_cloth_vertex* dst, [NativeTypeName("uint32_t")] uint cap, khaoz_counts* counts);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_cloth_correct([NativeTypeName("khaoz_token")] ulong world, [NativeTypeName("khaoz_token")] ulong cloth, [NativeTypeName("uint64_t")] ulong generation, [NativeTypeName("const khaoz_vec3 *")] khaoz_vec3* positions, [NativeTypeName("uint32_t")] uint count);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_cloth_correct_contacts([NativeTypeName("khaoz_token")] ulong world, [NativeTypeName("khaoz_token")] ulong cloth, [NativeTypeName("uint64_t")] ulong generation, [NativeTypeName("const khaoz_vec3 *")] khaoz_vec3* positions, [NativeTypeName("const khaoz_cloth_face_response *")] khaoz_cloth_face_response* response, [NativeTypeName("uint32_t")] uint count);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_cloth_reject_tick([NativeTypeName("khaoz_token")] ulong world, [NativeTypeName("khaoz_token")] ulong cloth, [NativeTypeName("uint64_t")] ulong generation);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_cloth_remove_support([NativeTypeName("khaoz_token")] ulong world, [NativeTypeName("khaoz_token")] ulong support);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_cloth_reset([NativeTypeName("khaoz_token")] ulong world, [NativeTypeName("khaoz_token")] ulong cloth, [NativeTypeName("const khaoz_cloth_reset_desc *")] khaoz_cloth_reset_desc* desc);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_cloth_release([NativeTypeName("khaoz_token")] ulong world, [NativeTypeName("khaoz_token")] ulong cloth);
}

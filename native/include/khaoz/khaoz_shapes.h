#ifndef KHAOZ_SHAPES_H
#define KHAOZ_SHAPES_H

#include "khaoz_world.h"

#ifdef __cplusplus
extern "C" {
#endif

enum khaoz_shape_kind {
    KHAOZ_SHAPE_BOX = 1,
    KHAOZ_SHAPE_SPHERE = 2,
    KHAOZ_SHAPE_CAPSULE = 3,
    KHAOZ_SHAPE_CYLINDER = 4,
    KHAOZ_SHAPE_HULL = 5,
    KHAOZ_SHAPE_MESH = 6
};

enum khaoz_shape_refusal_reason {
    KHAOZ_SHAPE_REFUSAL_NONE = 0,
    KHAOZ_SHAPE_REFUSAL_UNSUPPORTED_SHAPE = 1,
    KHAOZ_SHAPE_REFUSAL_INVALID_MESH_INPUT = 2,
    KHAOZ_SHAPE_REFUSAL_COOKING_TRIANGLE_LOSS = 3,
    KHAOZ_SHAPE_REFUSAL_GEOMETRY_AUDIT_FAILED = 4,
    KHAOZ_SHAPE_REFUSAL_HULL_PARTITION_UNAVAILABLE = 5
};

enum khaoz_mobility { KHAOZ_MOBILITY_STATIC = 1, KHAOZ_MOBILITY_KINEMATIC = 2, KHAOZ_MOBILITY_DYNAMIC = 4 };

enum khaoz_geometry_kind {
    KHAOZ_GEOMETRY_LEAF = 1,
    KHAOZ_GEOMETRY_FACE = 2,
    KHAOZ_GEOMETRY_VERTEX = 3,
    KHAOZ_GEOMETRY_TRIANGLE = 4,
    KHAOZ_GEOMETRY_MANIFEST = 5
};

enum khaoz_leaf_record_kind {
    KHAOZ_RECORD_LEAF_BOUNDS = 3,
    KHAOZ_RECORD_LIVE_LEAF_BOUNDS = 4,
    KHAOZ_RECORD_LEAF_EVIDENCE = 5,
    KHAOZ_RECORD_LIVE_LEAF_EVIDENCE = 6,
    KHAOZ_RECORD_REBASE_LEAF_EVIDENCE = 7
};
enum khaoz_query_kind { KHAOZ_QUERY_RAY = 1, KHAOZ_QUERY_CAPSULE_SWEEP = 2, KHAOZ_QUERY_CAPSULE_PENETRATION = 3 };
enum khaoz_query_flags { KHAOZ_QUERY_CULL_BACK_FACES = 1 };
enum khaoz_hit_field {
    KHAOZ_HIT_IDENTITY = 1,
    KHAOZ_HIT_DISTANCE = 2,
    KHAOZ_HIT_NORMAL = 4,
    KHAOZ_HIT_WITNESS = 8,
    KHAOZ_HIT_FEATURE = 16
};

/* Parameters are box half extents or radius (x) and segment or cylinder length (y). */
typedef struct khaoz_shape_leaf_desc {
    uint32_t kind;
    uint32_t first_vertex;
    uint32_t vertex_count;
    uint32_t first_index;
    uint32_t index_count;
    khaoz_pose pose;
    khaoz_vec3 parameters;
} khaoz_shape_leaf_desc;

/* Mesh indices are local to the leaf vertex range. Triangle order supplies the zero-based authored feature ID. */
typedef struct khaoz_shape_desc {
    const khaoz_shape_leaf_desc* leaves;
    const khaoz_vec3* vertices;
    const uint32_t* indices;
    uint32_t leaf_count;
    uint32_t vertex_count;
    uint32_t index_count;
} khaoz_shape_desc;

typedef struct khaoz_body_install {
    uint64_t logical_id;
    khaoz_pose pose;
    uint32_t mobility;
    uint32_t layer_mask;
    float friction;
    float restitution;
    float mass;
} khaoz_body_install;

typedef struct khaoz_installed_shape {
    khaoz_token body;
    khaoz_token shape;
    uint64_t generation;
} khaoz_installed_shape;

/* Local geometry is expressed relative to the leaf COM. Pose maps that frame to the authored body frame. */
typedef struct khaoz_geometry_leaf {
    uint32_t leaf_id;
    uint32_t kind;
    khaoz_pose pose;
    khaoz_vec3 parameters;
    float convex_radius;
    float max_vertex_error;
} khaoz_geometry_leaf;

// clang-format off
/* Hull face IDs rank sorted authored vertex sets. Face loops have outward winding. Vertex IDs are authored point indices. */
// clang-format on
typedef struct khaoz_geometry_face {
    uint32_t leaf_id;
    uint32_t feature_id;
    uint32_t first_vertex;
    uint32_t vertex_count;
    khaoz_vec3 normal;
} khaoz_geometry_face;

typedef struct khaoz_geometry_vertex {
    uint32_t feature_id;
    khaoz_vec3 position;
} khaoz_geometry_vertex;

/* Mesh vertex order follows the engine's clockwise front convention. */
typedef struct khaoz_geometry_triangle {
    uint32_t leaf_id;
    uint32_t feature_id;
    khaoz_vec3 a;
    khaoz_vec3 b;
    khaoz_vec3 c;
} khaoz_geometry_triangle;

typedef struct khaoz_geometry_manifest {
    uint32_t leaf_id;
    uint32_t kind;
    uint32_t feature_count;
    uint32_t vertex_entries;
} khaoz_geometry_manifest;

typedef struct khaoz_leaf_bounds {
    uint64_t logical_id;
    khaoz_token shape;
    uint64_t generation;
    uint32_t leaf_id;
    uint32_t mobility;
    khaoz_pose pose;
    khaoz_vec3 minimum;
    khaoz_vec3 maximum;
    uint32_t layer_mask;
} khaoz_leaf_bounds;

/* Static authored drift is in the row's frame. Infinity means no finite bound can be published. */
typedef struct khaoz_leaf_evidence {
    khaoz_leaf_bounds bounds;
    float authored_drift;
    uint32_t reserved;
} khaoz_leaf_evidence;

/* For REBASE_LEAF_EVIDENCE, dst points here, tick is the live generation, and cap counts rows. */
typedef struct khaoz_rebase_evidence {
    khaoz_vec3 origin;
    khaoz_leaf_evidence* rows;
} khaoz_rebase_evidence;

/* Zero masks match all. expected_generation is exact, including zero for a newly created world. */
typedef struct khaoz_selection {
    const uint64_t* excluded_ids;
    uint64_t expected_generation;
    uint32_t excluded_count;
    uint32_t mobility_mask;
    uint32_t layer_mask;
} khaoz_selection;

/* Direction is a unit vector. Distance is in metres. For penetration the reported distance is the positive depth. */
typedef struct khaoz_query {
    uint32_t kind;
    uint32_t flags;
    khaoz_pose pose;
    khaoz_vec3 direction;
    float max_distance;
    float radius;
    float length;
} khaoz_query;

// clang-format off
/* Zero fields means no hit. Normal points out of the target. An inside-solid ray reports its origin and has no normal or feature. */
// clang-format on
typedef struct khaoz_query_result {
    uint64_t logical_id;
    uint64_t generation;
    uint32_t fields;
    uint32_t mobility;
    uint32_t leaf_id;
    uint32_t feature_id;
    float distance;
    khaoz_vec3 normal;
    khaoz_vec3 witness;
} khaoz_query_result;

/* Output is written only on success. Operation error reason uses khaoz_shape_refusal_reason. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_physics_install_shape(khaoz_token world, const khaoz_shape_desc* shape,
                                                              const khaoz_body_install* body,
                                                              khaoz_installed_shape* output,
                                                              khaoz_operation_error* error);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_physics_shape_geometry(khaoz_token world, khaoz_token shape,
                                                               uint32_t record_kind, void* dst, uint32_t cap,
                                                               khaoz_counts* counts);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_physics_query(khaoz_token world, const khaoz_selection* selection,
                                                      const khaoz_query* requests, uint32_t count,
                                                      khaoz_query_result* results, uint32_t cap, khaoz_counts* counts);

#ifdef __cplusplus
}
#endif

#endif

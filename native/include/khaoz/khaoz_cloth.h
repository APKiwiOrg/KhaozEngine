#ifndef KHAOZ_CLOTH_H
#define KHAOZ_CLOTH_H

#include "khaoz_world.h"

#ifdef __cplusplus
extern "C" {
#endif

typedef struct khaoz_cloth_node {
    khaoz_vec3 rest;
    khaoz_vec3 fitted;
    float inverse_mass;
    float max_distance;
    float backstop_distance;
    float backstop_radius;
    uint64_t source_id;
} khaoz_cloth_node;

typedef struct khaoz_cloth_triangle {
    uint32_t a;
    uint32_t b;
    uint32_t c;
} khaoz_cloth_triangle;

typedef struct khaoz_cloth_edge {
    uint32_t a;
    uint32_t b;
    float rest_length;
    float compliance;
} khaoz_cloth_edge;

typedef struct khaoz_cloth_bend {
    uint32_t a;
    uint32_t b;
    uint32_t opposite_a;
    uint32_t opposite_b;
    float rest_angle;
    float compliance;
} khaoz_cloth_bend;

typedef struct khaoz_cloth_bind_desc {
    const khaoz_cloth_node* nodes;
    const khaoz_cloth_triangle* triangles;
    const khaoz_cloth_edge* edges;
    const khaoz_cloth_bend* bends;
    uint32_t node_count;
    uint32_t triangle_count;
    uint32_t edge_count;
    uint32_t bend_count;
    float half_thickness;
    float static_friction;
    float kinetic_friction;
    float damping;
    uint32_t solver_iterations;
    uint64_t epoch;
    float normal_air_drag;
    float density;
    const khaoz_vec3* material_coordinates;
    khaoz_vec3 stiffness;
} khaoz_cloth_bind_desc;

typedef struct khaoz_cloth_support {
    khaoz_token body;
    khaoz_pose opening;
    khaoz_pose closing;
} khaoz_cloth_support;

typedef struct khaoz_cloth_pose_batch {
    const khaoz_vec3* opening;
    const khaoz_vec3* closing;
    const khaoz_cloth_support* supports;
    uint64_t epoch;
    uint64_t generation;
    uint32_t node_count;
    uint32_t support_count;
} khaoz_cloth_pose_batch;

enum khaoz_cloth_reset_kind { KHAOZ_CLOTH_REBASE = 1, KHAOZ_CLOTH_TELEPORT = 2, KHAOZ_CLOTH_RETAIN = 3 };

typedef struct khaoz_cloth_reset_desc {
    const khaoz_vec3* skin;
    const khaoz_cloth_support* supports;
    uint64_t epoch;
    khaoz_vec3 translation;
    uint32_t kind;
    uint32_t node_count;
    uint32_t support_count;
} khaoz_cloth_reset_desc;

typedef struct khaoz_cloth_contact {
    khaoz_token support;
    khaoz_vec3 normal;
    khaoz_vec3 before_friction;
    khaoz_vec3 friction_delta;
    khaoz_vec3 friction_velocity_delta;
    float normal_response;
} khaoz_cloth_contact;

typedef struct khaoz_cloth_vertex {
    khaoz_vec3 previous;
    khaoz_vec3 current;
    uint64_t source_id;
    khaoz_cloth_contact contact;
    khaoz_vec3 velocity;
} khaoz_cloth_vertex;

typedef struct khaoz_cloth_face_response {
    khaoz_vec3 normal;
    khaoz_vec3 velocity_delta;
    khaoz_vec3 friction_velocity_delta;
    float load;
} khaoz_cloth_face_response;

KHAOZ_API khaoz_status KHAOZ_CALL khaoz_cloth_bind(khaoz_token world, const khaoz_cloth_bind_desc* desc,
                                                   khaoz_token* cloth);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_cloth_pose(khaoz_token world, khaoz_token cloth,
                                                   const khaoz_cloth_pose_batch* pose);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_cloth_read(khaoz_token world, khaoz_token cloth, uint64_t generation,
                                                   khaoz_cloth_vertex* dst, uint32_t cap, khaoz_counts* counts);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_cloth_correct(khaoz_token world, khaoz_token cloth, uint64_t generation,
                                                      const khaoz_vec3* positions, uint32_t count);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_cloth_correct_contacts(khaoz_token world, khaoz_token cloth,
                                                               uint64_t generation, const khaoz_vec3* positions,
                                                               const khaoz_cloth_face_response* response,
                                                               uint32_t count);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_cloth_reject_tick(khaoz_token world, khaoz_token cloth, uint64_t generation);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_cloth_remove_support(khaoz_token world, khaoz_token support);

KHAOZ_API khaoz_status KHAOZ_CALL khaoz_cloth_reset(khaoz_token world, khaoz_token cloth,
                                                    const khaoz_cloth_reset_desc* desc);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_cloth_release(khaoz_token world, khaoz_token cloth);

#ifdef __cplusplus
}
#endif

#endif

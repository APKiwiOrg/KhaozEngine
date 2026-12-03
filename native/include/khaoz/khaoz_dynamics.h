#ifndef KHAOZ_DYNAMICS_H
#define KHAOZ_DYNAMICS_H

#include "khaoz_shapes.h"

#ifdef __cplusplus
extern "C" {
#endif

enum khaoz_dynamics_operation_tag {
    KHAOZ_OP_REMOVE_DYNAMIC = 3,
    KHAOZ_OP_SET_DYNAMIC_VELOCITY = 4,
    KHAOZ_OP_ADD_CONSTRAINT = 5,
    KHAOZ_OP_REMOVE_CONSTRAINT = 6,
    KHAOZ_OP_SET_CONSTRAINT_TARGET = 7,
    KHAOZ_OP_SET_BODY_MATERIAL = 8
};

/* Dynamics details in khaoz_operation_error.reason use a separate range from shape details. */
enum khaoz_dynamics_refusal_reason {
    KHAOZ_DYNAMICS_REFUSAL_VELOCITY_MAGNITUDE_OUT_OF_RANGE = 0x100,
    KHAOZ_DYNAMICS_REFUSAL_UNSUPPORTED_SPRING_TUNING = 0x101
};

enum khaoz_constraint_kind {
    KHAOZ_CONSTRAINT_BALL_SOCKET = 0,
    KHAOZ_CONSTRAINT_HINGE = 1,
    KHAOZ_CONSTRAINT_SLIDER = 2,
    KHAOZ_CONSTRAINT_DISTANCE = 3,
    KHAOZ_CONSTRAINT_WELD = 4
};

enum khaoz_constraint_drive {
    KHAOZ_DRIVE_NONE = 0,
    KHAOZ_DRIVE_HINGE_VELOCITY = 1,
    KHAOZ_DRIVE_HINGE_ANGLE = 2,
    KHAOZ_DRIVE_SLIDER_VELOCITY = 3,
    KHAOZ_DRIVE_SLIDER_POSITION = 4,
    KHAOZ_DRIVE_DISTANCE_LENGTH = 5
};

typedef struct khaoz_rigid_motion {
    khaoz_vec3 linear_velocity;
    khaoz_vec3 angular_velocity;
    float sleep_threshold;
} khaoz_rigid_motion;

typedef struct khaoz_set_dynamic_velocity {
    khaoz_token body;
    khaoz_vec3 linear;
    khaoz_vec3 angular;
} khaoz_set_dynamic_velocity;

typedef struct khaoz_set_body_material {
    khaoz_reference body;
    float friction;
    float restitution;
} khaoz_set_body_material;

/* A zero body token uses world_pose. Otherwise anchor and axis are body-local. */
typedef struct khaoz_constraint_end {
    khaoz_token body;
    khaoz_pose world_pose;
    khaoz_vec3 anchor;
    khaoz_vec3 axis;
} khaoz_constraint_end;

/* Angles are radians, linear limits are metres and frequency is in Hz. */
typedef struct khaoz_constraint_desc {
    uint64_t logical_id;
    khaoz_constraint_end a;
    khaoz_constraint_end b;
    uint32_t kind;
    uint32_t has_angular_limit;
    float minimum;
    float maximum;
    float stiffness;
    float damping_ratio;
    uint32_t drive;
    float target;
    float max_force;
    float max_speed;
} khaoz_constraint_desc;

typedef struct khaoz_constraint_target {
    khaoz_reference constraint;
    float target;
    uint32_t reserved;
} khaoz_constraint_target;

KHAOZ_API khaoz_status KHAOZ_CALL khaoz_physics_install_dynamic(khaoz_token world, const khaoz_shape_desc* shape,
                                                                const khaoz_body_install* body,
                                                                const khaoz_rigid_motion* motion,
                                                                khaoz_installed_shape* output,
                                                                khaoz_operation_error* error);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_physics_read_dynamic(khaoz_token world, khaoz_token body,
                                                             khaoz_body_record* output);
/* Moves the scene into the target frame. The last completed tick retains its ID. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_physics_preview_rebase(khaoz_token world, khaoz_vec3 new_origin,
                                                               khaoz_leaf_bounds* dst, uint32_t cap,
                                                               khaoz_counts* counts);

KHAOZ_API khaoz_status KHAOZ_CALL khaoz_physics_rebase(khaoz_token world, khaoz_vec3 new_origin);

/* Copies the retained rows as part of rebase. An insufficient capacity leaves the world and buffers untouched. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_physics_rebase_readback(khaoz_token world, khaoz_vec3 new_origin,
                                                                khaoz_body_record* bodies, uint32_t body_capacity,
                                                                khaoz_contact_record* contacts,
                                                                uint32_t contact_capacity);
#ifdef __cplusplus
}
#endif

#endif

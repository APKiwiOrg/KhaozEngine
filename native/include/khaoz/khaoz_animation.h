#ifndef KHAOZ_ANIMATION_H
#define KHAOZ_ANIMATION_H

#include "khaoz_core.h"

#ifdef __cplusplus
extern "C" {
#endif

#define KHAOZ_ANIMATION_DESCRIPTOR_VERSION 1u
/* An absent index: a layer without a reference pose, a step over the rest pose, an action whose layer left the list. */
#define KHAOZ_ANIMATION_NONE 0xffffffffu

/* A generation-checked owner of one skeleton, clip, mask or animator. Zero is never valid. */
typedef uint64_t khaoz_animation_token;

enum khaoz_animation_reason {
    KHAOZ_ANIMATION_REASON_NONE = 0,
    KHAOZ_ANIMATION_REASON_DESCRIPTOR_SIZE = 1,
    KHAOZ_ANIMATION_REASON_DESCRIPTOR_VERSION = 2,
    /* A required pointer is null. */
    KHAOZ_ANIMATION_REASON_ARGUMENT = 3,
    /* A table has a null pointer with a count, or a stride other than the row size. */
    KHAOZ_ANIMATION_REASON_SLICE = 4,
    /* An index or a range ends outside its table. expected is the limit, actual the end that was asked for. */
    KHAOZ_ANIMATION_REASON_RANGE = 5,
    /* A node names a parent that does not stand before it. element is the node, actual its parent. */
    KHAOZ_ANIMATION_REASON_TOPOLOGY = 6,
    KHAOZ_ANIMATION_REASON_STALE_TOKEN = 7,
    KHAOZ_ANIMATION_REASON_WRONG_KIND = 8,
    /* expected is the animator's revision, actual the one the step carries. */
    KHAOZ_ANIMATION_REASON_STALE_REVISION = 9,
    /* Another call is stepping the animator. */
    KHAOZ_ANIMATION_REASON_BUSY = 10,
    KHAOZ_ANIMATION_REASON_DUPLICATE_ANIMATOR = 11,
    /* An output is too short. expected is the count needed, actual the count offered. */
    KHAOZ_ANIMATION_REASON_CAPACITY = 12,
    KHAOZ_ANIMATION_REASON_HOST_ALLOCATION = 13
};

enum khaoz_animation_field {
    KHAOZ_ANIMATION_FIELD_NONE = 0,
    KHAOZ_ANIMATION_FIELD_DESCRIPTOR = 1,
    KHAOZ_ANIMATION_FIELD_SKELETON = 2,
    KHAOZ_ANIMATION_FIELD_CLIP = 3,
    KHAOZ_ANIMATION_FIELD_MASK = 4,
    KHAOZ_ANIMATION_FIELD_ANIMATOR = 5,
    KHAOZ_ANIMATION_FIELD_NODES = 6,
    KHAOZ_ANIMATION_FIELD_JOINTS = 7,
    KHAOZ_ANIMATION_FIELD_TRACKS = 8,
    KHAOZ_ANIMATION_FIELD_TIMES = 9,
    KHAOZ_ANIMATION_FIELD_VECTORS = 10,
    KHAOZ_ANIMATION_FIELD_QUATERNIONS = 11,
    KHAOZ_ANIMATION_FIELD_WEIGHTS = 12,
    KHAOZ_ANIMATION_FIELD_STEPS = 13,
    KHAOZ_ANIMATION_FIELD_LAYERS = 14,
    KHAOZ_ANIMATION_FIELD_ORDER = 15,
    KHAOZ_ANIMATION_FIELD_ACTIONS = 16,
    KHAOZ_ANIMATION_FIELD_POSES = 17,
    KHAOZ_ANIMATION_FIELD_LOCALS = 18,
    KHAOZ_ANIMATION_FIELD_PALETTE = 19
};

/* step, row and element are KHAOZ_ANIMATION_NONE where the refusal names none. */
typedef struct khaoz_animation_refusal {
    uint32_t reason;
    uint32_t field;
    uint32_t step;
    uint32_t row;
    uint32_t element;
    uint32_t reserved;
    khaoz_animation_token token;
    uint64_t expected;
    uint64_t actual;
} khaoz_animation_refusal;

/* One local joint transform. The layout of KhaozEngine.Render3D.JointPose. */
typedef struct khaoz_animation_pose {
    float translation[3];
    float rotation[4];
    float scale[3];
} khaoz_animation_pose;

typedef struct khaoz_animation_node {
    /* A negative parent is a root. Any other parent stands before this node. */
    int32_t parent;
    khaoz_animation_pose rest;
} khaoz_animation_node;

typedef struct khaoz_animation_skeleton_desc {
    uint32_t size;
    uint32_t version;
    const khaoz_animation_node* nodes;
    /* The node of each skin bone, in bone order. */
    const int32_t* joints;
    uint32_t node_count;
    uint32_t node_stride;
    uint32_t joint_count;
    uint32_t reserved;
} khaoz_animation_skeleton_desc;

enum khaoz_animation_channel_bits {
    KHAOZ_ANIMATION_CHANNEL_TRANSLATION = 1,
    KHAOZ_ANIMATION_CHANNEL_ROTATION = 2,
    KHAOZ_ANIMATION_CHANNEL_SCALE = 4
};

/* count keys from times[first_time] and from the value table at first_value. step holds the left key. */
typedef struct khaoz_animation_channel {
    uint32_t first_time;
    uint32_t first_value;
    uint32_t count;
    uint32_t step;
} khaoz_animation_channel;

typedef struct khaoz_animation_track {
    /* The skeleton node the producer bound the track to, or negative for a track that poses nothing. */
    int32_t node;
    /* Which channels the track has, KHAOZ_ANIMATION_CHANNEL_*. A present channel may hold no key. */
    uint32_t channels;
    khaoz_animation_channel translation;
    khaoz_animation_channel rotation;
    khaoz_animation_channel scale;
} khaoz_animation_track;

typedef struct khaoz_animation_clip_desc {
    uint32_t size;
    uint32_t version;
    const khaoz_animation_track* tracks;
    const float* times;
    /* Three floats per translation or scale key. */
    const float* vectors;
    /* Four floats, x y z w, per rotation key. */
    const float* quaternions;
    uint32_t track_count;
    uint32_t track_stride;
    uint32_t time_count;
    uint32_t vector_count;
    uint32_t quaternion_count;
    uint32_t reserved;
} khaoz_animation_clip_desc;

typedef struct khaoz_animation_mask_desc {
    uint32_t size;
    uint32_t version;
    const float* weights;
    uint32_t count;
    uint32_t reserved;
} khaoz_animation_mask_desc;

/* The scratch and the kept pose of one player or layer stack. */
typedef struct khaoz_animation_animator_desc {
    uint32_t size;
    uint32_t version;
    khaoz_animation_token skeleton;
    /* Nonzero when the caller's runtime fuses its multiply and add. */
    uint32_t fused;
    uint32_t reserved;
} khaoz_animation_animator_desc;

enum khaoz_animation_operation {
    /* Move the clocks and fades by dt, then pose what outputs ask for. */
    KHAOZ_ANIMATION_ADVANCE = 1,
    /* Pose the state as it stands. Nothing moves. */
    KHAOZ_ANIMATION_EVALUATE = 2
};

enum khaoz_animation_output { KHAOZ_ANIMATION_OUTPUT_LOCALS = 1, KHAOZ_ANIMATION_OUTPUT_PALETTE = 2 };

enum khaoz_animation_source { KHAOZ_ANIMATION_SOURCE_PLAYER = 1, KHAOZ_ANIMATION_SOURCE_STACK = 2 };

enum khaoz_animation_player_flags {
    KHAOZ_ANIMATION_PLAYER_LOOPS = 1,
    /* A crossfade from a previous clip is in flight. */
    KHAOZ_ANIMATION_PLAYER_BLENDING = 2
};

/* In and out. The clip tokens are read only by a step that asks for a pose. */
typedef struct khaoz_animation_player {
    khaoz_animation_token to_clip;
    khaoz_animation_token from_clip;
    float to_duration;
    float from_duration;
    float to_time;
    float from_time;
    float blend;
    float blend_duration;
    uint32_t flags;
    uint32_t reserved;
} khaoz_animation_player;

enum khaoz_animation_layer_mode { KHAOZ_ANIMATION_LAYER_OVERRIDE = 0, KHAOZ_ANIMATION_LAYER_ADDITIVE = 1 };

/* In and out: time moves once for every place the layer holds in the order, weight follows its action. */
typedef struct khaoz_animation_layer {
    /* Read only by a step that asks for a pose, and only while the weight is above zero. */
    khaoz_animation_token clip;
    /* Zero is the whole skeleton. */
    khaoz_animation_token mask;
    float duration;
    float time;
    float speed;
    float weight;
    uint32_t mode;
    /* The first pose of the additive reference in the pose table, one per node. */
    uint32_t first_reference;
} khaoz_animation_layer;

enum khaoz_animation_phase {
    KHAOZ_ANIMATION_PHASE_IDLE = 0,
    KHAOZ_ANIMATION_PHASE_FADE_IN = 1,
    KHAOZ_ANIMATION_PHASE_SUSTAIN = 2,
    KHAOZ_ANIMATION_PHASE_FADE_OUT = 3
};

enum khaoz_animation_action_flags { KHAOZ_ANIMATION_ACTION_HOLD = 1, KHAOZ_ANIMATION_ACTION_CANCELLING = 2 };

/* In and out. An action that retires returns the idle phase, weight zero and the next generation. */
typedef struct khaoz_animation_action {
    /* The layer the action drives, counted in the step's layers. */
    uint32_t layer;
    uint32_t phase;
    uint32_t flags;
    uint32_t generation;
    float elapsed;
    float play_duration;
    float fade_in;
    float fade_out;
    float fade_out_start;
    float cancel_from_weight;
    float cancel_elapsed;
    float cancel_duration;
    float weight;
    uint32_t reserved;
} khaoz_animation_action;

typedef struct khaoz_animation_step {
    khaoz_animation_token animator;
    /* In: the revision the caller last saw, zero for a new animator. Out: the revision after this step. */
    uint64_t revision;
    uint32_t operation;
    /* KHAOZ_ANIMATION_OUTPUT_* bits. An advance may ask for none. */
    uint32_t outputs;
    uint32_t source;
    float dt;
    float speed_multiplier;
    uint32_t first_layer;
    uint32_t layer_count;
    /* The layers in composition order, each an index into the step's layers. */
    uint32_t first_order;
    uint32_t order_count;
    uint32_t first_action;
    uint32_t action_count;
    /* The first of one base pose per node in the pose table, or KHAOZ_ANIMATION_NONE for the rest pose. */
    uint32_t first_base;
    uint32_t first_local;
    uint32_t first_joint;
    khaoz_animation_player player;
} khaoz_animation_step;

/* Every table is borrowed for the call. A refused batch writes nothing and moves no animator. */
typedef struct khaoz_animation_batch {
    uint32_t size;
    uint32_t version;
    khaoz_animation_step* steps;
    khaoz_animation_layer* layers;
    const uint32_t* order;
    khaoz_animation_action* actions;
    const khaoz_animation_pose* poses;
    khaoz_animation_pose* locals;
    /* Sixteen floats, row major, per joint. */
    float* palette;
    uint32_t step_count;
    uint32_t step_stride;
    uint32_t layer_count;
    uint32_t layer_stride;
    uint32_t order_count;
    uint32_t action_count;
    uint32_t action_stride;
    uint32_t pose_count;
    uint32_t local_capacity;
    uint32_t joint_capacity;
} khaoz_animation_batch;

/* Every entry writes refusal when it is not null, with reason NONE on success. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_animation_skeleton_create(const khaoz_animation_skeleton_desc* desc,
                                                                  khaoz_animation_token* skeleton,
                                                                  khaoz_animation_refusal* refusal);

/* New contents under the same token. A step that is running keeps the old ones. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_animation_skeleton_replace(khaoz_animation_token skeleton,
                                                                   const khaoz_animation_skeleton_desc* desc,
                                                                   khaoz_animation_refusal* refusal);

KHAOZ_API khaoz_status KHAOZ_CALL khaoz_animation_clip_create(const khaoz_animation_clip_desc* desc,
                                                              khaoz_animation_token* clip,
                                                              khaoz_animation_refusal* refusal);

KHAOZ_API khaoz_status KHAOZ_CALL khaoz_animation_clip_replace(khaoz_animation_token clip,
                                                               const khaoz_animation_clip_desc* desc,
                                                               khaoz_animation_refusal* refusal);

KHAOZ_API khaoz_status KHAOZ_CALL khaoz_animation_mask_create(const khaoz_animation_mask_desc* desc,
                                                              khaoz_animation_token* mask,
                                                              khaoz_animation_refusal* refusal);

KHAOZ_API khaoz_status KHAOZ_CALL khaoz_animation_animator_create(const khaoz_animation_animator_desc* desc,
                                                                  khaoz_animation_token* animator,
                                                                  khaoz_animation_refusal* refusal);

/* Ends the token. What a running step borrowed lives until it returns. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_animation_release(khaoz_animation_token token,
                                                          khaoz_animation_refusal* refusal);

/* One local pose per node: the rest pose with the clip's tracks at time over it. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_animation_sample(khaoz_animation_token skeleton, khaoz_animation_token clip,
                                                         float time, uint32_t fused, khaoz_animation_pose* poses,
                                                         uint32_t capacity, khaoz_animation_refusal* refusal);

/* Any thread may call, one at a time per animator. No GPU object is touched. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_animation_step_batch(const khaoz_animation_batch* batch,
                                                             khaoz_animation_refusal* refusal);

#ifdef __cplusplus
}
#endif

#endif

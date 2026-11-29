#include "khaoz/khaoz_world.h"

#include <stddef.h>

typedef struct fixture_record {
    uint32_t kind;
    uint32_t flags;
    uint64_t handle;
} fixture_record;

typedef struct mismatched_fixture_record {
    uint32_t flags;
    uint32_t kind;
    uint64_t handle;
} mismatched_fixture_record;

#define LAYOUT_VALUES(record)                                                                                          \
    {sizeof(record), offsetof(record, kind), offsetof(record, flags), offsetof(record, handle)}

KHAOZ_API uint32_t KHAOZ_CALL khaoz_test_abi_layout(uint32_t mismatch, uint32_t member) {
    static const uint32_t layouts[][4] = {LAYOUT_VALUES(fixture_record), LAYOUT_VALUES(mismatched_fixture_record)};
    return layouts[mismatch][member];
}

#define OFFSET(record, field) offsetof(khaoz_##record, field)
#define SIZE(record) sizeof(khaoz_##record)

KHAOZ_API uint32_t KHAOZ_CALL khaoz_test_world_layout(uint32_t record, uint32_t member) {
    static const uint32_t layouts[][12] = {
        {3, SIZE(vec3), OFFSET(vec3, x), OFFSET(vec3, y), OFFSET(vec3, z)},
        {4, SIZE(quat), OFFSET(quat, x), OFFSET(quat, y), OFFSET(quat, z), OFFSET(quat, w)},
        {2, SIZE(pose), OFFSET(pose, position), OFFSET(pose, orientation)},
        {8, SIZE(world_desc), OFFSET(world_desc, byte_size), OFFSET(world_desc, abi_version),
         OFFSET(world_desc, gravity), OFFSET(world_desc, body_capacity), OFFSET(world_desc, pair_capacity),
         OFFSET(world_desc, contact_capacity), OFFSET(world_desc, scratch_capacity), OFFSET(world_desc, worker_mode)},
        {3, SIZE(operation), OFFSET(operation, tag), OFFSET(operation, payload_offset),
         OFFSET(operation, payload_size)},
        {3, SIZE(reference), OFFSET(reference, token), OFFSET(reference, operation_plus_one),
         OFFSET(reference, reserved)},
        {5, SIZE(static_box), OFFSET(static_box, logical_id), OFFSET(static_box, half_extents),
         OFFSET(static_box, pose), OFFSET(static_box, friction), OFFSET(static_box, restitution)},
        {2, SIZE(remove_static), OFFSET(remove_static, body), OFFSET(remove_static, logical_id)},
        {2, SIZE(operation_result), OFFSET(operation_result, token), OFFSET(operation_result, logical_id)},
        {6, SIZE(batch_view), OFFSET(batch_view, operations), OFFSET(batch_view, payload), OFFSET(batch_view, results),
         OFFSET(batch_view, operation_count), OFFSET(batch_view, payload_size), OFFSET(batch_view, result_capacity)},
        {4, SIZE(operation_error), OFFSET(operation_error, logical_id), OFFSET(operation_error, token),
         OFFSET(operation_error, operation_index), OFFSET(operation_error, reserved)},
        {2, SIZE(counts), OFFSET(counts, written), OFFSET(counts, required)},
        {5, SIZE(body_record), OFFSET(body_record, logical_id), OFFSET(body_record, pose),
         OFFSET(body_record, linear_velocity), OFFSET(body_record, angular_velocity), OFFSET(body_record, sleeping)},
        {10, SIZE(contact_record), OFFSET(contact_record, body_a), OFFSET(contact_record, body_b),
         OFFSET(contact_record, feature_a), OFFSET(contact_record, feature_b), OFFSET(contact_record, normal),
         OFFSET(contact_record, witness_a), OFFSET(contact_record, witness_b), OFFSET(contact_record, penetration),
         OFFSET(contact_record, point_count), OFFSET(contact_record, reserved)},
    };
    if (record >= sizeof(layouts) / sizeof(layouts[0]) || member >= sizeof(layouts[0]) / sizeof(layouts[0][0]))
        return UINT32_MAX;
    return layouts[record][member];
}

#include "khaoz/khaoz_checkpoint.h"
#include "khaoz/khaoz_cloth.h"
#include "khaoz/khaoz_dynamics.h"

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
         OFFSET(operation_error, operation_index), OFFSET(operation_error, reason)},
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

KHAOZ_API uint32_t KHAOZ_CALL khaoz_test_shapes_layout(uint32_t record, uint32_t member) {
    static const uint32_t layouts[][13] = {
        {7, SIZE(shape_leaf_desc), OFFSET(shape_leaf_desc, kind), OFFSET(shape_leaf_desc, first_vertex),
         OFFSET(shape_leaf_desc, vertex_count), OFFSET(shape_leaf_desc, first_index),
         OFFSET(shape_leaf_desc, index_count), OFFSET(shape_leaf_desc, pose), OFFSET(shape_leaf_desc, parameters)},
        {6, SIZE(shape_desc), OFFSET(shape_desc, leaves), OFFSET(shape_desc, vertices), OFFSET(shape_desc, indices),
         OFFSET(shape_desc, leaf_count), OFFSET(shape_desc, vertex_count), OFFSET(shape_desc, index_count)},
        {7, SIZE(body_install), OFFSET(body_install, logical_id), OFFSET(body_install, pose),
         OFFSET(body_install, mobility), OFFSET(body_install, layer_mask), OFFSET(body_install, friction),
         OFFSET(body_install, restitution), OFFSET(body_install, mass)},
        {3, SIZE(installed_shape), OFFSET(installed_shape, body), OFFSET(installed_shape, shape),
         OFFSET(installed_shape, generation)},
        {6, SIZE(geometry_leaf), OFFSET(geometry_leaf, leaf_id), OFFSET(geometry_leaf, kind),
         OFFSET(geometry_leaf, pose), OFFSET(geometry_leaf, parameters), OFFSET(geometry_leaf, convex_radius),
         OFFSET(geometry_leaf, max_vertex_error)},
        {5, SIZE(geometry_face), OFFSET(geometry_face, leaf_id), OFFSET(geometry_face, feature_id),
         OFFSET(geometry_face, first_vertex), OFFSET(geometry_face, vertex_count), OFFSET(geometry_face, normal)},
        {2, SIZE(geometry_vertex), OFFSET(geometry_vertex, feature_id), OFFSET(geometry_vertex, position)},
        {5, SIZE(geometry_triangle), OFFSET(geometry_triangle, leaf_id), OFFSET(geometry_triangle, feature_id),
         OFFSET(geometry_triangle, a), OFFSET(geometry_triangle, b), OFFSET(geometry_triangle, c)},
        {9, SIZE(leaf_bounds), OFFSET(leaf_bounds, logical_id), OFFSET(leaf_bounds, shape),
         OFFSET(leaf_bounds, generation), OFFSET(leaf_bounds, leaf_id), OFFSET(leaf_bounds, mobility),
         OFFSET(leaf_bounds, pose), OFFSET(leaf_bounds, minimum), OFFSET(leaf_bounds, maximum),
         OFFSET(leaf_bounds, layer_mask)},
        {5, SIZE(selection), OFFSET(selection, excluded_ids), OFFSET(selection, expected_generation),
         OFFSET(selection, excluded_count), OFFSET(selection, mobility_mask), OFFSET(selection, layer_mask)},
        {7, SIZE(query), OFFSET(query, kind), OFFSET(query, flags), OFFSET(query, pose), OFFSET(query, direction),
         OFFSET(query, max_distance), OFFSET(query, radius), OFFSET(query, length)},
        {9, SIZE(query_result), OFFSET(query_result, logical_id), OFFSET(query_result, generation),
         OFFSET(query_result, fields), OFFSET(query_result, mobility), OFFSET(query_result, leaf_id),
         OFFSET(query_result, feature_id), OFFSET(query_result, distance), OFFSET(query_result, normal),
         OFFSET(query_result, witness)},
        {4, SIZE(geometry_manifest), OFFSET(geometry_manifest, leaf_id), OFFSET(geometry_manifest, kind),
         OFFSET(geometry_manifest, feature_count), OFFSET(geometry_manifest, vertex_entries)},
    };
    if (record >= sizeof(layouts) / sizeof(layouts[0]) || member >= sizeof(layouts[0]) / sizeof(layouts[0][0]))
        return UINT32_MAX;
    return layouts[record][member];
}

KHAOZ_API uint32_t KHAOZ_CALL khaoz_test_dynamics_layout(uint32_t record, uint32_t member) {
    static const uint32_t layouts[][15] = {
        {3, SIZE(rigid_motion), OFFSET(rigid_motion, linear_velocity), OFFSET(rigid_motion, angular_velocity),
         OFFSET(rigid_motion, sleep_threshold)},
        {3, SIZE(set_dynamic_velocity), OFFSET(set_dynamic_velocity, body), OFFSET(set_dynamic_velocity, linear),
         OFFSET(set_dynamic_velocity, angular)},
        {3, SIZE(set_body_material), OFFSET(set_body_material, body), OFFSET(set_body_material, friction),
         OFFSET(set_body_material, restitution)},
        {4, SIZE(constraint_end), OFFSET(constraint_end, body), OFFSET(constraint_end, world_pose),
         OFFSET(constraint_end, anchor), OFFSET(constraint_end, axis)},
        {13, SIZE(constraint_desc), OFFSET(constraint_desc, logical_id), OFFSET(constraint_desc, a),
         OFFSET(constraint_desc, b), OFFSET(constraint_desc, kind), OFFSET(constraint_desc, has_angular_limit),
         OFFSET(constraint_desc, minimum), OFFSET(constraint_desc, maximum), OFFSET(constraint_desc, stiffness),
         OFFSET(constraint_desc, damping_ratio), OFFSET(constraint_desc, drive), OFFSET(constraint_desc, target),
         OFFSET(constraint_desc, max_force), OFFSET(constraint_desc, max_speed)},
        {3, SIZE(constraint_target), OFFSET(constraint_target, constraint), OFFSET(constraint_target, target),
         OFFSET(constraint_target, reserved)},
    };
    if (record >= sizeof(layouts) / sizeof(layouts[0]) || member >= sizeof(layouts[0]) / sizeof(layouts[0][0]))
        return UINT32_MAX;
    return layouts[record][member];
}

KHAOZ_API uint32_t KHAOZ_CALL khaoz_test_checkpoint_layout(uint32_t record, uint32_t member) {
    static const uint32_t layout[] = {3, SIZE(trace_scalar_header), OFFSET(trace_scalar_header, value_bits),
                                      OFFSET(trace_scalar_header, name_bytes), OFFSET(trace_scalar_header, reserved)};
    if (record != 0 || member >= sizeof(layout) / sizeof(layout[0]))
        return UINT32_MAX;
    return layout[member];
}

KHAOZ_API uint32_t KHAOZ_CALL khaoz_test_cloth_layout(uint32_t record, uint32_t member) {
    static const uint32_t layouts[][20] = {
        {7, SIZE(cloth_node), OFFSET(cloth_node, rest), OFFSET(cloth_node, fitted), OFFSET(cloth_node, inverse_mass),
         OFFSET(cloth_node, max_distance), OFFSET(cloth_node, backstop_distance), OFFSET(cloth_node, backstop_radius),
         OFFSET(cloth_node, source_id)},
        {3, SIZE(cloth_triangle), OFFSET(cloth_triangle, a), OFFSET(cloth_triangle, b), OFFSET(cloth_triangle, c)},
        {4, SIZE(cloth_edge), OFFSET(cloth_edge, a), OFFSET(cloth_edge, b), OFFSET(cloth_edge, rest_length),
         OFFSET(cloth_edge, compliance)},
        {6, SIZE(cloth_bend), OFFSET(cloth_bend, a), OFFSET(cloth_bend, b), OFFSET(cloth_bend, opposite_a),
         OFFSET(cloth_bend, opposite_b), OFFSET(cloth_bend, rest_angle), OFFSET(cloth_bend, compliance)},
        {18,
         SIZE(cloth_bind_desc),
         OFFSET(cloth_bind_desc, nodes),
         OFFSET(cloth_bind_desc, triangles),
         OFFSET(cloth_bind_desc, edges),
         OFFSET(cloth_bind_desc, bends),
         OFFSET(cloth_bind_desc, node_count),
         OFFSET(cloth_bind_desc, triangle_count),
         OFFSET(cloth_bind_desc, edge_count),
         OFFSET(cloth_bind_desc, bend_count),
         OFFSET(cloth_bind_desc, half_thickness),
         OFFSET(cloth_bind_desc, static_friction),
         OFFSET(cloth_bind_desc, kinetic_friction),
         OFFSET(cloth_bind_desc, damping),
         OFFSET(cloth_bind_desc, solver_iterations),
         OFFSET(cloth_bind_desc, epoch),
         OFFSET(cloth_bind_desc, normal_air_drag),
         OFFSET(cloth_bind_desc, density),
         OFFSET(cloth_bind_desc, material_coordinates),
         OFFSET(cloth_bind_desc, stiffness)},
        {3, SIZE(cloth_support), OFFSET(cloth_support, body), OFFSET(cloth_support, opening),
         OFFSET(cloth_support, closing)},
        {7, SIZE(cloth_pose_batch), OFFSET(cloth_pose_batch, opening), OFFSET(cloth_pose_batch, closing),
         OFFSET(cloth_pose_batch, supports), OFFSET(cloth_pose_batch, epoch), OFFSET(cloth_pose_batch, generation),
         OFFSET(cloth_pose_batch, node_count), OFFSET(cloth_pose_batch, support_count)},
        {7, SIZE(cloth_reset_desc), OFFSET(cloth_reset_desc, skin), OFFSET(cloth_reset_desc, supports),
         OFFSET(cloth_reset_desc, epoch), OFFSET(cloth_reset_desc, translation), OFFSET(cloth_reset_desc, kind),
         OFFSET(cloth_reset_desc, node_count), OFFSET(cloth_reset_desc, support_count)},
        {5, SIZE(cloth_vertex), OFFSET(cloth_vertex, previous), OFFSET(cloth_vertex, current),
         OFFSET(cloth_vertex, source_id), OFFSET(cloth_vertex, contact), OFFSET(cloth_vertex, velocity)},
        {6, SIZE(cloth_contact), OFFSET(cloth_contact, support), OFFSET(cloth_contact, normal),
         OFFSET(cloth_contact, before_friction), OFFSET(cloth_contact, friction_delta),
         OFFSET(cloth_contact, friction_velocity_delta), OFFSET(cloth_contact, normal_response)},
        {4, SIZE(cloth_face_response), OFFSET(cloth_face_response, normal), OFFSET(cloth_face_response, velocity_delta),
         OFFSET(cloth_face_response, friction_velocity_delta), OFFSET(cloth_face_response, load)},
    };
    if (record >= sizeof(layouts) / sizeof(layouts[0]) || member >= sizeof(layouts[0]) / sizeof(layouts[0][0]))
        return UINT32_MAX;
    return layouts[record][member];
}

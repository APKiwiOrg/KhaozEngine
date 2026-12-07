#include "khaoz/khaoz_shapes.h"

#include <stddef.h>

#define OFFSET(record, field) offsetof(khaoz_##record, field)
#define SIZE(record) sizeof(khaoz_##record)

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
        {3, SIZE(leaf_evidence), OFFSET(leaf_evidence, bounds), OFFSET(leaf_evidence, authored_drift),
         OFFSET(leaf_evidence, reserved)},
        {2, SIZE(rebase_evidence), OFFSET(rebase_evidence, origin), OFFSET(rebase_evidence, rows)},
    };
    if (record >= sizeof(layouts) / sizeof(layouts[0]) || member >= sizeof(layouts[0]) / sizeof(layouts[0][0]))
        return UINT32_MAX;
    return layouts[record][member];
}

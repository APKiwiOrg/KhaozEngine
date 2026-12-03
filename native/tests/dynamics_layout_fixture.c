#include "khaoz/khaoz_dynamics.h"

#include <stddef.h>

#define OFFSET(record, field) offsetof(khaoz_##record, field)
#define SIZE(record) sizeof(khaoz_##record)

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

#pragma once

#include "khaoz/khaoz_tiles.h"

#include <memory>
#include <span>

namespace khaoz::fp {
class FpScope;
}

namespace khaoz::worlddata::tiles {

struct clearance_plan;

/// Size-matched records whose geometry can be read.
struct clearance_inputs {
    const khaoz_tiles_clearance_math& math;
    std::span<const khaoz_tiles_clearance_mesh_desc> meshes;
};

/// The part of khaoz_tiles_check_clearance that follows the acquisition of its plan. It needs no token of the plan.
[[nodiscard]] khaoz_status check_acquired_plan(const fp::FpScope& scope,
                                               const std::shared_ptr<const clearance_plan>& plan,
                                               const clearance_inputs& inputs, khaoz_worldstore_token& result);

} // namespace khaoz::worlddata::tiles

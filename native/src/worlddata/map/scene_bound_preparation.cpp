#include "scene_bound_preparation.hpp"

namespace khaoz::worlddata::map {

membership_context_preparation scene_bound_preparation(scene_acquisition_admission::workspace* scene) noexcept {
    if (!scene)
        return {};
    return membership_context_preparation{
        scene, [](void* workspace, membership_compilation_cost cost) {
            static_cast<scene_acquisition_admission::workspace*>(workspace)->reserve_compilation(cost.faces,
                                                                                                 cost.bytes);
        }};
}

} // namespace khaoz::worlddata::map

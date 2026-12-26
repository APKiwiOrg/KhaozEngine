#include "foliage_rest_pose.hpp"

#include <cstring>

namespace khaoz::render {

foliage_rest_pose::foliage_rest_pose(std::span<const khaoz_assets_foliage_patch> patches,
                                     std::span<const std::byte> instances) {
    std::size_t casting = 0;
    for (const auto& patch : patches)
        casting += casts_shadow(patch) ? patch.instance_count : 0U;
    if (casting == 0)
        return;
    plants_.resize(casting);
    first_.resize(patches.size());
    uint32_t next = 0;
    for (std::size_t index = 0; index < patches.size(); ++index) {
        const auto& patch = patches[index];
        first_[index] = next;
        if (!casts_shadow(patch))
            continue;
        const auto rows = instances.subspan(std::size_t{patch.first_instance} * KHAOZ_ASSETS_FOLIAGE_INSTANCE_BYTES);
        for (std::size_t plant = 0; plant < patch.instance_count; ++plant)
            std::memcpy(&plants_[next + plant], &rows[plant * KHAOZ_ASSETS_FOLIAGE_INSTANCE_BYTES],
                        sizeof(plant_transform));
        next += patch.instance_count;
    }
}

} // namespace khaoz::render

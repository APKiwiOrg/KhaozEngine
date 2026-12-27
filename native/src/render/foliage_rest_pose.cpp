#include "foliage_rest_pose.hpp"

#include <algorithm>
#include <cstring>

namespace khaoz::render {

foliage_rest_pose::foliage_rest_pose(std::span<const khaoz_assets_foliage_patch> patches) {
    std::size_t casting = 0;
    for (const auto& patch : patches)
        casting += casts_shadow(patch) ? patch.instance_count : 0U;
    if (casting == 0)
        return;
    plants_.resize(casting);
    first_.reserve(patches.size());
    uint32_t next = 0;
    for (const auto& patch : patches) {
        first_.push_back(next);
        next += casts_shadow(patch) ? patch.instance_count : 0U;
    }
}

void foliage_rest_pose::add(std::span<const khaoz_assets_foliage_patch> patches, uint64_t offset,
                            std::span<const std::byte> bytes) {
    constexpr uint64_t stride = KHAOZ_ASSETS_FOLIAGE_INSTANCE_BYTES;
    const auto end = offset + bytes.size();
    for (std::size_t index = 0; index < patches.size(); ++index) {
        const auto& patch = patches[index];
        if (!casts_shadow(patch))
            continue;
        const uint64_t start = patch.first_instance;
        const auto last = std::min(start + patch.instance_count, (end + stride - 1) / stride);
        for (auto plant = std::max(start, offset / stride); plant < last; ++plant) {
            // A range can end inside a transform, and starts behind the one before it.
            const auto place = plant * stride;
            const auto from = std::max(place, offset);
            const auto to = std::min(place + sizeof(plant_transform), end);
            if (from < to)
                std::memcpy(&std::as_writable_bytes(std::span{plants_[first_[index] + (plant - start)]})[from - place],
                            &bytes[from - offset], to - from);
        }
    }
}

} // namespace khaoz::render

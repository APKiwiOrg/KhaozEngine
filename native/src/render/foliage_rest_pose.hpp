#pragma once

#include "khaoz/khaoz_assets.h"

#include <array>
#include <cstddef>
#include <cstdint>
#include <span>
#include <vector>

namespace khaoz::render {

using plant_transform = std::array<float, 16>;

// Where the casting plants of a batch were planted, patch after patch. A lamp draws them there and never sees them
// move.
class foliage_rest_pose {
  public:
    foliage_rest_pose() = default;
    // Makes room for the casting patches, which ascend and share no instance.
    explicit foliage_rest_pose(std::span<const khaoz_assets_foliage_patch> patches);

    // Takes the plants of the same patches out of any part of the instances.
    void add(std::span<const khaoz_assets_foliage_patch> patches, uint64_t offset, std::span<const std::byte> bytes);
    [[nodiscard]] std::span<const plant_transform> plants() const noexcept { return plants_; }
    // Where a casting patch starts in them.
    [[nodiscard]] uint32_t first(uint32_t patch) const noexcept { return first_[patch]; }

  private:
    std::vector<plant_transform> plants_;
    std::vector<uint32_t> first_; // Of every patch, or empty when none casts.
};

[[nodiscard]] constexpr bool casts_shadow(const khaoz_assets_foliage_patch& patch) noexcept {
    return (patch.flags & KHAOZ_ASSETS_FOLIAGE_CASTS_SHADOWS) != 0;
}

} // namespace khaoz::render

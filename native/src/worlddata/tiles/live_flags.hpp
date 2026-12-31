#pragma once

#include "collision_map.hpp"
#include "live_map.hpp"

namespace khaoz::worlddata::tiles {

[[nodiscard]] inline region_coord flag_region(std::int32_t x, std::int32_t z) noexcept {
    constexpr auto sign_bit = std::uint32_t{1} << 31U;
    const auto index = [](std::int32_t tile) {
        return static_cast<std::int32_t>((static_cast<std::uint32_t>(tile) ^ sign_bit) >> 6U) -
               static_cast<std::int32_t>(sign_bit >> 6U);
    };
    return {index(x), index(z)};
}

[[nodiscard]] inline std::uint32_t flag_index(std::int32_t x, std::int32_t z) noexcept {
    return ((static_cast<std::uint32_t>(z) & 63U) << 6U) | (static_cast<std::uint32_t>(x) & 63U);
}

class live_flag_plane {
  public:
    live_flag_plane(const live_map::reading& map, std::int32_t plane) noexcept
        : map_(map), offset_(static_cast<std::size_t>(static_cast<std::uint32_t>(plane)) * plane_tiles),
          valid_(static_cast<std::uint32_t>(plane) < static_cast<std::uint32_t>(map.plane_count())) {}

    [[nodiscard]] const std::uint16_t* region(region_coord key) const noexcept {
        const auto* flags = valid_ ? map_.flags(key) : nullptr;
        return flags ? flags + offset_ : nullptr;
    }

    [[nodiscard]] std::uint16_t operator()(std::int32_t x, std::int32_t z) const noexcept {
        return at(region(flag_region(x, z)), flag_index(x, z));
    }

    [[nodiscard]] static std::uint16_t at(const std::uint16_t* flags, std::uint32_t index) noexcept {
        return flags ? read_live_flag(flags[index]) : blocked_flags;
    }

  private:
    const live_map::reading& map_;
    std::size_t offset_;
    bool valid_;
};

} // namespace khaoz::worlddata::tiles

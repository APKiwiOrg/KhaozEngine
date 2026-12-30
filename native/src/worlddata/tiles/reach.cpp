#include "reach.hpp"

#include "movement_rules.hpp"

#include <algorithm>
#include <array>
#include <limits>
#include <unordered_set>
#include <vector>

namespace khaoz::worlddata::tiles {
namespace {

constexpr std::uint8_t first_diagonal = KHAOZ_TILES_DIRECTION_SOUTHWEST;

constexpr bool fits_int(std::int64_t value) noexcept {
    return value >= std::numeric_limits<std::int32_t>::min() && value <= std::numeric_limits<std::int32_t>::max();
}

constexpr bool inside(const reach_footprint& target, std::int64_t x, std::int64_t z) noexcept {
    return x >= target.x && x < std::int64_t{target.x} + target.width && z >= target.z &&
           z < std::int64_t{target.z} + target.height;
}

/// The anchors already written. Every one of them lies within size tiles west or south of the footprint's ring.
class seen_anchors {
    static constexpr std::uint64_t most_bits = std::uint64_t{1} << 20U;

  public:
    seen_anchors(const reach_footprint& target, std::int32_t size)
        : origin_x_(offset_tile(target.x, -size)), origin_z_(offset_tile(target.z, -size)),
          side_(std::uint64_t(target.width) + std::uint64_t(size) + 1U) {
        const auto depth = std::uint64_t(target.height) + std::uint64_t(size) + 1U;
        if (side_ * depth > most_bits) {
            listed_ = true;
            return;
        }
        const auto words = static_cast<std::size_t>((side_ * depth + 63U) / 64U);
        if (words > small_.size())
            large_.resize(words);
        words_ = words > small_.size() ? std::span(large_) : std::span<std::uint64_t>(small_);
    }

    /// True the first time.
    [[nodiscard]] bool add(tile_coord anchor) {
        // Modular offsets, so an anchor that wrapped past an end of an int stays inside the box.
        const auto dx = static_cast<std::uint32_t>(anchor.x) - static_cast<std::uint32_t>(origin_x_);
        const auto dz = static_cast<std::uint32_t>(anchor.z) - static_cast<std::uint32_t>(origin_z_);
        const auto bit = dz * side_ + dx;
        if (listed_)
            return list_.insert(bit).second;
        auto& word = words_[static_cast<std::size_t>(bit / 64U)];
        const auto mask = std::uint64_t{1} << (bit % 64U);
        const bool fresh = (word & mask) == 0;
        word |= mask;
        return fresh;
    }

  private:
    std::int32_t origin_x_, origin_z_;
    std::uint64_t side_;
    std::array<std::uint64_t, 64> small_{};
    std::vector<std::uint64_t> large_;
    std::span<std::uint64_t> words_;
    // Past most_bits the anchors are listed, because a bit for each place would take too much memory.
    bool listed_ = false;
    std::unordered_set<std::uint64_t> list_;
};

} // namespace

std::int64_t footprint_distance(const reach_footprint& target, std::int32_t x, std::int32_t z) noexcept {
    const auto axis = [](std::int64_t low, std::int64_t length, std::int64_t tile) {
        return std::max({low - tile, tile - (low + length - 1), std::int64_t{0}});
    };
    return std::max(axis(target.x, target.width, x), axis(target.z, target.height, z));
}

bool far_edges_fit(const reach_footprint& target) noexcept {
    return fits_int(std::int64_t{target.x} + target.width) && fits_int(std::int64_t{target.z} + target.height);
}

bool overlaps_footprint(const reach_footprint& target, std::int32_t x, std::int32_t z, std::int32_t size) noexcept {
    return x < std::int64_t{target.x} + target.width && std::int64_t{x} + size > target.x &&
           z < std::int64_t{target.z} + target.height && std::int64_t{z} + size > target.z;
}

reach_rule::reach_rule(const live_flag_plane& flags, std::int32_t agent_size, const reach_footprint& target,
                       std::uint8_t policy) noexcept
    : flags_(flags), target_(target), size_(agent_size),
      policy_(static_cast<std::uint8_t>(std::uint32_t{policy} & std::uint32_t{reach_policy_bits})) {}

bool reach_rule::stands(std::int32_t x, std::int32_t z, std::int32_t size) const noexcept {
    return stand_with(flags_, {x, z, 0}, size);
}

/// A tile beside the footprint that the footprint tile next to it can step out onto.
bool reach_rule::cardinal(std::int32_t x, std::int32_t z) const {
    if (inside(target_, x, z))
        return false;
    for (std::uint8_t outward = 0; outward < first_diagonal; ++outward) {
        const auto& way = crossings[outward];
        const auto from_x = std::int64_t{x} - way.dx, from_z = std::int64_t{z} - way.dz;
        if (inside(target_, from_x, from_z))
            return step_one(flags_, static_cast<std::int32_t>(from_x), static_cast<std::int32_t>(from_z), way);
    }
    return false;
}

/// Calls visit for each tile of the one tile set in its order. Diagonal tiles wrap at the ends of an int.
template <typename Visit> void reach_rule::each_one_tile(Visit&& visit) const {
    const auto x1 = target_.x + target_.width, z1 = target_.z + target_.height;
    for (auto z = target_.z; z < z1; ++z) {
        for (auto x = target_.x; x < x1; ++x) {
            for (std::uint8_t outward = 0; outward < first_diagonal; ++outward) {
                const auto& way = crossings[outward];
                const auto to_x = std::int64_t{x} + way.dx, to_z = std::int64_t{z} + way.dz;
                if (fits_int(to_x) && fits_int(to_z) && !inside(target_, to_x, to_z) && step_one(flags_, x, z, way))
                    visit(static_cast<std::int32_t>(to_x), static_cast<std::int32_t>(to_z));
            }
        }
    }
    if (policy_ & reach_diagonals) {
        for (auto corner = first_diagonal; corner < direction_count; ++corner) {
            const auto& way = crossings[corner];
            const auto x = way.dx < 0 ? target_.x : x1 - 1, z = way.dz < 0 ? target_.z : z1 - 1;
            if (step_one(flags_, x, z, way))
                visit(offset_tile(x, way.dx), offset_tile(z, way.dz));
        }
    }
    if (policy_ & reach_overlap) {
        for (auto z = target_.z; z < z1; ++z)
            for (auto x = target_.x; x < x1; ++x)
                if (stands(x, z, 1))
                    visit(x, z);
    }
}

/// Membership of the one tile set, the same tiles as each_one_tile visits.
bool reach_rule::one_tile(std::int32_t x, std::int32_t z) const {
    if (cardinal(x, z))
        return true;
    const auto x1 = target_.x + target_.width, z1 = target_.z + target_.height;
    if (policy_ & reach_diagonals) {
        for (auto corner = first_diagonal; corner < direction_count; ++corner) {
            const auto& way = crossings[corner];
            const auto from_x = way.dx < 0 ? target_.x : x1 - 1, from_z = way.dz < 0 ? target_.z : z1 - 1;
            if (x == offset_tile(from_x, way.dx) && z == offset_tile(from_z, way.dz) &&
                step_one(flags_, from_x, from_z, way))
                return true;
        }
    }
    return (policy_ & reach_overlap) && inside(target_, x, z) && stands(x, z, 1);
}

bool reach_rule::contains(std::int32_t x, std::int32_t z) const {
    if (policy_ == 0 && size_ == 1)
        return cardinal(x, z);
    if (size_ == 1)
        return one_tile(x, z);
    const bool overlapping = overlaps_footprint(target_, x, z, size_);
    if (policy_ == 0 ? overlapping : (overlapping && !(policy_ & reach_overlap)) || !stands(x, z, size_))
        return false;
    // The body covers one tile of the set. Only the footprint and the ring around it can hold such a tile.
    const auto rows = std::int64_t{target_.height} + 2, columns = std::int64_t{target_.width} + 2;
    for (std::int64_t row = 0; row < rows; ++row) {
        const auto tile_z = offset_tile(target_.z, static_cast<std::int32_t>(row - 1));
        for (std::int64_t column = 0; column < columns; ++column) {
            const auto tile_x = offset_tile(target_.x, static_cast<std::int32_t>(column - 1));
            if (policy_ == 0) {
                // TileReach compares without wrapping.
                const auto dx = std::int64_t{tile_x} - x, dz = std::int64_t{tile_z} - z;
                if (dx >= 0 && dx < size_ && dz >= 0 && dz < size_ && cardinal(tile_x, tile_z))
                    return true;
            } else if (static_cast<std::uint32_t>(tile_x) - static_cast<std::uint32_t>(x) <
                           static_cast<std::uint32_t>(size_) &&
                       static_cast<std::uint32_t>(tile_z) - static_cast<std::uint32_t>(z) <
                           static_cast<std::uint32_t>(size_) &&
                       one_tile(tile_x, tile_z)) {
                return true;
            }
        }
    }
    return false;
}

std::uint64_t reach_rule::anchors(std::int32_t plane, std::span<khaoz_tiles_tile_coord> out) const {
    std::uint64_t count = 0;
    const auto write = [&](std::int32_t x, std::int32_t z) {
        if (count < out.size())
            out[static_cast<std::size_t>(count)] = {x, z, plane};
        ++count;
    };
    if (size_ == 1) {
        each_one_tile(write);
        return count;
    }
    seen_anchors seen(target_, size_);
    each_one_tile([&](std::int32_t x, std::int32_t z) {
        for (std::int32_t dz = 0; dz < size_; ++dz) {
            for (std::int32_t dx = 0; dx < size_; ++dx) {
                if (policy_ == 0) {
                    // TileReach leaves out an anchor past the range of an int.
                    const auto ax = std::int64_t{x} - dx, az = std::int64_t{z} - dz;
                    if (!fits_int(ax) || !fits_int(az))
                        continue;
                }
                const auto anchor_x = offset_tile(x, -dx), anchor_z = offset_tile(z, -dz);
                const bool overlapping = overlaps_footprint(target_, anchor_x, anchor_z, size_);
                if (overlapping && !(policy_ & reach_overlap))
                    continue;
                if (policy_ != 0 && !stands(anchor_x, anchor_z, size_))
                    continue;
                if (seen.add({anchor_x, anchor_z, plane}))
                    write(anchor_x, anchor_z);
            }
        }
    });
    return count;
}

} // namespace khaoz::worlddata::tiles

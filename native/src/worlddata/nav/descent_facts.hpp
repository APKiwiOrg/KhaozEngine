#pragma once

#include "khaoz/khaoz_nav.h"

#include <array>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <span>
#include <string>
#include <tuple>
#include <vector>

namespace khaoz::worlddata::nav {

/// The most faces that the drops of one body share in a block, and the most that one of them has.
inline constexpr std::size_t block_faces_limit = 4096;
inline constexpr std::size_t drop_faces_limit = 1024;
/// The most points, drops and owners that the numbers of a file reach.
inline constexpr std::size_t short_limit = std::numeric_limits<uint16_t>::max();

struct shape_owner {
    std::string world, local;

    friend bool operator==(const shape_owner&, const shape_owner&) = default;
    friend bool operator<(const shape_owner& a, const shape_owner& b) {
        return std::tie(a.world, a.local) < std::tie(b.world, b.local);
    }
};

/// What the records of one body share over a whole square.
struct descent_names {
    bool drifted{}; ///< Whether a face also says where the shapes hold it and how far that is off.
    std::vector<shape_owner> owners;
};

/// A face without corners is a round one.
struct descent_face {
    int64_t address{}; ///< Of a solid its number in the block.
    int32_t part{}, leaf{}, feature{};
    float drift{};
    uint32_t first{}; ///< Of its corners, or its place among the round ones.
    uint16_t corners{};
    uint16_t owner{}, installed_owner{};
    uint8_t kind{};
    bool ground{};
};

struct round_shape {
    khaoz_nav_vector position;
    std::array<float, 4> rotation;
    float radius, half_length;
};

struct face_use {
    uint16_t face;
    uint8_t sets;
};

/// The columns around the way of a drop, from the column of its source.
struct descent_way {
    int16_t x{}, z{};
    uint16_t width{}, height{};
    uint32_t first_use{}, use_count{};
    std::size_t first_fringe{};

    [[nodiscard]] std::size_t fringe_bytes() const noexcept {
        return (std::size_t{width} * std::size_t{height} + 7) / 8;
    }
};

/// The records of the drops down a slope that start in one block, for one body. Each face stands once, whatever the
/// number of drops that it belongs to.
struct descent_facts {
    std::vector<khaoz_nav_shape_point> points;
    std::vector<uint16_t> corners; ///< Of each face, and with drift the three authored ones of ground behind them.
    std::vector<descent_face> faces;
    std::vector<round_shape> rounds;
    std::vector<descent_way> ways; ///< One for each drop down a slope, in the order of the links.
    std::vector<face_use> uses;
    std::vector<uint8_t> fringe;

    [[nodiscard]] static std::size_t stored_corners(const descent_face& face, bool drifted) noexcept {
        return std::size_t{face.corners} + (drifted && face.ground ? 3 : 0);
    }
    [[nodiscard]] std::span<const face_use> uses_of(const descent_way& way) const noexcept {
        return std::span(uses).subspan(way.first_use, way.use_count);
    }
    [[nodiscard]] std::span<const uint8_t> fringe_of(const descent_way& way) const noexcept {
        return std::span(fringe).subspan(way.first_fringe, way.fringe_bytes());
    }
};

} // namespace khaoz::worlddata::nav

#pragma once

#include "khaoz/khaoz_tiles.h"
#include "tiles_manifest_frame.hpp"
#include "worlddata/tiles/water_mask.hpp"
#include "worldstore_checks.hpp"

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <optional>
#include <span>
#include <vector>

namespace khaoz::worlddata::tiles::trace {

/// The rows that every water step shares. The callback runs after the two rows of each body.
template <class Body> void add_water(manifest_frame& rows, const water_product& product, Body after_body) {
    const auto count = [&](std::uint32_t id, std::size_t value) {
        rows.number(id, field_type::u32, std::optional(static_cast<std::uint32_t>(value)));
    };
    count(1, product.rectangles.size());
    for (const auto& rectangle : product.rectangles) {
        rows.signed_word(2, rectangle.x);
        rows.signed_word(3, rectangle.z);
        rows.signed_word(4, rectangle.width);
        rows.signed_word(5, rectangle.height);
    }
    count(6, product.bodies.size());
    for (const auto& body : product.bodies) {
        count(7, body.rectangle_offset);
        count(8, body.rectangle_count);
        after_body(body);
    }
}

} // namespace khaoz::worlddata::tiles::trace

namespace khaoz::test {

struct water_room {
    std::uint32_t bodies, rectangles;
};

/// Both result arrays of a water export.
struct water_arrays {
    std::vector<khaoz_tiles_water_body> bodies;
    std::vector<khaoz_tiles_water_rectangle> rectangles;

    /// Fills the room with canaries. The buffers point into this object.
    [[nodiscard]] khaoz_tiles_water_buffers prepare(water_room room) {
        bodies.resize(room.bodies);
        rectangles.resize(room.rectangles);
        for (auto& body : bodies)
            dirty(body);
        for (auto& rectangle : rectangles)
            dirty(rectangle);
        return {bodies.data(), rectangles.data(), room.bodies, room.rectangles};
    }
    /// Whether both arrays still hold their canaries from these rows on.
    [[nodiscard]] bool untouched(std::size_t body = 0, std::size_t rectangle = 0) const {
        const auto holds = [](std::byte value) { return value == std::byte{canary}; };
        return std::ranges::all_of(std::as_bytes(std::span(bodies).subspan(body)), holds) &&
               std::ranges::all_of(std::as_bytes(std::span(rectangles).subspan(rectangle)), holds);
    }
    [[nodiscard]] bool starts_with(const std::vector<khaoz_tiles_water_body>& wanted_bodies,
                                   const std::vector<khaoz_tiles_water_rectangle>& wanted_rectangles) const {
        const auto same = [](const auto& found, const auto& wanted) {
            return found.size() >= wanted.size() &&
                   std::ranges::equal(std::span(found).first(wanted.size()), wanted,
                                      [](const auto& left, const auto& right) { return same_bytes(left, right); });
        };
        return same(bodies, wanted_bodies) && same(rectangles, wanted_rectangles);
    }
};

} // namespace khaoz::test

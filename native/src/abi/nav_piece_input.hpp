#pragma once

#include "worlddata/nav/map_admission.hpp"
#include "worlddata/nav/piece_refusal.hpp"
#include "worlddata/nav/square_file.hpp"

#include <algorithm>
#include <cmath>
#include <span>
#include <utility>

namespace khaoz::worlddata::nav {

/// Does the work of a call that answers a refused piece with a row in place of an error.
template <class Work> khaoz_status refusing(khaoz_nav_refusal& refusal, Work&& work) {
    try {
        return std::forward<Work>(work)();
    } catch (const piece_refused& refused) {
        refusal = refused.detail;
        return KHAOZ_OK;
    }
}

[[nodiscard]] inline bool valid_bodies(const khaoz_nav_square_body* bodies, uint32_t count) noexcept {
    return count > 0 && count <= square_bodies_limit && valid_span(bodies, count) &&
           std::ranges::all_of(std::span(bodies, count), [](const auto& body) {
               return std::isfinite(body.numbers.radius) && body.numbers.checks_headroom <= 1 &&
                      std::ranges::all_of(body.numbers.reserved, [](auto byte) { return byte == 0; });
           });
}

[[nodiscard]] inline bool valid_edge(const khaoz_nav_world_edge& edge) noexcept {
    return std::isfinite(edge.min_x) && std::isfinite(edge.min_z) && std::isfinite(edge.max_x) &&
           std::isfinite(edge.max_z) && edge.min_x < edge.max_x && edge.min_z < edge.max_z;
}

[[nodiscard]] inline world_edge edge_of(const khaoz_nav_world_edge& edge) noexcept {
    return {edge.min_x, edge.min_z, edge.max_x, edge.max_z};
}

/// Whether rows that a call reads lie apart from everything that it writes.
template <class T>
[[nodiscard]] bool apart(const T* rows, uint32_t count, std::span<const output_range> outputs) noexcept {
    const output_range input(rows, count);
    return input.valid &&
           std::ranges::none_of(outputs, [&](const output_range& output) { return output.intersects(input); });
}

[[nodiscard]] inline std::array<uint8_t, 32> source_of(const khaoz_nav_square_body& body) noexcept {
    std::array<uint8_t, 32> source{};
    std::ranges::copy(body.source, source.begin());
    return source;
}

[[nodiscard]] inline std::vector<body_identity> identities_of(const khaoz_nav_square_body* bodies, uint32_t count) {
    std::vector<body_identity> result;
    for (const auto& body : std::span(bodies, count))
        result.push_back({body.numbers, source_of(body)});
    return result;
}

} // namespace khaoz::worlddata::nav

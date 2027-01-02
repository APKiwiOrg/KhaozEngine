#pragma once

#include "map_window_oracle.hpp"
#include "map_window_oracle_maps.hpp"
#include "map_window_oracle_records.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <cstdint>
#include <limits>
#include <span>

namespace map_window_oracle {

inline scene_scope scope_for(float left, float bottom, float right, float top,
                             scene_channels channels = scene_channels::all) {
    return {{{}, {left, bottom}, {right, top}, {}, {}, oracle_roles, {}, {}},
            {left, -64, bottom, right, 32, top},
            channels};
}

/// A square window in the local coordinates of a frame, where a border can lie closer to 128 m than a world float can.
inline scene_scope scope_in_frame(const membership_frame& frame, float minimum, float maximum) {
    auto scope = scope_for(minimum, minimum, maximum, maximum);
    scope.surfaces.frame = frame;
    scope.draw.min_x += 128.0 * frame.x;
    scope.draw.max_x += 128.0 * frame.x;
    scope.draw.min_z += 128.0 * frame.z;
    scope.draw.max_z += 128.0 * frame.z;
    return scope;
}

inline std::array<float, 5> around(float edge, float cell) {
    return {edge - cell / 2, std::nextafter(edge, -std::numeric_limits<float>::infinity()), edge,
            std::nextafter(edge, std::numeric_limits<float>::infinity()), edge + cell / 2};
}

/// The floats next to zero are closer to it than an exact number can be.
inline std::array<float, 5> around_or_beside_zero(float edge, float cell) {
    if (edge == 0)
        return {-.125F, -.0625F, 0.0F, .0625F, .125F};
    return around(edge, cell);
}

enum class zero_border : std::uint8_t { beside, next_float };

void wall_crossings(map_border side, scene_channels channels, const auto& check) {
    constexpr std::array offsets{0.0F, .5F, 1.0F, 1.5F, 2.0F};
    const auto radius = .125F * side.cell;
    for (std::size_t i = 0; i < offsets.size(); ++i) {
        const auto x = side.x + offsets[i] * side.cell;
        const auto left = i == 0 ? x : x - radius;
        const auto right = i == offsets.size() - 1 ? x : x + radius;
        const auto bottom = i % 2 == 0 ? side.z : side.z - radius;
        check(scope_for(left, bottom, right, side.z + radius, channels));
    }
}

template <typename Check>
void probe_windows(std::uint32_t seed, map_kind kind, std::span<const map_border> borders, Check check,
                   zero_border zero = zero_border::beside) {
    if (kind == map_kind::crossed_floors) {
        for (const auto site : borders) {
            check(scope_for(site.x + .25F * site.cell, site.z - .75F * site.cell, site.x + 1.75F * site.cell,
                            site.z + .75F * site.cell));
            check(scope_for(site.x - 5, site.z - 5, site.x + 5, site.z + 5));
            wall_crossings(site, scene_channels::all, check);
        }
        return;
    }
    const auto border = borders[kind == map_kind::far_ring ? 0 : seed % borders.size()];
    const auto width = std::array{10.0F, border.cell * 64, border.cell * 256}[seed % 3];
    const auto depth = std::array{10.0F, border.cell * 64, border.cell * 192}[seed % 3];
    const auto edges = kind == map_kind::grid && zero == zero_border::beside ? around_or_beside_zero : around;
    const auto x_edges = edges(border.x, border.cell);
    const auto z_edges = edges(border.z, border.cell);
    constexpr std::array channels{scene_channels::all,        scene_channels::terrain, scene_channels::rooms,
                                  scene_channels::placements, scene_channels::water,   scene_channels::foliage,
                                  scene_channels::annotations};
    const auto channel = channels[(seed / static_cast<std::uint32_t>(map_kind::count)) % channels.size()];
    if (kind == map_kind::cancelled) {
        for (const auto site : borders) {
            const auto xs = around_or_beside_zero(site.x, .25F);
            const auto zs = around_or_beside_zero(site.z, .25F);
            for (std::size_t i = 0; i < xs.size(); ++i) {
                check(scope_for(xs[i] - .25F, site.z - 1, xs[i], site.z + 1, scene_channels::terrain));
                check(scope_for(site.x - 1, zs[i] - .25F, site.x + 1, zs[i], scene_channels::terrain));
            }
        }
        return;
    }
    if (kind == map_kind::split_ceiling) {
        for (const auto x : around(0, .25F))
            check(scope_for(x - .75F, border.z - .25F, x - .25F, border.z + .25F, scene_channels::all));
        return;
    }
    if (kind == map_kind::turned) {
        for (const auto x : x_edges)
            check(scope_for(x - 50, border.z - 1, x + 50, border.z + 1, channel));
        return;
    }
    if (kind == map_kind::scaled) {
        for (const auto x : x_edges)
            check(scope_for(x - 5, border.z - 2, x + 5, border.z + 2, channel));
        return;
    }
    if (kind == map_kind::seat) {
        for (const auto x : around(border.x, .25F))
            check(scope_for(x - .25F, border.z - .25F, x + .25F, border.z + .25F, scene_channels::placements));
        return;
    }
    if (kind == map_kind::paint) {
        for (const auto x : x_edges) {
            auto scope = scope_for(1, -4, 4, -1, scene_channels::placements);
            scope.draw = {-2, -64, -8, x + 10, 64, 1};
            check(scope);
            scope.channels = static_cast<scene_channels>(static_cast<unsigned>(scene_channels::terrain) |
                                                         static_cast<unsigned>(scene_channels::placements));
            check(scope);
        }
        return;
    }
    if (kind == map_kind::filled) {
        for (const auto x : x_edges)
            check(scope_for(border.x - 182, 0, x, 4, scene_channels::terrain));
        return;
    }
    if (kind == map_kind::plants || kind == map_kind::water) {
        for (const auto x : x_edges)
            check(scope_for(x - 4, -4, x + 4, 2,
                            kind == map_kind::plants ? scene_channels::foliage : scene_channels::water));
        if (kind == map_kind::plants) {
            check(scope_for(-9.5F, -7, .5F, 3, scene_channels::foliage));
            check(scope_for(.5F, -7, 6, 3, scene_channels::foliage));
            wall_crossings({1281, 0, 1}, scene_channels::terrain, check);
        }
        return;
    }
    if (kind == map_kind::buildings) {
        const auto& site = borders.front();
        check(scope_for(site.x - .25F, site.z - .25F, site.x + .25F, site.z + .25F, scene_channels::all));
    }
    if (kind == map_kind::far_ring) {
        check(scope_for(border.x + .25F, -.75F, border.x + .75F, -.25F, scene_channels::rooms));
        check(scope_for(border.x + 1.25F, -.75F, border.x + 1.75F, -.25F, scene_channels::rooms));
        for (const auto x : x_edges)
            check(scope_for(.25F, .1F, x + 3, .9F, scene_channels::rooms));
        for (const auto place : borders.subspan(1)) {
            check(scope_for(place.x - 1, -1, place.x + 1, 1, scene_channels::terrain));
            check(scope_for(place.x - 1, -1, place.x + 3, 3, scene_channels::rooms));
            const auto column = std::nearbyint(place.x / 128);
            if (std::abs(place.x - 128 * column) < .01F) {
                const membership_frame frame{.x = static_cast<std::int16_t>(column), .z = 0};
                for (const float beside : {-1e-7F, 1e-7F}) {
                    check(scope_in_frame(frame, -1, beside));
                    check(scope_in_frame(frame, beside, 1));
                }
            }
        }
        if (borders.size() > 1)
            check(scope_for(.25F, -5, 200, 5, scene_channels::rooms));
        return;
    }
    if (kind == map_kind::far_wall || kind == map_kind::far_strip)
        wall_crossings(border, scene_channels::terrain, check);
    if (kind == map_kind::portal_link)
        wall_crossings(border, scene_channels::rooms, check);
    if (kind == map_kind::far_wall || kind == map_kind::far_chain || kind == map_kind::far_strip ||
        kind == map_kind::portal_link) {
        for (const auto x : x_edges)
            check(scope_for(.25F, .1F, x, .9F, channel));
        return;
    }
    for (std::size_t edge = 0; edge < x_edges.size(); ++edge) {
        const auto x = x_edges[edge];
        const auto z = z_edges[edge];
        check(scope_for(x - width, border.z - depth / 2, x, border.z + depth / 2, channel));
        check(scope_for(border.x - width / 2, z - depth, border.x + width / 2, z, channel));
        check(scope_for(x - width, z - depth, x, z, channel));
    }
}

inline scene_scope slanted_outline_window(std::array<float, 2> interval, bool turned) {
    if (!turned)
        return scope_for(interval.front(), interval.front(), interval.back(), interval.back(), scene_channels::terrain);
    std::array<float, 4> xs, zs;
    std::size_t i = 0;
    for (const float x : interval)
        for (const float z : interval) {
            xs[i] = 2.125F + std::cos(.375F) * x + std::sin(.375F) * z;
            zs[i] = -.875F - std::sin(.375F) * x + std::cos(.375F) * z;
            ++i;
        }
    const auto x = std::ranges::minmax(xs);
    const auto z = std::ranges::minmax(zs);
    return scope_for(x.min, z.min, x.max, z.max, scene_channels::terrain);
}

} // namespace map_window_oracle

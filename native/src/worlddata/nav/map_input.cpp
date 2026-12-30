#include "link_order.hpp"
#include "map.hpp"
#include "map_admission.hpp"
#include "search_bound.hpp"
#include "search_topology.hpp"

#include <algorithm>
#include <cmath>
#include <limits>
#include <utility>

namespace khaoz::worlddata::nav {
namespace {

std::size_t cell_count(int32_t width, int32_t height) noexcept {
    if (width <= 0 || height <= 0)
        return 0;
    return static_cast<std::size_t>(width) * static_cast<std::size_t>(height);
}

bool finite(auto... values) noexcept { return (std::isfinite(values) && ...); }

bool reserved_is_zero(const auto& bytes) noexcept {
    return std::ranges::all_of(bytes, [](auto byte) { return byte == 0; });
}

bool valid_cells(const khaoz_nav_layer& grid, output_range output) noexcept {
    const auto size = cell_count(grid.width, grid.height);
    if (!size || size > static_cast<std::size_t>(std::numeric_limits<int32_t>::max()) ||
        (grid.accepted == nullptr) != (grid.exits == nullptr))
        return false;
    auto valid = [&](const auto* data, bool optional) {
        const output_range bytes(data, size);
        return (!data && optional) || (bytes.valid && !bytes.intersects(output));
    };
    return valid(grid.clearance, false) && valid(grid.accepted, true) && valid(grid.exits, true) &&
           valid(grid.surface_heights, true) && valid(grid.resting_heights, true);
}

bool copy_columns(const khaoz_nav_columns& src, capture& dst) {
    if (!src.starts)
        return true;
    const auto size = cell_count(src.width, src.height);
    if (!(finite(src.min_x, src.min_z, src.max_x, src.max_z, src.cell_size) && src.min_x < src.max_x &&
          src.min_z < src.max_z && src.cell_size > 0))
        return false;
    const auto starts = std::span(src.starts, size + 1);
    if (!std::ranges::is_sorted(starts))
        return false;
    const auto surfaces = std::span(src.surfaces, starts.back());
    for (std::size_t i = 0; i < size; ++i) {
        const auto column = surfaces.subspan(starts[i], starts[i + 1] - starts[i]);
        float prior = -std::numeric_limits<float>::infinity();
        for (const auto& surface : column) {
            if (!std::isfinite(surface.height) || surface.height < prior || !(surface.headroom >= 0.0F))
                return false;
            prior = surface.height;
        }
    }
    dst = {{src.min_x, src.min_z, src.max_x, src.max_z, src.cell_size}, src.width, src.height, {}, {}};
    dst.starts.assign(starts.begin(), starts.end());
    if (!surfaces.empty())
        dst.surfaces.assign(surfaces.begin(), surfaces.end());
    return true;
}

page& page_for(map& owner, layer& grid, int x, int z) {
    auto& entry = grid.pages[grid.page_index(x, z)];
    if (!entry) {
        entry = std::make_unique<page>();
        entry->index = owner.page_count++;
    }
    return *entry;
}

// A map without columns takes what the managed grid and graph allow: any band, any height on an open cell, and a graph
// that accepts a blocked cell, which stays closed.
bool copy_layer(const khaoz_nav_layer& src, cell_key first, map& owner, layer& dst) {
    const bool baked = owner.kind == map_kind::baked;
    if (!(finite(src.cell_size, src.origin_x, src.origin_z, src.yaw_radians, src.cell_yaw_cosine, src.cell_yaw_sine,
                 src.box_yaw_cosine, src.box_yaw_sine) &&
          src.cell_size > 0.0F && (!baked || src.y_min <= src.y_max) && std::abs(src.cell_yaw_cosine) <= 1.0F &&
          std::abs(src.cell_yaw_sine) <= 1.0F && std::abs(src.box_yaw_cosine) <= 1.0 &&
          std::abs(src.box_yaw_sine) <= 1.0))
        return false;
    // The columns under a baked layer have no yaw, and a walk crosses their borders in the world.
    if (baked && (src.yaw_radians != 0.0F || src.cell_yaw_cosine != 1.0F || src.cell_yaw_sine != 0.0F ||
                  src.box_yaw_cosine != 1.0 || src.box_yaw_sine != 0.0))
        return false;
    dst.grid = src;
    dst.grid.clearance = nullptr;
    dst.grid.surface_heights = nullptr;
    dst.grid.resting_heights = nullptr;
    dst.grid.accepted = nullptr;
    dst.grid.exits = nullptr;
    dst.first_key = first;
    dst.has_surfaces = src.surface_heights != nullptr;
    dst.plain = !src.accepted && !src.exits;
    dst.keeps_nan_heights = !baked && (src.surface_heights || src.resting_heights);
    const auto pages = [](int32_t side) { return static_cast<std::size_t>((side - 1) / page_side) + 1; };
    dst.page_width = pages(src.width);
    dst.pages.resize(dst.page_width * pages(src.height));
    for (int z = 0; z < src.height; ++z) {
        for (int x = 0; x < src.width; ++x) {
            const auto i =
                static_cast<std::size_t>(z) * static_cast<std::size_t>(src.width) + static_cast<std::size_t>(x);
            const bool accepted = src.accepted ? src.accepted[i] != 0 : src.clearance[i] != 0;
            const uint8_t exits = src.exits ? src.exits[i] : 0;
            if ((src.accepted && src.accepted[i] > 1) || (!accepted && exits != 0))
                return false;
            if (src.clearance[i] == 0) {
                if (accepted && baked)
                    return false;
                // A start can round into this cell, and the search then leaves it by its exits.
                if (exits != 0)
                    page_for(owner, dst, x, z).cells[page::offset(x, z)].exits = exits;
                continue;
            }
            const auto missing = std::numeric_limits<float>::quiet_NaN();
            const float surface = src.surface_heights ? src.surface_heights[i] : missing;
            const float resting = src.resting_heights ? src.resting_heights[i] : surface;
            if (baked && (std::isinf(surface) || std::isinf(resting)))
                return false;
            page_for(owner, dst, x, z).cells[page::offset(x, z)] = {src.clearance[i], accepted, exits, surface,
                                                                    resting};
        }
    }
    for (int z = 0; z < src.height; ++z) {
        for (int x = 0; x < src.width; ++x) {
            auto& entry = dst.pages[dst.page_index(x, z)];
            if (!entry)
                continue;
            auto& cell = entry->cells[page::offset(x, z)];
            if (!cell.accepted && cell.exits == 0)
                continue;
            for (std::size_t i = 0; i < directions.size(); ++i) {
                const auto [dx, dz] = directions[i];
                const auto bit = static_cast<uint8_t>(1u << i);
                if (src.exits) {
                    if (!(cell.exits & bit) || dst.cell(x + dx, z + dz).accepted)
                        continue;
                    if (baked)
                        return false;
                    cell.exits &= static_cast<uint8_t>(~bit);
                } else if (dst.cell(x + dx, z + dz).accepted &&
                           (!dx || !dz || (dst.cell(x + dx, z).accepted && dst.cell(x, z + dz).accepted))) {
                    cell.exits |= bit;
                }
            }
        }
    }
    return true;
}

// Without columns a link may end on a blocked cell or cost infinity. No search takes it, yet it still bounds the price.
bool valid_link(const khaoz_nav_link& link, const map& owner) noexcept {
    const auto valid_end = [&](node at) {
        const auto* grid = owner.layer_at(at.layer);
        return grid && (owner.kind == map_kind::baked ? grid->cell(at.x, at.z).accepted : grid->contains(at.x, at.z));
    };
    return valid_end({link.from_layer, link.from_x, link.from_z}) && valid_end({link.to_layer, link.to_x, link.to_z}) &&
           link.cost >= 0.0F && (std::isfinite(link.cost) || owner.kind != map_kind::baked);
}

bool copy_links(const khaoz_nav_map_desc& input, map& dst) {
    for (const auto& link : std::span(input.links, input.link_count)) {
        if (!valid_link(link, dst) || link.kind > KHAOZ_NAV_LINK_DROP || link.terrain > 1 ||
            (!link.terrain && link.areas != 0) || !reserved_is_zero(link.reserved))
            return false;
        auto& layer = dst.layers[static_cast<std::size_t>(link.from_layer)];
        page_for(dst, layer, link.from_x, link.from_z).links.push_back(link);
    }
    const auto offset = [](const khaoz_nav_link& link) { return page::offset(link.from_x, link.from_z); };
    const bool ranked = dst.kind == map_kind::baked;
    for (auto& layer : dst.layers)
        for (auto& entry : layer.pages) {
            if (!entry || entry->links.empty())
                continue;
            std::stable_sort(entry->links.begin(), entry->links.end(), [&](const auto& a, const auto& b) {
                return offset(a) != offset(b) ? offset(a) < offset(b) : ranked && precedes(dst, a, b);
            });
            for (uint32_t i = 0; i < entry->links.size();) {
                const uint32_t first = i++;
                const auto from = offset(entry->links[first]);
                while (i < entry->links.size() && offset(entry->links[i]) == from)
                    ++i;
                entry->groups.push_back({from, first, i - first});
            }
        }
    return true;
}

std::optional<map_kind> kind_of(const khaoz_nav_map_desc& input) noexcept {
    const std::span layers(input.layers, input.layer_count);
    const auto plain = std::ranges::count_if(layers, [](const auto& grid) { return !grid.accepted && !grid.exits; });
    if (plain == 0)
        return input.columns.starts ? map_kind::baked : map_kind::guarded;
    const bool all = static_cast<std::size_t>(plain) == layers.size();
    return all && !input.columns.starts ? std::optional(map_kind::plain) : std::nullopt;
}

} // namespace

bool valid_body(const khaoz_nav_body& body) noexcept {
    return finite(body.radius, body.height, body.surface_reach, body.step) && body.radius >= 0.0 &&
           body.radius <= std::numeric_limits<float>::max() && body.height >= 0.0 && body.surface_reach >= 0.0 &&
           body.step >= 0.0 && body.checks_headroom <= 1 && reserved_is_zero(body.reserved);
}

bool valid_columns(const khaoz_nav_columns& columns, output_range output) noexcept {
    if (columns.reserved != 0)
        return false;
    if (!columns.starts)
        return columns.width == 0 && columns.height == 0 && columns.surfaces == nullptr;
    const auto size = cell_count(columns.width, columns.height);
    const output_range starts(columns.starts, size + 1);
    if (!size || size >= static_cast<std::size_t>(std::numeric_limits<int32_t>::max()) || !starts.valid ||
        starts.intersects(output) || columns.starts[0] != 0)
        return false;
    const output_range surfaces(columns.surfaces, columns.starts[size]);
    return surfaces.valid && !surfaces.intersects(output);
}

bool valid_map_spans(const khaoz_nav_map_desc& input, output_range output) noexcept {
    const output_range layers(input.layers, input.layer_count);
    const output_range links(input.links, input.link_count);
    return input.layer_count > 0 && input.layer_count <= static_cast<uint32_t>(std::numeric_limits<int32_t>::max()) &&
           layers.valid && links.valid && !layers.intersects(output) && !links.intersects(output) &&
           std::ranges::all_of(std::span(input.layers, input.layer_count),
                               [&](const auto& grid) { return valid_cells(grid, output); }) &&
           valid_columns(input.columns, output);
}

khaoz_status make_map(const khaoz_nav_map_desc& input, std::shared_ptr<const map>& result) {
    if (!valid_body(input.body))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    const auto kind = kind_of(input);
    if (!kind)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    auto owned = std::make_shared<map>();
    owned->kind = *kind;
    owned->body = input.body;
    if (!copy_columns(input.columns, owned->columns))
        return KHAOZ_ERROR_INVALID_ARGUMENT;

    owned->layers.resize(input.layer_count);
    cell_key first = 0;
    for (std::size_t i = 0; i < input.layer_count; ++i) {
        const auto& grid = input.layers[i];
        const auto count = cell_count(grid.width, grid.height);
        if (count > std::numeric_limits<cell_key>::max() - first)
            return KHAOZ_ERROR_UNSUPPORTED;
        if (!copy_layer(grid, first, *owned, owned->layers[i]))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        first += count;
    }
    if (!copy_links(input, *owned))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (!owned->topology->build(*owned))
        return KHAOZ_ERROR_UNSUPPORTED;
    owned->bound->build(*owned);
    for (const auto& surface : owned->columns.surfaces)
        owned->known_areas |= surface.areas;
    for (const auto& link : std::span(input.links, input.link_count))
        owned->known_areas |= link.areas;
    result = std::move(owned);
    return KHAOZ_OK;
}

} // namespace khaoz::worlddata::nav

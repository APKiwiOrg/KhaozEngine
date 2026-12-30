#include "map.hpp"
#include "exclusions.hpp"
#include "search_bound.hpp"
#include "search_topology.hpp"

#include <algorithm>
#include <cmath>

namespace khaoz::worlddata::nav {
namespace {
std::optional<int32_t> floor_cell(float value) noexcept {
    const float floored = std::floor(value);
    if (!(floored >= -2147483648.0F && floored < 2147483648.0F))
        return std::nullopt;
    return static_cast<int32_t>(floored);
}
} // namespace

map::map()
    : exclusions(std::make_unique<exclusion_cache>()), bound(std::make_unique<search_bound>()),
      topology(std::make_unique<search_topology>()) {}
map::~map() = default;

int32_t managed_int(float value) noexcept {
    if (std::isnan(value))
        return 0;
    if (value < -2147483648.0F)
        return std::numeric_limits<int32_t>::lowest();
    return value >= 2147483648.0F ? std::numeric_limits<int32_t>::max() : static_cast<int32_t>(value);
}

std::span<const khaoz_nav_link> page::links_at(std::size_t offset) const noexcept {
    const auto at = std::ranges::lower_bound(groups, offset, {}, &link_group::offset);
    if (at == groups.end() || at->offset != offset)
        return {};
    return std::span(links).subspan(at->first, at->count);
}

bool layer::contains(int x, int z) const noexcept { return x >= 0 && x < grid.width && z >= 0 && z < grid.height; }

cell_key layer::key(int x, int z) const noexcept {
    return first_key + static_cast<cell_key>(z) * static_cast<cell_key>(grid.width) + static_cast<cell_key>(x);
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): X and Z follow the NavGrid coordinate order.
std::size_t layer::page_index(int x, int z) const noexcept {
    return static_cast<std::size_t>(z / page_side) * page_width + static_cast<std::size_t>(x / page_side);
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): X and Z follow the NavGrid coordinate order.
const page* layer::page_at(int x, int z) const noexcept {
    return contains(x, z) ? pages[page_index(x, z)].get() : nullptr;
}

cell_state layer::cell(int x, int z) const noexcept {
    const auto* cells = page_at(x, z);
    return cells ? cells->cells[page::offset(x, z)] : cell_state{};
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): X and Z follow the NavGrid coordinate order.
std::optional<direction> layer::unbounded_cell_of(float x, float z) const noexcept {
    const float dx = x - grid.origin_x;
    const float dz = z - grid.origin_z;
    const auto cx = floor_cell((dx * grid.cell_yaw_cosine + dz * grid.cell_yaw_sine) / grid.cell_size);
    const auto cz = floor_cell((-dx * grid.cell_yaw_sine + dz * grid.cell_yaw_cosine) / grid.cell_size);
    if (!cx || !cz)
        return std::nullopt;
    return direction{*cx, *cz};
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): X and Z follow the NavGrid coordinate order.
std::optional<direction> layer::cell_of(float x, float z) const noexcept {
    const auto cell = unbounded_cell_of(x, z);
    return cell && contains(cell->x, cell->z) ? cell : std::nullopt;
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): X and Z follow the NavGrid coordinate order.
direction layer::managed_cell_of(float x, float z) const noexcept {
    const auto local = to_local({x, z});
    return {managed_int(std::floor(local.x / grid.cell_size)), managed_int(std::floor(local.z / grid.cell_size))};
}

ground_point layer::to_local(ground_point world) const noexcept {
    const float dx = world.x - grid.origin_x;
    const float dz = world.z - grid.origin_z;
    return {dx * grid.cell_yaw_cosine + dz * grid.cell_yaw_sine, -dx * grid.cell_yaw_sine + dz * grid.cell_yaw_cosine};
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): X and Z follow the NavGrid coordinate order.
ground_point layer::center(int x, int z) const noexcept {
    const float dx = (static_cast<float>(x) + 0.5F) * grid.cell_size;
    const float dz = (static_cast<float>(z) + 0.5F) * grid.cell_size;
    return {grid.origin_x + dx * grid.cell_yaw_cosine - dz * grid.cell_yaw_sine,
            grid.origin_z + dx * grid.cell_yaw_sine + dz * grid.cell_yaw_cosine};
}

khaoz_nav_vector layer::feet(int x, int z) const noexcept { return feet(x, z, cell(x, z)); }

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): X and Z follow the NavGrid coordinate order.
khaoz_nav_vector layer::feet(int x, int z, const cell_state& state) const noexcept {
    const auto middle = center(x, z);
    const bool missing = std::isnan(state.resting) && !(keeps_nan_heights && state.clearance != 0);
    return {middle.x, missing ? 0.0F : state.resting, middle.z};
}

const layer* map::layer_at(int32_t index) const noexcept {
    return index >= 0 && static_cast<std::size_t>(index) < layers.size() ? &layers[static_cast<std::size_t>(index)]
                                                                         : nullptr;
}

cell_state map::cell(node at) const noexcept {
    const auto* grid = layer_at(at.layer);
    return grid ? grid->cell(at.x, at.z) : cell_state{};
}

std::span<const khaoz_nav_link> map::links(node at) const noexcept {
    const auto* grid = layer_at(at.layer);
    const auto* source = grid ? grid->page_at(at.x, at.z) : nullptr;
    return source ? source->links_at(page::offset(at.x, at.z)) : std::span<const khaoz_nav_link>{};
}

std::size_t map::storage_bytes() const noexcept {
    std::size_t bytes = sizeof(map) + sizeof(exclusion_cache) + bound->storage_bytes() + topology->storage_bytes() +
                        layers.capacity() * sizeof(layer) + columns.starts.capacity() * sizeof(uint32_t) +
                        columns.surfaces.capacity() * sizeof(khaoz_nav_surface);
    for (const auto& grid : layers) {
        bytes += grid.pages.capacity() * sizeof(std::unique_ptr<page>);
        for (const auto& entry : grid.pages)
            if (entry)
                bytes += sizeof(page) + entry->links.capacity() * sizeof(khaoz_nav_link) +
                         entry->groups.capacity() * sizeof(link_group);
    }
    return bytes;
}
} // namespace khaoz::worlddata::nav

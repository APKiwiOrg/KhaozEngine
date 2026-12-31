#include "sculpt.hpp"

#include "worlddata/store/document.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cstddef>
#include <map>

namespace khaoz::worlddata::terrain {

namespace {

struct sculpt_metadata final : block {
    float cell_size = 0.0f;
};

struct tile_block final : block {
    std::array<float, 1024> deltas{};
};

constexpr int32_t tile_size = 32;

struct cell_coord {
    int32_t x;
    int32_t z;
};

struct cell_axis {
    int32_t tile;
    std::size_t local;
};

cell_axis split_cell(int32_t cell) noexcept {
    // The managed floor-division offset wraps at int.MinValue in unchecked arithmetic.
    constexpr auto width = static_cast<uint32_t>(tile_size);
    const int32_t shifted = cell < 0 ? add_wrapping(cell, 0u - (width - 1u)) : cell;
    const int32_t tile = shifted / tile_size;
    const uint32_t local = static_cast<uint32_t>(cell) - static_cast<uint32_t>(tile) * width;
    return {tile, local};
}

const tile_block* find_tile(const version& snapshot, cell_axis x, cell_axis z) {
    return static_cast<const tile_block*>(snapshot.find(sculpt_tile_key({x.tile, z.tile})));
}

float cell_delta(const version& snapshot, cell_axis x, cell_axis z) {
    const auto* tile = find_tile(snapshot, x, z);
    return tile ? tile->deltas.at(z.local * tile_size + x.local) : 0.0f;
}

struct sculpt_cell {
    cell_coord lower;
    cell_axis x;
    cell_axis z;

    bool within_tile() const noexcept { return x.local < tile_size - 1 && z.local < tile_size - 1; }
    cell_axis next_x() const noexcept { return split_cell(add_wrapping(lower.x, 1u)); }
    cell_axis next_z() const noexcept { return split_cell(add_wrapping(lower.z, 1u)); }
};

point grid_position(point position, float cell_size) noexcept {
    return {position.x / cell_size, position.z / cell_size};
}

sculpt_cell cell_at(point grid) noexcept {
    const cell_coord lower{floor_to_int(grid.x), floor_to_int(grid.z)};
    return {lower, split_cell(lower.x), split_cell(lower.z)};
}

sculpt_corners cell_corners(const version& snapshot, const sculpt_cell& cell) {
    const auto x = cell.x;
    const auto z = cell.z;
    if (cell.within_tile()) {
        const auto* tile = find_tile(snapshot, x, z);
        if (!tile)
            return {};
        const auto base = z.local * tile_size + x.local;
        return {tile->deltas[base], tile->deltas[base + 1], tile->deltas[base + tile_size],
                tile->deltas[base + tile_size + 1]};
    }

    const auto next_x = cell.next_x();
    const auto next_z = cell.next_z();
    return {cell_delta(snapshot, x, z), cell_delta(snapshot, next_x, z), cell_delta(snapshot, x, next_z),
            cell_delta(snapshot, next_x, next_z)};
}

bool same_deltas(const tile_block& previous, const sculpt_tile& next) noexcept {
    const auto bits = [](float delta) { return std::bit_cast<uint32_t>(delta); };
    return std::ranges::equal(previous.deltas, next.deltas, {}, bits, bits);
}

using tile_edits = std::map<block_key, const sculpt_tile*>;

bool retains_sculpt(const version& snapshot, const tile_edits& edits) {
    constexpr auto tile = sculpt_tile_key({});
    const auto existing = snapshot.entries(tile).size();
    if (existing > edits.size())
        return true;
    const auto touched = std::ranges::count_if(edits, [&](const auto& edit) { return snapshot.find(edit.first); });
    return existing > static_cast<std::size_t>(touched);
}

} // namespace

void draft_sculpt(document& owner, const sculpt_patch& patch) {
    const auto previous = owner.lease_current();
    tile_edits edits;
    for (const auto& removed : patch.removals)
        edits.try_emplace(sculpt_tile_key(removed), nullptr);
    for (const auto& added : patch.upserts)
        edits.insert_or_assign(sculpt_tile_key({added.tile_x, added.tile_z}), &added);

    const auto* metadata = static_cast<const sculpt_metadata*>(previous->find(sculpt_metadata_key));
    const bool has_sculpt = !patch.upserts.empty() || (metadata && retains_sculpt(*previous, edits));
    if (has_sculpt) {
        if (!metadata || metadata->cell_size != patch.cell_size)
            owner.draft<sculpt_metadata>(sculpt_metadata_key, change_cause::edit).cell_size = patch.cell_size;
    } else if (metadata) {
        owner.remove(sculpt_metadata_key, change_cause::edit);
    }

    for (const auto& [key, added] : edits) {
        const auto* old_tile = static_cast<const tile_block*>(previous->find(key));
        if (!added) {
            if (old_tile)
                owner.remove(key, change_cause::edit);
        } else if (!old_tile || !same_deltas(*old_tile, *added)) {
            auto& draft = owner.draft<tile_block>(key, change_cause::edit);
            std::ranges::copy(added->deltas, draft.deltas.begin());
        }
    }
}

float sculpt_cell_size(const version& snapshot) {
    const auto* metadata = static_cast<const sculpt_metadata*>(snapshot.find(sculpt_metadata_key));
    return metadata ? metadata->cell_size : 0.0f;
}

std::array<block_key, 4> sculpt_input_tiles(point position, float cell_size) noexcept {
    const auto cell = cell_at(grid_position(position, cell_size));
    const auto first = sculpt_tile_key({cell.x.tile, cell.z.tile});
    if (cell.within_tile())
        return {first, first, first, first};

    const auto next_x = cell.next_x().tile;
    const auto next_z = cell.next_z().tile;
    return {first, sculpt_tile_key({next_x, cell.z.tile}), sculpt_tile_key({cell.x.tile, next_z}),
            sculpt_tile_key({next_x, next_z})};
}

float sample_sculpt(const fp::FpScope& scope, const version& snapshot, point position, float cell_size) {
    const auto grid = grid_position(position, cell_size);
    const auto cell = cell_at(grid);
    const point fraction{grid.x - static_cast<float>(cell.lower.x), grid.z - static_cast<float>(cell.lower.z)};
    return interpolate_sculpt(scope, fraction, cell_corners(snapshot, cell));
}

float interpolate_sculpt(const fp::FpScope&, point fraction, sculpt_corners corners) noexcept {
    const float top = corners.d00 + (corners.d10 - corners.d00) * fraction.x;
    const float bottom = corners.d01 + (corners.d11 - corners.d01) * fraction.x;
    return top + (bottom - top) * fraction.z;
}

} // namespace khaoz::worlddata::terrain

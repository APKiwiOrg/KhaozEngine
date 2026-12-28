#include "collision_map.hpp"

#include "product_read.hpp"

#include <algorithm>
#include <limits>
#include <set>
#include <stdexcept>
#include <utility>

namespace khaoz::worlddata::tiles {
namespace {

using flag_rows = std::vector<std::uint16_t>;

std::optional<khaoz_tiles_admission_reason> deny_writer(const version& current, std::uint64_t lineage,
                                                        const map_patch& patch) {
    const auto* state = admission_of(current);
    if (state ? state->family != family::map : current.generation() != 0)
        return KHAOZ_TILES_WRONG_FAMILY;
    const bool first = patch.lineage == 0 && patch.expected_base == 0;
    if (lineage == 0 || (state && state->lineage != lineage) || (!first && (!state || patch.lineage != lineage)))
        return KHAOZ_TILES_WRONG_LINEAGE;
    if (patch.expected_base != current.generation())
        return KHAOZ_TILES_STALE_BASE;
    return std::nullopt;
}

bool describes_one_map(const map_layout* held, const map_patch& patch) {
    if (patch.plane_count < 1 || (held && held->plane_count != patch.plane_count))
        return false;
    const auto region_tiles = static_cast<std::size_t>(patch.plane_count) * plane_tiles;
    std::set<block_key> stored, changed;
    if (held)
        for (const auto region : held->order)
            stored.insert(tile_key(flags_kind, region));
    for (const auto& row : patch.regions) {
        const auto key = tile_key(flags_kind, row.region);
        if (!changed.insert(key).second || (row.flags && row.flags->size() != region_tiles))
            return false;
        if (row.flags)
            stored.insert(key);
        else
            stored.erase(key);
    }
    // Each listed key takes one stored region, so nothing left over means the two match one to one.
    for (const auto region : patch.order)
        if (stored.erase(tile_key(flags_kind, region)) != 1)
            return false;
    return stored.empty();
}

template <class T> T& draft_part(document& owner, block_key key) {
    return owner.draft<tile_block<T>>(key, change_cause::edit).value;
}

bool draft_changes(document& owner, const version& current, std::uint64_t lineage, const map_patch& patch) {
    bool drafted = false;
    for (const auto& row : patch.regions) {
        const auto key = tile_key(flags_kind, row.region);
        const auto* stored = tile_part<flag_rows>(current, flags_kind, row.region);
        const bool unchanged = row.flags ? stored && std::ranges::equal(*stored, *row.flags) : !stored;
        if (unchanged)
            continue;
        if (row.flags)
            draft_part<flag_rows>(owner, key).assign(row.flags->begin(), row.flags->end());
        else
            owner.remove(key, change_cause::edit);
        drafted = true;
    }
    map_layout layout{patch.plane_count, {patch.order.begin(), patch.order.end()}};
    if (const auto* held = tile_part<map_layout>(current, map_kind); !held || *held != layout) {
        draft_part<map_layout>(owner, tile_key(map_kind)) = std::move(layout);
        drafted = true;
    }
    if (!admission_of(current)) {
        auto& state = draft_part<admission>(owner, tile_key(admission_kind));
        state.family = family::map;
        state.lineage = lineage;
        drafted = true;
    }
    return drafted;
}

} // namespace

khaoz_status apply_map_patch(document& owner, std::uint64_t lineage, const map_patch& patch,
                             khaoz_tiles_publication_info& info, refusal_detail& refusal) {
    info = {};
    refusal = {};
    if (owner.hidden_version_waits()) {
        refusal.admission_reason = KHAOZ_TILES_STALE_BASE;
        return KHAOZ_OK;
    }
    const auto current = owner.lease_current();
    refusal.admission_reason = deny_writer(*current, lineage, patch);
    if (refusal.admission_reason)
        return KHAOZ_OK;
    if (!describes_one_map(tile_part<map_layout>(*current, map_kind), patch))
        return KHAOZ_ERROR_INVALID_ARGUMENT;

    auto generation = current->generation();
    try {
        if (draft_changes(owner, *current, lineage, patch))
            generation = owner.publish()->generation();
    } catch (...) {
        owner.discard_drafts();
        throw;
    }
    info.lineage = lineage;
    info.generation = generation;
    return KHAOZ_OK;
}

admission_result admit_map(const version& snapshot, const khaoz_tiles_read_context& context) {
    const auto* state = admission_of(snapshot);
    admission_result result;
    if (!state || state->family != family::map) {
        result.reason = KHAOZ_TILES_WRONG_FAMILY;
    } else if (state->lineage != context.expected_lineage) {
        result.reason = KHAOZ_TILES_WRONG_LINEAGE;
    } else if (state->binding != context.expected_binding) {
        result.reason = KHAOZ_TILES_WRONG_BINDING;
    } else {
        result.value.generation = snapshot.generation();
        result.value.admitted = 1;
    }
    return result;
}

const std::vector<std::uint16_t>* collision_map_view::flags(region_coord region) const {
    return tile_part<flag_rows>(*snapshot, flags_kind, region);
}

collision_map_view map_view(const version& snapshot) {
    const auto* layout = tile_part<map_layout>(snapshot, map_kind);
    if (!layout)
        throw std::logic_error("A map view needs an admitted map version");
    return {&snapshot, layout->plane_count, layout->order};
}

std::optional<map_copy_sizes> copy_sizes(std::uint64_t region_count, std::int32_t plane_count) noexcept {
    constexpr std::uint64_t most = std::numeric_limits<std::uint32_t>::max();
    if (region_count > most)
        return std::nullopt;
    const auto planes = region_count * static_cast<std::uint32_t>(plane_count);
    if (planes > most / plane_tiles)
        return std::nullopt;
    return map_copy_sizes{static_cast<std::uint32_t>(region_count), static_cast<std::uint32_t>(planes * plane_tiles)};
}

std::uint16_t flags_at(const collision_map_view& map, tile_coord tile) {
    if (static_cast<std::uint32_t>(tile.plane) >= static_cast<std::uint32_t>(map.plane_count))
        return blocked_flags;
    const auto* rows = map.flags(region_of(tile.x, tile.z));
    if (!rows)
        return blocked_flags;
    return (*rows)[static_cast<std::size_t>(tile.plane) * plane_tiles + static_cast<std::size_t>(local_index(tile))];
}

} // namespace khaoz::worlddata::tiles

#include "map_tile_read.hpp"

#include "map_root.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <new>
#include <stdexcept>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

void normalize_sculpt(map_tile_lists& lists) {
    auto& rows = lists.sculpt;
    std::ranges::sort(rows, [](const map_tile_sculpt& a, const map_tile_sculpt& b) {
        if (a.coord != b.coord)
            return a.coord < b.coord;
        return a.delta_start > b.delta_start;
    });
    const auto duplicates = std::ranges::unique(rows, {}, &map_tile_sculpt::coord);
    if (duplicates.empty())
        return;
    rows.erase(duplicates.begin(), duplicates.end());

    constexpr auto delta_count = sculpt_tile_side * sculpt_tile_side;
    std::vector<float> kept;
    kept.reserve(rows.size() * delta_count);
    for (auto& row : rows) {
        const auto start = lists.deltas.begin() + static_cast<std::ptrdiff_t>(row.delta_start);
        row.delta_start = kept.size();
        kept.insert(kept.end(), start, start + delta_count);
    }
    lists.deltas = std::move(kept);
}

map_tile_lists read_lists(const map_root& root) {
    const fp::FpScope document_fp;
    value_reading reading{document_fp, {}};
    map_tile_reader result(reading, true);
    if (const auto placements = root.member("placements"))
        result.placements(*placements);
    if (const auto spawns = root.member("spawns"))
        result.spawns(*spawns);
    if (const auto players = root.member("playerSpawns"))
        result.player_spawns(*players);
    if (const auto overrides = root.member("terrainOverrides")) {
        overrides->for_each_member([&](const raw_text& raw, const json_value& field) {
            if (readable_text(raw) == "tiles")
                result.sculpt(field, true);
        });
    }
    normalize_sculpt(result.lists);
    return std::move(result.lists);
}

} // namespace

map_document_lists_result read_map_document_lists(const map_root& root) noexcept {
    try {
        return read_lists(root);
    } catch (const refusal_error& error) {
        return error.detail;
    } catch (const std::bad_alloc&) {
        return refusal(refusal_reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(refusal_reason::out_of_memory);
    }
}

} // namespace khaoz::worlddata::map

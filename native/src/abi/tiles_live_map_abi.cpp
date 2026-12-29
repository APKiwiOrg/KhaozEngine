#include "abi_guard.hpp"
#include "tiles_handles.hpp"
#include "tiles_outputs.hpp"
#include "worlddata/tiles/live_flags.hpp"
#include "worlddata/tiles/movement_rules.hpp"
#include "worldstore_tokens.hpp"

#include <algorithm>
#include <array>
#include <memory>
#include <stdexcept>
#include <vector>

namespace {

using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;

auto& live_maps() {
    static auto& table = *new token_table<live_map, token_kind::tile_live_map>;
    return table;
}

khaoz_status acquire_change(const khaoz_tiles_map_region_block& row, live_map_change& change) {
    change.region = {row.key.rx, row.key.rz};
    return row.block == 0 ? KHAOZ_OK : acquire_block(row.block, change.flags);
}

khaoz_status set_regions(live_map& map, std::span<const khaoz_tiles_map_region_block> regions) {
    if (regions.empty())
        return KHAOZ_OK;
    std::array<live_map_change, 1> single;
    std::vector<live_map_change> many;
    auto changes = std::span<live_map_change>(single);
    if (regions.size() != 1) {
        many.resize(regions.size());
        changes = many;
    }
    for (std::size_t i = 0; i < regions.size(); ++i)
        if (const auto status = acquire_change(regions[i], changes[i]); status != KHAOZ_OK)
            return status;
    try {
        map.set_regions(changes);
    } catch (const std::invalid_argument& error) {
        khaoz::abi::set_last_error(error.what());
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    }
    return KHAOZ_OK;
}

bool valid_question(const khaoz_tiles_move_question& question) noexcept {
    return question.size > 0 && question.kind <= KHAOZ_TILES_MOVE_STEP && question.direction < direction_count &&
           question.reserved[0] == 0 && question.reserved[1] == 0;
}

std::uint8_t answer_move(const live_map::reading& map, const khaoz_tiles_move_question& question) {
    const auto& [x, z, plane] = question.tile;
    const tile_coord tile{x, z, plane};
    const live_flag_plane flags(map, plane);
    const auto size = question.size;
    return static_cast<std::uint8_t>(question.kind == KHAOZ_TILES_MOVE_STAND
                                         ? stand_with(flags, tile, size)
                                         : step_with(flags, tile, crossings[question.direction], size));
}

} // namespace

khaoz_status khaoz::worlddata::tiles::acquire_live_map(khaoz_worldstore_token token, std::shared_ptr<live_map>& owner) {
    return live_maps().acquire(token, owner);
}

khaoz_status KHAOZ_CALL khaoz_tiles_map_create(int32_t plane_count, khaoz_worldstore_token* map, const void** view) {
    const bool map_cleared = clear_output(map, {output_range(view)});
    const bool view_cleared = clear_output(view, {output_range(map)});
    if (!map_cleared || !view_cleared || plane_count < 1)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    return khaoz::abi::guard([&] {
        const auto owner = std::make_shared<live_map>(plane_count);
        const auto status = live_maps().insert(owner, *map);
        if (status == KHAOZ_OK)
            *view = owner.get();
        return status;
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_map_release(khaoz_worldstore_token map) {
    return khaoz::abi::guard([&] {
        std::shared_ptr<live_map> owner;
        if (const auto status = acquire_live_map(map, owner); status != KHAOZ_OK)
            return status;
        if (const auto status = live_maps().erase(map); status != KHAOZ_OK)
            return status;
        owner->wait_for_readers();
        return static_cast<khaoz_status>(KHAOZ_OK);
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_map_set_regions(khaoz_worldstore_token map,
                                                    const khaoz_tiles_map_region_block* regions, uint32_t count) {
    if (!valid_span(regions, count))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    return khaoz::abi::guard([&] {
        std::shared_ptr<live_map> owner;
        if (const auto status = acquire_live_map(map, owner); status != KHAOZ_OK)
            return status;
        return set_regions(*owner, {regions, count});
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_map_can_move(const void* view, const khaoz_tiles_move_question* questions,
                                                 uint32_t count, uint8_t* answers) {
    const auto* map = static_cast<const live_map*>(view);
    const output_range request(questions, count), reply(answers, count), borrowed(map);
    if (!borrowed.valid || !request.valid || !reply.valid || request.intersects(reply) || reply.intersects(borrowed))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    const std::span rows(questions, count);
    if (!std::ranges::all_of(rows, valid_question))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (rows.empty())
        return KHAOZ_OK;
    return khaoz::abi::guard([&] {
        const live_map::reading hold(*map);
        for (std::size_t i = 0; i < rows.size(); ++i)
            answers[i] = answer_move(hold, rows[i]);
        return KHAOZ_OK;
    });
}

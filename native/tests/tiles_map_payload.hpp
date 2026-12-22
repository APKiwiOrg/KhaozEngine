#pragma once

#include "tiles_map_fixture.hpp"
#include "tiles_trace_rows.hpp"

#include <bit>
#include <cstddef>
#include <cstdint>
#include <optional>
#include <utility>
#include <vector>

namespace khaoz::worlddata::tiles::trace {

inline std::int32_t integer(row_reader& input) { return std::bit_cast<std::int32_t>(input.word()); }

inline tile_coord read_tile(row_reader& input) {
    const auto x = integer(input), z = integer(input);
    return {x, z, integer(input)};
}

inline std::vector<region_coord> read_regions(row_reader& input) {
    std::vector<region_coord> regions;
    for (auto count = input.word(); count != 0; --count) {
        const auto rx = integer(input);
        regions.push_back({rx, integer(input)});
    }
    return regions;
}

/// Reads one patch of the Collision family, whose payloads all end in a run of these.
inline test::map_input read_patch(row_reader& input, std::int32_t planes) {
    test::map_input patch{{}, {}, planes};
    for (const auto region : read_regions(input))
        patch.rows.push_back({region, std::nullopt});
    for (auto count = input.word(); count != 0; --count) {
        const auto rx = integer(input), rz = integer(input);
        test::flag_list flags(static_cast<std::size_t>(planes) * plane_tiles);
        for (auto writes = input.word(); writes != 0; --writes) {
            const auto index = input.word();
            flags.at(index) = static_cast<std::uint16_t>(input.word());
        }
        patch.rows.push_back({{rx, rz}, std::move(flags)});
    }
    patch.order = read_regions(input);
    return patch;
}

} // namespace khaoz::worlddata::tiles::trace

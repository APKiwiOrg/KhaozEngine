#pragma once

#include "worlddata/map/folder_digests.hpp"
#include "worlddata/map/folder_reading.hpp"
#include "worlddata/map/folder_scene_source.hpp"

#include <cstddef>
#include <cstdint>
#include <map>
#include <string>
#include <utility>

namespace khaoz::worlddata::map::test_folder {

/// What a window depends on, by x and z. A square that is not there is in it as well, when the window has looked there.
using squares_of_window = std::map<std::pair<std::int32_t, std::int32_t>, square_parts>;

inline squares_of_window squares_of(const folder_scene_source& window) {
    squares_of_window all;
    const auto add = [&](square_place square, square_parts parts) {
        auto& known = all[{square.x, square.z}];
        known = known | parts;
    };
    for (const auto& row : window.read_squares())
        add(row.place, row.parts);
    for (const auto& row : window.searched())
        for (auto z = row.window.first.z; z <= row.window.last.z; ++z)
            for (auto x = row.window.first.x; x <= row.window.last.x; ++x)
                add({x, z}, row.parts);
    return all;
}

/// The names of the kinds as the digests have them, with "reach" for what comes in from other squares.
inline std::string names_of(square_parts parts) {
    std::string names;
    for (std::size_t n = 0; n <= square_kind_names.size(); ++n)
        if (parts.has(static_cast<square_part>(n)))
            names.append(names.empty() ? "" : " ")
                .append(n < square_kind_names.size() ? square_kind_names[n] : "reach");
    return names;
}

} // namespace khaoz::worlddata::map::test_folder

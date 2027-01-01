#pragma once

#include "map_folder_copy.hpp"
#include "map_loose_pieces.hpp"

#include "worlddata/map/folder_writing.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <filesystem>
#include <map>
#include <memory>
#include <span>
#include <string>
#include <string_view>
#include <utility>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map::test_folder {

/// Writes the settings and the pieces of rows that MapFolderRows has made, in the place of all that was there. Lines of
/// another kind are left out.
inline void write_rows(const map_copy& folder, std::span<const std::string_view> lines) {
    std::map<place, square_rows> things;
    std::map<place, std::vector<std::string_view>> patches;
    std::string_view settings;
    for (const auto line : lines) {
        const auto cells = split(line, '\t');
        if (cells.front() == "settings") {
            settings = cells[1];
        } else if (cells.front() == "thing") {
            const auto list = std::ranges::find(thing_list_names, cells[3]);
            REQUIRE(list != thing_list_names.end());
            things[{number(cells[1]), number(cells[2])}]
                .things[static_cast<std::size_t>(list - thing_list_names.begin())]
                .push_back(cells[4]);
        } else if (cells.front() == "patch") {
            patches[{number(cells[1]), number(cells[2])}].push_back(cells[3]);
        }
    }
    for (const std::string_view old : {"pieces", "pages"}) {
        std::filesystem::remove_all(folder.path(old));
        std::filesystem::create_directory(folder.path(old));
    }
    const auto id = value_of(settings, "id");
    folder_budget budget;
    folder.write({"map.json", indented_form(settings)});
    for (const auto& [at, rows] : things)
        folder.write({folder_path({folder_kind::things, {at.first, at.second}}).value_or(""),
                      write_things({at.first, at.second}, id, 0, rows, budget)});
    for (const auto& [at, rows] : patches)
        folder.write({folder_path({folder_kind::ground, {at.first, at.second}}).value_or(""),
                      write_ground({at.first, at.second}, id, rows, budget)});
}

} // namespace khaoz::worlddata::map::test_folder

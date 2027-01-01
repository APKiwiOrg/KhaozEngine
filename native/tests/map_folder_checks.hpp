#pragma once

#include "map_folder_copy.hpp"

#include "worlddata/map/map_folder.hpp"

#include <doctest/doctest.h>

#include <optional>
#include <ostream>
#include <stdexcept>
#include <string_view>
#include <utility>
#include <variant>

namespace khaoz::worlddata::map {

/// Shows the words of the format in a failed check.
inline std::ostream& operator<<(std::ostream& out, folder_fault fault) { return out << fault_name(fault); }

namespace test_folder {

struct opened {
    folder_budget budget;
    folder_answer<map_folder> answer;

    explicit opened(std::string_view directory) : answer(map_folder::open(directory, budget)) {}
    explicit opened(const map_copy& copy) : opened(std::string_view(copy.place())) {}

    [[nodiscard]] const map_folder& map() const {
        const auto* found = std::get_if<map_folder>(&answer);
        REQUIRE(found != nullptr);
        return *found;
    }
    [[nodiscard]] map_folder& map() {
        auto* found = std::get_if<map_folder>(&answer);
        REQUIRE(found != nullptr);
        return *found;
    }
};

template <typename Value> const Value& given(const folder_answer<std::optional<Value>>& answer) {
    const auto* found = std::get_if<std::optional<Value>>(&answer);
    if (found == nullptr || !found->has_value())
        throw std::runtime_error("the page is not there");
    return **found;
}

/// The failure in an answer. Without one the test goes on, so that a table of changes names every one that is accepted.
template <typename Value> const folder_failure& refused(const folder_answer<Value>& answer) {
    static const folder_failure nothing{folder_fault::out_of_memory, {folder_kind::places, {-1, -1}}};
    const auto* found = std::get_if<folder_failure>(&answer);
    if (found == nullptr)
        FAIL_CHECK("nothing was refused");
    return found == nullptr ? nothing : *found;
}

/// Opens the map and reads the page or the piece with this name, as somebody who needs it does.
inline folder_failure first_failure(const map_copy& copy, std::string_view name) {
    const opened folder(copy);
    if (const auto* failure = std::get_if<folder_failure>(&folder.answer))
        return *failure;
    const auto& map = folder.map();
    folder_budget budget;
    if (name == "pages/models.jsonl")
        return refused(map.models(budget));
    if (name == "pages/ids_0.jsonl")
        return refused(map.ids(0, budget));
    if (name == "pages/numbers_0.jsonl")
        return refused(map.numbers_with(1, budget));
    for (const auto& region : map.start().regions) {
        if (name == folder_path({folder_kind::reach, region.place}))
            return refused(map.reach(region.place, budget));
        if (name == folder_path({folder_kind::places, region.place}))
            return refused(map.places(region.place, budget));
        const auto page = map.region(region.place, budget);
        if (name == folder_path({folder_kind::region, region.place}))
            return refused(page);
        for (const auto& square : given(page).squares)
            for (const auto& [kind, file] :
                 {std::pair{folder_kind::things, square.things}, {folder_kind::ground, square.ground}})
                if (file && name == folder_path({kind, square.place}))
                    return refused(map.read({kind, square.place}, *file, budget));
        for (const auto& plants : given(page).plants)
            if (const folder_file file{folder_kind::plants, region.place, plants.n}; name == folder_path(file))
                return refused(map.read(file, plants.file, budget));
    }
    FAIL("no page names this file");
    return {folder_fault::missing, {folder_kind::world}};
}

} // namespace test_folder

} // namespace khaoz::worlddata::map

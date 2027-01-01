#pragma once

#include "folder_budget.hpp"
#include "folder_name_pages.hpp"
#include "folder_page_sources.hpp"
#include "folder_pages.hpp"

#include <cstddef>
#include <cstdint>
#include <deque>
#include <optional>
#include <span>
#include <string>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

/// Where a name stands, and the part of it that says on which page of names it is.
struct home_row {
    id_entry entry;
    /// The first part, which all children of a building share, or the whole name.
    std::string_view group;
    bool from_building = false;
    /// The exact bytes of the patch key for a record of a patch, else nothing.
    std::string_view anchor{};
    /// The quoted id of the object whose model brings this floor, room or light, else nothing. Such a name is in no
    /// page, because it changes with the model and not with the map.
    std::string_view object{};
    /// The place in its list of the row that holds the name, for a record the place of its patch.
    std::size_t row = 0;
    /// The list of that row when a building or the model of an object brings the name, else nothing.
    std::optional<thing_list> bringer{};
    /// The exact bytes of the type of a record of a patch, else nothing.
    std::string_view type{};
};

/// Everything that has a name of its own, and all numbers, each in the order of the pages.
struct name_table {
    std::vector<home_row> ids;
    std::vector<number_entry> numbers;
    /// The names that no row holds.
    std::deque<std::string> texts;

    /// The home of a name by its kind and the exact bytes of the quoted text, kept ones too.
    [[nodiscard]] const id_entry* find(thing_kind kind, std::string_view id) const;
    [[nodiscard]] const home_row* home_for(thing_kind kind, std::string_view id) const;
    /// The home of a living name by its plain text.
    [[nodiscard]] const home_row* living(thing_kind kind, std::string_view name) const;
    /// The home of a living name that has an owner, by the exact bytes of the quoted text.
    [[nodiscard]] const id_entry* find_owned(thing_kind kind, std::string_view id) const;
    /// The home of a living thing that has a row of its own, which nothing out of a building or a model has.
    [[nodiscard]] const home_row* own_row(thing_kind kind, std::string_view id) const;
};

/// Throws folder_refused for a name or a number that is there twice, for a blank name of an object, a spawn or an area,
/// and for a number that its square has not given. The budget keeps the charge for the rows.
[[nodiscard]] name_table find_names(const map_pieces& pieces, const verified_assets& models, folder_budget& budget);
/// The names in the rows of each square, and in what these rows bring, that stand in another square. Throws
/// folder_refused for a row that names nothing living, and for a transform or an attachment whose owner stands in
/// another square. A transform rests when its owner has no row of its own, a transfer when nobody has its building, and
/// a name inside of a building or of a model may name nothing, as in format 9.
[[nodiscard]] std::vector<name_entry> find_references(const map_pieces& pieces, const name_table& names,
                                                      const page_sources& sources, folder_budget& budget);

} // namespace khaoz::worlddata::map

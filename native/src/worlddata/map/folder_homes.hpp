#pragma once

#include "folder_budget.hpp"
#include "folder_name_pages.hpp"
#include "folder_page_sources.hpp"
#include "folder_pages.hpp"

#include <cstdint>
#include <span>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

/// Where a name stands, and the part of it that says on which page of names it is.
struct home_row {
    id_entry entry;
    /// The first part, which all children of a building share, or the whole name.
    std::string_view group;
    bool from_building = false;
};

/// Everything that has a name of its own, and all numbers, each in the order of the pages.
struct name_table {
    std::vector<home_row> ids;
    std::vector<number_entry> numbers;

    /// The home of a name by its kind and the exact bytes of the quoted text, kept ones too.
    [[nodiscard]] const id_entry* find(thing_kind kind, std::string_view id) const;
    [[nodiscard]] const id_entry* find_owned(thing_kind kind, std::string_view id) const;

  private:
    [[nodiscard]] const home_row* home_for(thing_kind kind, std::string_view id) const;
};

/// Throws folder_refused for a name or a number that is there twice, and for a number that its square has not given.
/// The budget keeps the charge for the rows.
[[nodiscard]] name_table find_names(const map_pieces& pieces, folder_budget& budget);
/// The names in the rows of each square that stand in another one. Throws folder_refused for a name of nothing that
/// lives.
[[nodiscard]] std::vector<name_entry> find_references(const map_pieces& pieces, const name_table& names,
                                                      folder_budget& budget);

} // namespace khaoz::worlddata::map

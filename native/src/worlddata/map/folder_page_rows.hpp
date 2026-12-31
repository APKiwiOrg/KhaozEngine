#pragma once

#include "folder_budget.hpp"
#include "folder_cells.hpp"
#include "folder_pages.hpp"

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

/// Charges room for the rows of a page, then takes it at once.
template <typename Row>
void make_room(std::vector<Row>& rows, std::uint64_t count, const folder_lines& lines, folder_budget& budget) {
    if (!budget.charge(count * sizeof(Row)))
        lines.refuse(folder_fault::over_budget, 1);
    rows.reserve(count);
}

template <typename Row> [[nodiscard]] std::uint64_t bytes_of(const std::vector<Row>& rows) noexcept {
    return rows.capacity() * sizeof(Row);
}

[[nodiscard]] inline square_place place_of(const folder_cells& cells, std::string_view x, std::string_view z) {
    return {cells.coordinate(x), cells.coordinate(z)};
}

[[nodiscard]] inline thing_kind kind_of(const folder_cells& cells, std::string_view quoted) {
    const auto found = std::ranges::find(thing_kind_names, canonical_inside(cells.text(quoted)));
    cells.require(found != thing_kind_names.end());
    return static_cast<thing_kind>(found - thing_kind_names.begin());
}

} // namespace khaoz::worlddata::map

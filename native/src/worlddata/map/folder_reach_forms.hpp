#pragma once

#include "folder_back_entry.hpp"
#include "folder_plant_geometry.hpp"

#include <string>
#include <string_view>

namespace khaoz::worlddata::map {

class folder_budget;
class folder_cells;

/// Reads one new reach row. The caller owns the bytes and the page order.
[[nodiscard]] plant_entry read_plant_reach(const fp::FpScope& scope, const folder_cells& cells, std::string_view text,
                                           folder_budget& budget);
[[nodiscard]] back_entry read_back_reach(const folder_cells& cells, std::string_view text);

/// Appends one row. The caller reserves its charged text before writing.
void append_plant_reach(const fp::FpScope& scope, std::string& text, const plant_entry& row);
void append_back_reach(const fp::FpScope& scope, std::string& text, const back_entry& row);

} // namespace khaoz::worlddata::map

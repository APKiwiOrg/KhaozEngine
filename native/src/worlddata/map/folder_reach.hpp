#pragma once

#include "folder_budget.hpp"
#include "folder_page_sources.hpp"
#include "folder_pages.hpp"
#include "folder_wide_records.hpp"

#include <deque>
#include <string>
#include <vector>

namespace khaoz::fp {
class FpScope;
}

namespace khaoz::worlddata::map {

/// Every thing that reaches into another square, in the order of the pages.
struct reach_rows {
    std::vector<reach_entry> rows;
    /// The texts of the anchors.
    std::deque<std::string> texts;
    std::vector<wide_record> wide;
};

/// The budget keeps the charge for the rows. Throws folder_refused at the row that is wrong.
[[nodiscard]] reach_rows find_reach(const fp::FpScope& scope, const map_pieces& pieces, const page_sources& sources,
                                    folder_buildings& buildings, folder_budget& budget,
                                    folder_reach_sources* extra = nullptr);

} // namespace khaoz::worlddata::map

#pragma once

#include "folder_answers.hpp"
#include "folder_budget.hpp"
#include "folder_page_sources.hpp"
#include "folder_wide_records.hpp"

#include <memory>
#include <optional>
#include <string>
#include <vector>

namespace khaoz::worlddata::map {

struct written_file {
    folder_file name;
    std::string text;
};

struct written_pages {
    std::vector<written_file> files;
    std::optional<plant_fanout> largest_fanout;
    std::optional<plant_rule_work> largest_rule_work;
    /// The records that whoever saves the map should hear of, in the order of their squares.
    std::vector<wide_record> wide_records;
};

/// Makes every page of a map from its pieces, the start page last. The squares are sorted by z and then x, the plants
/// by region and then layer. Nothing is written to a disk. The budget keeps the charge for the texts. Without models it
/// answers missing_target for their page.
[[nodiscard]] folder_answer<std::vector<written_file>>
write_pages(const map_pieces& pieces, std::shared_ptr<const verified_assets> models, folder_budget& budget) noexcept;

[[nodiscard]] folder_answer<written_pages> write_pages_with_report(const map_pieces& pieces,
                                                                   std::shared_ptr<const verified_assets> models,
                                                                   folder_budget& budget) noexcept;

} // namespace khaoz::worlddata::map

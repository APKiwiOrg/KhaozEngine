#pragma once

#include "folder_page_set.hpp"
#include "refusal.hpp"
#include "surface_pages.hpp"

#include <cstdint>
#include <memory>
#include <optional>
#include <string>
#include <string_view>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

class open_map;

enum class convert_fault : std::uint8_t {
    old_height_field,
    unsafe_asset_path,
    old_mark_too_high,
    duplicate_name,
    duplicate_number,
    missing_target,
    missing_outline_patch,
    square_out_of_range,
    over_limit,
    unreadable_source,
    over_budget,
    out_of_memory,
    plant_fanout,
    plant_rule_work
};

struct convert_failure {
    convert_fault fault;
    refusal_text kind;
    refusal_text subject;
    std::optional<square_place> square{};
    std::optional<folder_failure> writer{};

    [[nodiscard]] std::string_view name() const noexcept { return subject.view(); }
};

struct footprint_move {
    std::string id;
    surface_page_key from;
    surface_page_key to;
};

struct converted_folder {
    std::vector<written_file> files;
    std::vector<footprint_move> moved_footprints;
    std::optional<plant_fanout> largest_fanout{};
    std::optional<plant_rule_work> largest_rule_work{};
};

using convert_answer = std::variant<converted_folder, convert_failure>;

/// Converts one pinned format 9 map, with its checked assets, into all files of format 10 in memory.
[[nodiscard]] convert_answer convert_folder(const open_map& source, std::shared_ptr<const verified_assets> models,
                                            folder_budget& budget) noexcept;

} // namespace khaoz::worlddata::map

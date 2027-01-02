#pragma once

#include "folder_check.hpp"
#include "folder_page_set.hpp"
#include "refusal.hpp"
#include "surface_pages.hpp"

#include <chrono>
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
    /// An attachment does not hold the outline that its map has, so no new pin can be made for it.
    broken_attachment,
    square_out_of_range,
    over_limit,
    unreadable_source,
    over_budget,
    out_of_memory,
    plant_fanout,
    plant_rule_work,
    /// The finished map does not open as a whole, or it is not the map that went in.
    self_check,
    /// A floor states another digest than its patches have, so its rows were changed without a save. A save of C#
    /// writes the digest anew.
    changed_floor
};

struct changed_floor {
    std::string id;
    std::string stated;
    /// The digest of the floor with its patches, empty when none can be made.
    std::string actual;
};

struct convert_failure {
    convert_fault fault;
    refusal_text kind;
    refusal_text subject;
    std::optional<square_place> square{};
    std::optional<folder_failure> writer{};
    std::optional<check_target> target{};
    /// Why a whole map does not open, the old one or the new one.
    std::optional<refusal_reason> reason{};
    /// What format 9 itself says about an old map that it does not read, with the limit when one was reached.
    std::shared_ptr<const refusal> cause{};
    /// The row of a page that is not as the old map asks for it.
    std::optional<link_gap> gap{};
    /// Every name in the map that nobody has, when one of them is the reason.
    std::shared_ptr<const missing_names> missing{};
    /// Every floor with another digest than its patches have, also when a missing name is the reason.
    std::shared_ptr<const std::vector<changed_floor>> floors{};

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
    /// The files in the folder `tiles` of the old map that it does not name, by their paths. What stands in them is not
    /// in the new map. Nothing for a map in one file, or when the folder does not give its list.
    std::optional<std::vector<std::string>> unnamed_files{};
    /// The names inside buildings and objects that nobody has. Format 9 allows them.
    std::vector<missing_count> missing;
    resting_rows resting;
    std::optional<plant_fanout> largest_fanout{};
    std::optional<plant_rule_work> largest_rule_work{};
    /// What the finished map was compared by with the old one. Without it nothing was compared.
    std::optional<check_report> checked{};
    std::chrono::nanoseconds write_time{};
    std::chrono::nanoseconds check_time{};
};

/// The finished map is the same as the old one, but the check of some rooms of the old one reached a limit. `checked`
/// says how many. A room among them can lie outside of its parent, so the caller has to say it and to decide.
struct converted_with_unchecked_rooms {
    converted_folder folder;
};

using convert_answer = std::variant<converted_folder, convert_failure, converted_with_unchecked_rooms>;

enum class convert_work : std::uint8_t {
    write_and_check,
    /// For a caller that measures the two parts apart. The result says that nothing was compared.
    write_only
};

/// Converts one pinned format 9 map, with its checked assets, into all files of format 10 in memory. It gives them only
/// after the finished map opened as a whole and resolved to the same things as the old one.
/// The caller opens the map in C# first: `MapDocumentValidator` refuses maps that the reader here accepts.
[[nodiscard]] convert_answer convert_folder(const open_map& source,
                                            const std::shared_ptr<const verified_assets>& models, folder_budget& budget,
                                            convert_work work = convert_work::write_and_check) noexcept;

} // namespace khaoz::worlddata::map

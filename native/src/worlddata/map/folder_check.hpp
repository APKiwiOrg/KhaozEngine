#pragma once

#include "folder_page_set.hpp"
#include "refusal.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <memory>
#include <optional>
#include <span>
#include <string_view>
#include <variant>

namespace khaoz::worlddata::map {

class map_lease;
class verified_assets;

/// What a converted map is compared by. The first ones are rows that people wrote, the last ones what they add up to.
enum class check_kind : std::uint8_t {
    settings,
    medium,
    plant_layer,
    area,
    placement,
    instance,
    transfer,
    attachment,
    transform,
    light,
    marker,
    spawn,
    player_spawn,
    roof,
    roof_link,
    roof_group,
    storey,
    surface,
    water,
    plant_owner,
    plant_mask,
    plant_chunk,
    patch,
    record,
    number,
    object,
    seat,
    floor,
    roof_plan,
    paint
};
inline constexpr std::array<std::string_view, 30> check_kind_names{
    "settings",  "medium",  "plantLayer", "area",       "placement",   "instance",   "transfer", "attachment",
    "transform", "light",   "marker",     "spawn",      "playerSpawn", "roof",       "roofLink", "roofGroup",
    "storey",    "surface", "water",      "plantOwner", "plantMask",   "plantChunk", "patch",    "record",
    "number",    "object",  "seat",       "floor",      "roofPlan",    "paint"};

struct check_count {
    std::uint64_t equal = 0;
    /// Different in a way that the change of format brings and that is agreed.
    std::uint64_t approved = 0;
    std::uint64_t different = 0;

    bool operator==(const check_count&) const = default;
};

/// How many facts of each kind both formats give. The use of the pages by a window is not part of it.
struct check_report {
    std::array<check_count, check_kind_names.size()> kinds{};

    [[nodiscard]] const check_count& of(check_kind kind) const noexcept {
        return kinds[static_cast<std::size_t>(kind)];
    }
    [[nodiscard]] check_count sum() const noexcept;
};

struct check_failure {
    /// Format 9 itself does not open the old map as a whole, so there is nothing to compare with.
    bool source;
    refusal_text kind;
    refusal_text name;
    std::optional<square_place> square{};
    /// Why the whole map does not open.
    std::optional<refusal_reason> reason{};
    /// The file of the new map that its reader refuses.
    std::optional<folder_failure> file{};
    check_report report{};
};

using check_answer = std::variant<check_report, check_failure>;

/// Opens the finished files as one whole map with the code of a reader, resolves it and the old map, and compares both.
/// It takes nothing from the converter but the files. The budget keeps no charge. Lack of memory and of room is thrown.
[[nodiscard]] check_answer check_folder(std::shared_ptr<const map_lease> source, std::span<const written_file> files,
                                        const std::shared_ptr<const verified_assets>& models, folder_budget& budget);

} // namespace khaoz::worlddata::map

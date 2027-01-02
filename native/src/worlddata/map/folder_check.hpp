#pragma once

#include "folder_page_set.hpp"
#include "refusal.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <memory>
#include <optional>
#include <span>
#include <string>
#include <string_view>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

class map_lease;
class open_map;
class verified_assets;
struct map_links;

/// What a converted map is compared by. First the rows that people wrote, then what they add up to, and last what a
/// window finds by the pages.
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
    /// The square of a row, or that it stands in map.json.
    square,
    /// A row of a page of ids.
    id,
    /// A row of a page of places.
    place,
    object,
    seat,
    floor,
    roof_plan,
    paint,
    link,
    back_link,
    box,
    /// The rectangle of plants that an owner in another square clears.
    plant_reach,
    /// The model of an object or the file of a building, on the page of the models and for a row that asks for one that
    /// is not there.
    asset,
    prefab,
    /// The entry of a square on the page of its region.
    region,
    /// The file of a material, for a layer of plants that asks for one that is not there.
    material,
    /// The file that gives a model its lights or its floors, for an attachment that asks for one that is not there.
    resource
};
inline constexpr std::array<std::string_view, 42> check_kind_names{
    "settings",   "medium",     "plantLayer", "area",     "placement", "instance",    "transfer",
    "attachment", "transform",  "light",      "marker",   "spawn",     "playerSpawn", "roof",
    "roofLink",   "roofGroup",  "storey",     "surface",  "water",     "plantOwner",  "plantMask",
    "plantChunk", "patch",      "record",     "number",   "square",    "id",          "place",
    "object",     "seat",       "floor",      "roofPlan", "paint",     "link",        "backLink",
    "box",        "plantReach", "asset",      "prefab",   "region",    "material",    "resource"};
[[nodiscard]] constexpr std::string_view name_of(check_kind kind) noexcept {
    return check_kind_names[static_cast<std::size_t>(kind)];
}
/// Whether the models that the caller gives have things of this kind, and not the map. When one of them is missing, the
/// set of models may be incomplete.
[[nodiscard]] constexpr bool from_models(check_kind kind) noexcept {
    return kind == check_kind::asset || kind == check_kind::prefab || kind == check_kind::material ||
           kind == check_kind::resource;
}

struct check_count {
    std::uint64_t equal = 0;
    /// Different in a way that the change of format brings and that is agreed.
    std::uint64_t approved = 0;
    std::uint64_t different = 0;

    bool operator==(const check_count&) const = default;
};

/// The thing that a row names.
struct check_target {
    refusal_text kind;
    refusal_text name;
};

/// A name that nobody has, with the row that holds it.
struct missing_name {
    check_kind row;
    std::string name;
    check_kind target;
    std::string target_name;
    /// Where the row stands, when it has a place without the target.
    std::optional<square_place> square{};
};

struct missing_count {
    check_kind row;
    check_kind target;
    /// In a building or in an object, where format 9 allows it.
    bool inside;
    std::uint64_t number;
};

/// All names of a map without a target. Those inside a building or an object are counted and not refused.
struct missing_names {
    /// How many a message shows.
    static constexpr std::size_t shown = 100;

    std::vector<missing_count> kinds;
    /// Every refused one.
    std::vector<missing_name> names;
    /// Names of things that a model may bring, in a map that format 9 cannot capture. Nobody can tell here whether
    /// they lead somewhere.
    std::uint64_t undecided = 0;
};

/// Rows that do nothing in format 9. They are carried over and not counted as equal things.
struct resting_rows {
    /// Transforms whose owner comes out of a building or a model.
    std::uint64_t transforms_inside = 0;
    std::uint64_t transforms_without_owner = 0;
    std::uint64_t transfers_without_building = 0;
    /// Roofs of objects that are gone and whose names a building or a transfer keeps.
    std::uint64_t roofs_without_object = 0;
};

/// What a reader of the pages does to follow each name. Every name is in one of these numbers.
struct name_ways {
    std::uint64_t in_the_square = 0;
    /// A `ref` row leads there.
    std::uint64_t by_row = 0;
    /// The floor of the anchor leads there.
    std::uint64_t by_anchor = 0;
    /// What it means stands in `map.json`.
    std::uint64_t in_settings = 0;
    /// Nobody has it, and format 9 opens the map all the same.
    std::uint64_t nowhere = 0;

    [[nodiscard]] std::uint64_t sum() const noexcept {
        return in_the_square + by_row + by_anchor + in_settings + nowhere;
    }
};

/// Digests that format 9 states and never compares, so a wrong one stops nothing.
struct pin_count {
    std::uint64_t right = 0;
    std::uint64_t wrong = 0;
    /// The map itself has nothing under that name, so nobody can tell.
    std::uint64_t unknown = 0;

    bool operator==(const pin_count&) const = default;
};

/// How many facts of each kind both formats give.
struct check_report {
    std::array<check_count, check_kind_names.size()> kinds{};
    /// The names in all rows, by the kind of what they name.
    std::array<std::uint64_t, check_kind_names.size()> links{};
    /// The same names, held against those that the capture of format 9 follows. Approved is a name that it does not
    /// follow and has a reason for.
    check_count names{};
    name_ways ways{};
    /// The digests in the transforms of the old map, each of the thing that it moves.
    pin_count transform_pins{};
    /// The digests of model files in the attachments of the old map that are in use. A file that is not there is a
    /// missing name.
    pin_count attachment_pins{};
    /// The rooms of the old map with an outline of their own that lie as they have to.
    std::uint64_t right_rooms = 0;
    /// Those of which nobody knows it, because the check of their group reached a limit.
    std::uint64_t unchecked_rooms = 0;

    [[nodiscard]] const check_count& of(check_kind kind) const noexcept {
        return kinds[static_cast<std::size_t>(kind)];
    }
    [[nodiscard]] check_count sum() const noexcept;
};

enum class row_fault : std::uint8_t {
    /// One of the two maps has the thing itself and the other one has not. Such a gap has no squares.
    lost_thing,
    new_thing,
    missing,
    /// Nothing in the map asks for the row, or it leads to another square or patch than the thing has, or it has the
    /// mark of a turned floor in the wrong place.
    spare,
    /// The right row with another box than the format text gives the thing, by whole centimetres.
    other_box
};

/// A row of a page that is not as the map asks for it.
struct link_gap {
    /// `link`, `back_link` or `box`, or the kind of the thing itself.
    check_kind row;
    row_fault fault;
    /// Who holds the name, or the thing that has the box. A `link` row that is too much does not say it.
    std::optional<check_kind> holder;
    std::string holder_name;
    /// What the name means. A box has none.
    std::optional<check_kind> target;
    std::string target_name;
    /// The square of the page row, and the other square that it leads to.
    square_place square;
    square_place other_square;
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
    /// What the thing names, when a page does not lead there.
    std::optional<check_target> target{};
    check_report report{};
    std::optional<link_gap> gap{};
    /// The whole refusal behind the reason.
    std::shared_ptr<const refusal> cause{};
};

/// Both maps are the same, but the check of some rooms reached a limit. The report says how many, and a room among them
/// can lie outside of its parent. Nobody may call such a map checked.
struct rooms_not_checked {
    check_report report;
};

using check_answer = std::variant<check_report, check_failure, rooms_not_checked>;

/// What a refusal of format 9 is about.
[[nodiscard]] refusal_text check_subject(const refusal& error);

/// Opens the finished files as one whole map with the code of a reader, resolves it and the old map, and compares
/// both. It takes nothing from the converter but the files. The budget keeps no charge. Lack of memory and of room
/// is thrown. The time grows with the square of the patches when the outlines of one floor share one room.
/// A room of the old map that lies outside of its parent, or that shares a place with another one, makes it no source.
[[nodiscard]] check_answer check_folder(std::shared_ptr<const map_lease> source, const map_links& links,
                                        std::span<const written_file> files,
                                        const std::shared_ptr<const verified_assets>& models, folder_budget& budget);

/// The part of check_folder for the squares, the names and the boxes, without the rows themselves and without a
/// resolution of either map. Both maps are in memory. A map with a name that nobody has is no source.
[[nodiscard]] check_answer check_folder_links(const open_map& source, std::span<const written_file> files,
                                              const std::shared_ptr<const verified_assets>& models,
                                              folder_budget& budget);

} // namespace khaoz::worlddata::map

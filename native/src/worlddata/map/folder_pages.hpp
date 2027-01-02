#pragma once

#include "folder_back_entry.hpp"
#include "folder_plant_geometry.hpp"

#include "folder_budget.hpp"
#include "folder_lines.hpp"
#include "folder_source.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <optional>
#include <span>
#include <string>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

using short_digest = std::array<std::byte, 16>;

/// What has a name of its own in a map, in the order of the pages.
enum class thing_kind : std::uint8_t {
    instance,
    light,
    marker,
    medium,
    placement,
    player_spawn,
    record,
    roof_group,
    roof_link,
    spawn,
    storey,
    surface,
    water
};
inline constexpr std::array<std::string_view, 13> thing_kind_names{
    "instance",  "light",    "marker", "medium", "placement", "playerSpawn", "record",
    "roofGroup", "roofLink", "spawn",  "storey", "surface",   "water"};

/// One region on the start page.
struct region_entry {
    square_place place;
    std::optional<digest256> digest;
    std::optional<file_ref> region;
    std::optional<file_ref> reach;
    std::optional<file_ref> places;
    std::optional<file_ref> numbers;
};

struct numbered_file {
    std::int64_t n;
    file_ref file;
};

/// The start page.
struct start_page {
    /// The hash of the page is the revision of the map.
    file_ref revision;
    /// The exact bytes of the quoted id.
    std::string map_id;
    file_ref settings;
    std::optional<file_ref> models;
    std::int32_t id_buckets;
    std::vector<region_entry> regions;
    std::vector<numbered_file> ids;
    std::vector<numbered_file> numbers;

    [[nodiscard]] const region_entry* region(square_place place) const noexcept;
    [[nodiscard]] std::uint64_t retained_bytes() const noexcept;
};

struct square_entry {
    square_place place;
    std::optional<file_ref> things;
    std::optional<file_ref> ground;
    std::array<std::optional<short_digest>, 9> digests;
    std::optional<short_digest> reach;
};

struct region_page {
    std::vector<square_entry> squares;
    std::vector<numbered_file> plants;

    [[nodiscard]] const square_entry* square(square_place place) const noexcept;
    [[nodiscard]] std::uint64_t retained_bytes() const noexcept;
};

/// A thing of another square that reaches into this one. Its texts are the exact bytes of the page.
struct reach_entry {
    square_place square;
    square_place owner;
    /// The lower and the upper corner in whole centimetres.
    std::array<std::int64_t, 4> box;
    std::string_view id;
    /// Surface and slot of a patch or a record, else null.
    std::string_view anchor;
    short_digest digest;
    thing_kind kind;
    /// A patch is no kind of its own for names, so it carries its surface here.
    bool patch;
    /// A turned floor, or paint that is turned or lies on a turned floor. Only such a row stands in the square of its
    /// owner too.
    bool turned;
};

/// The square in which a name stands that a row of this square uses.
struct name_entry {
    square_place square;
    square_place owner;
    std::string_view id;
    thing_kind kind;
};

/// Whether a row stands before another one on its page.
[[nodiscard]] bool page_before(const reach_entry& a, const reach_entry& b);
[[nodiscard]] bool page_before(const name_entry& a, const name_entry& b);

struct reach_page {
    folder_bytes file;
    std::vector<reach_entry> things;
    std::vector<name_entry> names;
    std::vector<plant_entry> plants;
    std::vector<back_entry> backs;

    [[nodiscard]] std::span<const reach_entry> things_of(square_place square) const noexcept;
    [[nodiscard]] std::span<const name_entry> names_of(square_place square) const noexcept;
    [[nodiscard]] std::span<const plant_entry> plants_of(square_place square) const noexcept;
    [[nodiscard]] std::span<const back_entry> backs_of(square_place square) const noexcept;
    [[nodiscard]] std::uint64_t retained_bytes() const noexcept;
};

struct model_entry {
    std::string_view id;
    short_digest boxes;
    short_digest solid;
    bool prefab;
};

struct models_page {
    folder_bytes file;
    std::vector<model_entry> models;

    [[nodiscard]] std::uint64_t retained_bytes() const noexcept;
};

/// Each checks the whole file and throws folder_refused. The bytes of the file are charged already, and the rows are
/// charged before memory is taken for them.
[[nodiscard]] start_page read_start_page(const folder_bytes& file, folder_budget& budget);
[[nodiscard]] region_page read_region_page(const folder_bytes& file, square_place region, std::string_view map_id,
                                           folder_budget& budget);
[[nodiscard]] reach_page read_reach_page(folder_bytes file, square_place region, std::string_view map_id,
                                         folder_budget& budget);
[[nodiscard]] models_page read_models_page(folder_bytes file, std::string_view map_id, folder_budget& budget);

} // namespace khaoz::worlddata::map

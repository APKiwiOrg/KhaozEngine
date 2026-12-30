#pragma once

#include "folder_budget.hpp"
#include "folder_pages.hpp"
#include "folder_source.hpp"

#include <array>
#include <cstdint>
#include <optional>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

enum class place_kind : std::uint8_t { area, marker, player_spawn, spawn };
inline constexpr std::array<std::string_view, 4> place_kind_names{"area", "marker", "playerSpawn", "spawn"};

/// Something in a square that people know by name. Its texts are the exact bytes of the page with their quotes.
struct place_entry {
    struct point {
        double x;
        /// Nothing for a place on whatever is under it.
        std::optional<double> y;
        double z;
    };

    square_place square;
    place_kind kind;
    bool enabled;
    std::string_view id;
    std::string_view name;
    std::string_view role;
    std::optional<std::string_view> archetype;
    /// Nothing for an area, which has only its square.
    std::optional<point> at;
};

/// Whether a row stands before another one on its page.
[[nodiscard]] bool page_before(const place_entry& a, const place_entry& b);

struct places_page {
    folder_bytes file;
    std::vector<place_entry> places;

    [[nodiscard]] std::uint64_t retained_bytes() const noexcept;
};

/// Where something stands that has a name of its own. A kept name belongs to nothing that lives, and no new thing may
/// take it.
struct id_entry {
    std::string_view id;
    square_place square;
    thing_kind kind;
    bool kept;
};

struct ids_page {
    folder_bytes file;
    std::vector<id_entry> ids;

    [[nodiscard]] std::uint64_t retained_bytes() const noexcept;
};

struct number_entry {
    std::int64_t number;
    std::string_view id;
    square_place square;
    thing_kind kind;
    bool kept;
};

struct numbers_page {
    folder_bytes file;
    std::vector<number_entry> numbers;

    [[nodiscard]] const number_entry* find(std::int64_t number) const noexcept;
    [[nodiscard]] std::uint64_t retained_bytes() const noexcept;
};

/// Each checks the whole file and throws folder_refused, as the functions of folder_pages.hpp do.
[[nodiscard]] places_page read_places_page(folder_bytes file, square_place region, std::string_view map_id,
                                           folder_budget& budget);
[[nodiscard]] ids_page read_ids_page(folder_bytes file, std::int32_t n, std::string_view map_id, folder_budget& budget);
/// The name of the file says which numbers may stand in it.
[[nodiscard]] numbers_page read_numbers_page(folder_bytes file, const folder_file& name, std::string_view map_id,
                                             folder_budget& budget);

/// The page for names that begin with this group: the text before a slash, or a whole name. It is plain UTF-8.
[[nodiscard]] std::int32_t id_bucket_of(std::string_view group, std::int32_t buckets);
/// The pages that can hold a name, the most likely one first. The name is plain UTF-8.
[[nodiscard]] std::vector<std::int32_t> id_buckets_of(std::string_view name, std::int32_t buckets);

} // namespace khaoz::worlddata::map

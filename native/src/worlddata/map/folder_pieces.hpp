#pragma once

#include "folder_budget.hpp"
#include "folder_lines.hpp"
#include "folder_names.hpp"
#include "folder_row_form.hpp"
#include "folder_rows.hpp"
#include "folder_settings.hpp"
#include "folder_source.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <span>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

/// A row of water is no longer than this, because its shape makes work for every query.
inline constexpr std::size_t max_water_row_bytes = 65'536;

/// A number that a row of a square holds. A kept one belongs to nothing that lives, and no other name may take it.
struct held_number {
    std::int64_t number;
    /// The exact bytes of the quoted name that has it.
    std::string_view name;
    std::uint64_t line;
    bool kept;
};

/// The objects, buildings, water, lights and markers of one square. Every row is the exact bytes of its line.
struct things_piece {
    folder_bytes file;
    /// The highest count that the square has given.
    std::int32_t mark = 0;
    /// All rows in the order of the file, and where each list starts. The last start is the end of the last list.
    std::vector<std::string_view> rows;
    std::array<std::uint32_t, thing_list_names.size() + 1> starts{};
    std::vector<held_number> numbers;

    [[nodiscard]] std::span<const std::string_view> of(thing_list list) const noexcept {
        const auto at = static_cast<std::size_t>(list);
        return std::span(rows).subspan(starts[at], starts[at + 1] - starts[at]);
    }
    [[nodiscard]] std::uint64_t retained_bytes() const noexcept;
};

struct ground_piece {
    folder_bytes file;
    /// The patches by surface, slot z and slot x.
    std::vector<std::string_view> patches;

    [[nodiscard]] std::uint64_t retained_bytes() const noexcept;
};

struct plant_row {
    std::int32_t x;
    std::int32_t z;
    /// The base64 text without its quotes.
    std::string_view density;
    digest256 sha256;
};

/// The plants of one layer in one region.
struct plants_piece {
    folder_bytes file;
    std::vector<plant_row> chunks;

    [[nodiscard]] std::uint64_t retained_bytes() const noexcept;
};

/// The square of the first corner of a chunk, which owns it. A chunk far outside gives a square outside the range.
[[nodiscard]] square_place square_of_chunk(const settings_layer& layer, const plant_row& chunk) noexcept;

/// Each checks the whole file and throws folder_refused, as the functions of folder_pages.hpp do.
[[nodiscard]] things_piece read_things_piece(folder_bytes file, square_place square, std::string_view map_id,
                                             const row_form& form, folder_budget& budget);
[[nodiscard]] ground_piece read_ground_piece(folder_bytes file, square_place square, std::string_view map_id,
                                             folder_budget& budget);
[[nodiscard]] plants_piece read_plants_piece(folder_bytes file, square_place region, std::string_view map_id,
                                             const settings_layer& layer, folder_budget& budget);

} // namespace khaoz::worlddata::map

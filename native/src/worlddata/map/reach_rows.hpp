#pragma once

#include "folder_pages.hpp"
#include "held_piece.hpp"

#include <bitset>
#include <cstddef>
#include <memory>
#include <optional>
#include <span>
#include <vector>

namespace khaoz::worlddata::map {

struct reached_square_rows {
    std::span<const reach_entry> things;
    std::span<const name_entry> names;
    std::span<const plant_entry> plants;
    std::span<const back_entry> backs;
};

/// The rows a window keeps from one reach page, with their own copy of the text.
class retained_reach_rows {
  public:
    /// Keeps squares of one region and releases the page on success. The page belongs to this budget and may be absent.
    [[nodiscard]] static held_piece<retained_reach_rows>
    keep(held_piece<reach_page>& page, std::span<const square_place> squares, folder_budget& budget);

    /// An unread square has no view. A read square can have empty spans.
    [[nodiscard]] std::optional<reached_square_rows> at(square_place square) const noexcept;

  private:
    static constexpr auto side = static_cast<std::size_t>(region_squares);
    static constexpr auto slots = side * side;

    square_place region_{};
    std::bitset<slots> met_;
    std::unique_ptr<char[]> text_;
    std::vector<reach_entry> things_;
    std::vector<name_entry> names_;
    std::vector<plant_entry> plants_;
    std::vector<back_entry> backs_;
};

} // namespace khaoz::worlddata::map

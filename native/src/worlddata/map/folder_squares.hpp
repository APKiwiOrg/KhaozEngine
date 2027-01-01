#pragma once

#include "folder_budget.hpp"
#include "folder_pieces.hpp"
#include "map_folder.hpp"

#include <cstdint>
#include <memory>
#include <optional>
#include <span>
#include <vector>

namespace khaoz::worlddata::map {

/// What a map knows about a square. Not loaded is an answer of its own, because nobody has looked.
enum class square_state : std::uint8_t { not_loaded, empty, loaded, damaged };

/// The content of one square that has been read.
struct loaded_square {
    square_place place;
    square_state state = square_state::empty;
    /// Why a damaged square has no content.
    std::optional<folder_failure> damage;
    std::optional<things_piece> things;
    std::optional<ground_piece> ground;
};

/// One region whose page has been read. Its reach page and its plants are read only when somebody needs them.
struct loaded_region {
    square_place place;
    /// Why no square of the region can be read.
    std::optional<folder_failure> damage;
    region_page page;
    bool reach_read = false;
    std::optional<reach_page> reach;
    /// By layer number, for the layers whose file has been read.
    struct layer_plants {
        std::int32_t layer;
        plants_piece piece;
    };
    std::vector<layer_plants> plants;
};

/// A rectangle of squares, both corners inside.
struct square_window {
    square_place first;
    square_place last;
};

/// The squares of an open map that somebody has asked for. Each file is read once, and one thread uses it at a time.
class folder_squares {
  public:
    /// The map and the budget outlive this object. The budget keeps the charge for retained_bytes.
    folder_squares(const map_folder& map, folder_budget& budget) noexcept : map_(map), budget_(budget) {}
    folder_squares(const folder_squares&) = delete;
    folder_squares& operator=(const folder_squares&) = delete;
    ~folder_squares() { budget_.release(retained_); }

    /// Reads a square with everything that stands in it.
    [[nodiscard]] std::optional<folder_failure> load(square_place square) noexcept;
    /// Reads all squares of a window, then the squares of everything that reaches into them, then the squares in which
    /// a name stands that one of these uses, and checks the numbers of all. Corners in the wrong order are
    /// out_of_range.
    [[nodiscard]] std::optional<folder_failure> load(const square_window& window) noexcept;
    /// The same, and after it the squares of a wider window with the records that reach into them. Damage out there is
    /// no failure here. Who asks for the square hears of it.
    [[nodiscard]] std::optional<folder_failure> load(const square_window& window, const square_window& around) noexcept;
    /// Reads the page that says what reaches into a square.
    [[nodiscard]] std::optional<folder_failure> load_reach(square_place square) noexcept;
    /// Reads the plants that can stand in a window. Plants of this reach stand there although their root is outside. A
    /// reach that is negative or not a number is out_of_range.
    [[nodiscard]] std::optional<folder_failure> load_plants(const square_window& window, float reach) noexcept;

    [[nodiscard]] square_state state(square_place square) const noexcept;
    /// Nothing for a square that nobody has loaded.
    [[nodiscard]] const loaded_square* find(square_place square) const noexcept;
    /// Every square that has been read, by z and then x. An answer depends on no other square.
    [[nodiscard]] std::span<const std::unique_ptr<const loaded_square>> all() const noexcept { return squares_; }
    [[nodiscard]] const loaded_region* region(square_place region) const noexcept;
    [[nodiscard]] std::uint64_t retained_bytes() const noexcept { return retained_; }

  private:
    /// Nothing for a region without a page, in which every square is empty.
    [[nodiscard]] loaded_region* region_at(square_place region);
    /// Reads a square that has a row in its region, and says whether it is damaged.
    std::optional<folder_failure> add_square(square_place square);
    /// Reads every one of them and says what is wrong with the first damaged one.
    std::optional<folder_failure> add_squares(std::span<const square_place> places);
    std::optional<folder_failure> add_window(const square_window& window);
    void add_around(const square_window& window);
    void read_content(loaded_square& square, const square_entry& entry);
    [[nodiscard]] const reach_page* reach_of(square_place square);
    /// Visits every square of a window that has a row in its region.
    template <typename Visit> void each_square(const square_window& window, const Visit& visit);
    void read_plants(loaded_region& region, const settings_layer& layer, const file_ref& file);
    void check_numbers() const;
    [[nodiscard]] const row_form& form();

    const map_folder& map_;
    folder_budget& budget_;
    std::optional<row_form> form_;
    std::vector<std::unique_ptr<const loaded_square>> squares_;
    std::vector<std::unique_ptr<loaded_region>> regions_;
    std::uint64_t retained_ = 0;
};

} // namespace khaoz::worlddata::map

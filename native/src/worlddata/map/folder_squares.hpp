#pragma once

#include "folder_budget.hpp"
#include "folder_pieces.hpp"
#include "loaded_folder_piece.hpp"
#include "map_folder.hpp"
#include "reach_rows.hpp"

#include <cstdint>
#include <map>
#include <memory>
#include <optional>
#include <span>
#include <vector>

namespace khaoz::worlddata::map {

class opened_folder;
class square_store;
struct square_ground;

/// What a map knows about a square. Not loaded is an answer of its own, because nobody has looked.
enum class square_state : std::uint8_t { not_loaded, empty, loaded, damaged };

/// The content of one square that has been read.
struct loaded_square {
    square_place place;
    square_state state = square_state::empty;
    /// Why a damaged square has no content.
    std::optional<folder_failure> damage;
    loaded_folder_piece<things_piece> things;
    mutable loaded_folder_piece<ground_piece> ground;
    mutable held_piece<square_ground> cached_ground;

    void release_ground_source() const noexcept {
        ground = {};
        cached_ground = {};
    }
};

/// One region whose page has been read. Its reach page and its plants are read only when somebody needs them.
struct loaded_region {
    square_place place;
    /// Why no square of the region can be read.
    std::optional<folder_failure> damage;
    loaded_folder_piece<region_page> page;
    bool reach_read = false;
    /// Whether anybody holds a number out of its empty squares has been checked.
    bool numbers_checked = false;
    loaded_folder_piece<reach_page> reach;
    bool reach_compacted = false;
    held_piece<retained_reach_rows> kept_reach;
    /// By layer number, for the layers whose file has been read.
    struct layer_plants {
        std::int32_t layer;
        loaded_folder_piece<plants_piece> piece;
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
    folder_squares(const opened_folder& map, const square_store& store, folder_budget& budget) noexcept;
    folder_squares(const folder_squares&) = delete;
    folder_squares& operator=(const folder_squares&) = delete;
    ~folder_squares() { budget_.release(retained_); }

    /// Reads a square with everything that stands in it.
    [[nodiscard]] std::optional<folder_failure> load(square_place square) noexcept;
    /// Reads all squares of a window, then the squares of everything that reaches into them, then the squares in which
    /// a name stands that one of these uses, and checks the numbers of all. Corners in the wrong order are
    /// out_of_range.
    [[nodiscard]] std::optional<folder_failure> load(const square_window& window) noexcept;
    /// Reads the squares of a window and the pages that say what reaches into them, and checks the numbers of all
    /// squares. What the pages name is not read.
    [[nodiscard]] std::optional<folder_failure> load_touched(const square_window& window) noexcept;
    /// Reads the page that says what reaches into a square.
    [[nodiscard]] std::optional<folder_failure> load_reach(square_place square) noexcept;
    /// Reads the plants that can stand in a window. Plants of this reach stand there although their root is outside. A
    /// reach that is negative or not a number is out_of_range.
    [[nodiscard]] std::optional<folder_failure> load_plants(const square_window& window, float reach) noexcept;
    /// Reads the plants of one layer in one region, when it has any.
    [[nodiscard]] std::optional<folder_failure> load_plants_of(square_place region, std::int32_t layer) noexcept;

    /// Checks the numbers of every square that came since the last time, against all that are read. A number that has
    /// been refused once is refused each time.
    [[nodiscard]] std::optional<folder_failure> check_numbers() noexcept;

    /// Keeps the selected reach rows by region, after the last load.
    void keep_reach(std::span<const square_place> selected);
    /// The rows of a read square, including an empty read result.
    [[nodiscard]] std::optional<reached_square_rows> reached(square_place square) const noexcept;
    [[nodiscard]] square_state state(square_place square) const noexcept;
    /// Nothing for a square that nobody has loaded.
    [[nodiscard]] const loaded_square* find(square_place square) const noexcept;
    /// Every square that has been read, by z and then x. An answer depends on no other square.
    [[nodiscard]] std::span<const std::unique_ptr<const loaded_square>> all() const noexcept { return squares_; }
    [[nodiscard]] const loaded_region* region(square_place region) const noexcept;
    /// Every region whose page has been read.
    [[nodiscard]] std::span<const std::unique_ptr<loaded_region>> regions() const noexcept { return regions_; }
    [[nodiscard]] std::uint64_t retained_bytes() const noexcept { return retained_; }
    [[nodiscard]] const square_store* store() const noexcept { return store_; }

  private:
    /// Nothing for a region without a page, in which every square is empty.
    [[nodiscard]] loaded_region* region_at(square_place region);
    /// Reads a square that has a row in its region, and says whether it is damaged.
    std::optional<folder_failure> add_square(square_place square);
    void read_content(loaded_square& square, const square_entry& entry);
    [[nodiscard]] const reach_page* reach_of(square_place square);
    /// Visits every square of a window that has a row in its region.
    template <typename Visit> void each_square(const square_window& window, const Visit& visit);
    /// Reads the file that the page of the region names for a layer, when it names one.
    void read_plants(loaded_region& region, const settings_layer& layer);
    /// Who holds a number first, and the one that lives with it.
    struct number_holder {
        const held_number* held;
        const held_number* alive;
        square_place square;
    };
    using number_table = std::map<std::int64_t, number_holder>;
    /// Lets the list of squares that wait for the check take one more.
    void make_room_for_check();
    void add_numbers();
    void add_number(const held_number& held, square_place square);
    /// Refuses the numbers that other squares hold out of a square that has given fewer.
    void check_given(square_place square, std::int32_t mark);
    [[nodiscard]] const row_form& form();

    const map_folder& map_;
    folder_budget& budget_;
    const opened_folder* opened_ = nullptr;
    const square_store* store_ = nullptr;
    std::optional<row_form> form_;
    std::vector<std::unique_ptr<const loaded_square>> squares_;
    std::vector<std::unique_ptr<loaded_region>> regions_;
    std::optional<number_table> numbers_;
    std::vector<const loaded_square*> unchecked_;
    std::optional<folder_failure> wrong_number_;
    std::uint64_t retained_ = 0;
};

} // namespace khaoz::worlddata::map

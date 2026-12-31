#pragma once

#include "folder_areas.hpp"
#include "folder_buildings.hpp"
#include "folder_pieces.hpp"
#include "folder_refusal.hpp"
#include "folder_row_form.hpp"
#include "folder_settings.hpp"

#include <cstddef>
#include <map>
#include <memory>
#include <optional>
#include <set>
#include <span>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

namespace khaoz::fp {
class FpScope;
}

namespace khaoz::worlddata::map {

/// The pieces of one square as somebody has read them. A square whose content is gone keeps its files.
struct square_pieces {
    square_place place;
    std::optional<things_piece> things;
    std::optional<ground_piece> ground;

    [[nodiscard]] std::span<const std::string_view> of(thing_list list) const noexcept {
        return things ? things->of(list) : std::span<const std::string_view>();
    }
    [[nodiscard]] std::span<const std::string_view> patches() const noexcept {
        return ground ? std::span<const std::string_view>(ground->patches) : std::span<const std::string_view>();
    }
    /// A row of a list as an answer names it.
    [[nodiscard]] row_place row_of(thing_list list, std::size_t at) const noexcept {
        const auto start = things ? things->starts[static_cast<std::size_t>(list)] : 0U;
        return {{folder_kind::things, place}, start + at};
    }
    [[nodiscard]] row_place patch_row(std::size_t at) const noexcept { return {{folder_kind::ground, place}, at}; }
};

/// The rows of a square as the digests take them, and the room for these lists.
[[nodiscard]] square_rows rows_of(const square_pieces& square);
[[nodiscard]] std::uint64_t rows_room(const square_pieces& square) noexcept;

/// The plants of one layer in one region.
struct region_plants {
    square_place region;
    std::int32_t layer;
    plants_piece piece;
};

/// Everything from which the pages of a map follow. All rows outlive the pages.
struct map_pieces {
    const folder_settings& settings;
    /// What the bytes of map.json are.
    file_ref settings_file;
    /// Sorted by z and then x.
    std::span<const square_pieces> squares;
    /// Sorted by region and then layer.
    std::span<const region_plants> plants;
};

/// The rows of one list in the types of format 9, with the charge for their memory. Nothing for an empty list.
template <typename Block> class typed_rows {
  public:
    typed_rows(const row_form& form, const square_pieces& square, thing_list list, folder_budget& budget) {
        const auto rows = square.of(list);
        if (rows.empty())
            return;
        std::size_t text = 0;
        for (const auto row : rows)
            text += row.size() + 1;
        room_.emplace(budget, row_form::typed_bytes(text));
        block_ = form.read(list, rows);
        typed_ = &dynamic_cast<const Block&>(*block_);
    }
    [[nodiscard]] explicit operator bool() const noexcept { return typed_ != nullptr; }
    [[nodiscard]] const Block* operator->() const noexcept { return typed_; }

  private:
    std::optional<budget_room> room_;
    std::unique_ptr<const root_block> block_;
    const Block* typed_ = nullptr;
};

/// The exact bytes of an anchor and of a quoted id.
using anchored_name = std::pair<std::string_view, std::string_view>;

/// A row of a chain, which rows of other squares can name.
struct chain_row {
    /// The index of its square.
    std::size_t square;
    std::string_view row;
    floor_points points;
};

/// Where everything of a map stands that a row of another square can ask for. It keeps no typed rows. The budget keeps
/// the charge for what it holds. All names in it are plain UTF-8.
class page_sources {
  public:
    page_sources(const fp::FpScope& scope, const map_pieces& pieces, folder_buildings& buildings,
                 folder_budget& budget);

    [[nodiscard]] const row_form& form() const noexcept { return form_; }
    /// One for each building of a square, empty for a removed one.
    [[nodiscard]] std::span<const standing_parts> buildings(std::size_t square) const noexcept {
        return buildings_[square];
    }
    /// The transform of an owner, or nothing for one that nothing has moved.
    [[nodiscard]] std::optional<effective_transform> pose(std::string_view kind, std::string_view owner) const;
    /// The pose of an object that owns a light.
    [[nodiscard]] effective_transform seat(std::string_view owner) const;
    [[nodiscard]] const lattice_frame& frame(std::string_view floor) const;
    /// The chain that a reference with an anchor and an id names.
    [[nodiscard]] const chain_row& chain(std::string_view reference) const;
    /// The transform of a floor as the exact bytes of its row, by the exact bytes of its id.
    [[nodiscard]] std::optional<std::string_view> moved_floor(std::string_view floor) const noexcept;
    /// The whole row that moves a record, by the exact bytes of its id.
    [[nodiscard]] std::optional<std::string_view> moved_record(std::string_view record) const noexcept;

  private:
    void keep(std::uint64_t bytes);
    void read_floor(std::string_view floor);
    void read_transforms(const square_pieces& square);
    void read_buildings(const square_pieces& square, folder_buildings& buildings);
    void read_chains(std::size_t at, const square_pieces& square);
    void read_outside_floors(const fp::FpScope& scope, const map_pieces& pieces, folder_buildings& buildings);
    void keep_wanted(const standing_parts& parts, std::set<std::string, std::less<>>& wanted);
    void read_seats(const fp::FpScope& scope, const map_pieces& pieces);

    folder_budget& budget_;
    row_form form_;
    std::vector<std::vector<standing_parts>> buildings_;
    std::map<std::pair<std::string, std::string>, effective_transform> poses_;
    std::map<std::string, effective_transform, std::less<>> seats_;
    std::map<std::string, lattice_frame, std::less<>> frames_;
    std::map<anchored_name, chain_row> chains_;
    std::map<std::string_view, std::string_view> moved_floors_;
    std::map<std::string_view, std::string_view> moved_records_;
};

/// An object as its row describes it. Its texts live as long as the reading.
struct object_row {
    explicit object_row(const fp::FpScope& scope, std::string_view row);
    object_row(const object_row&) = delete;
    object_row& operator=(const object_row&) = delete;
    ~object_row() = default;

    /// Where the object stands while no transform moves it.
    [[nodiscard]] effective_transform seat() const noexcept {
        return {value.x, value.y.value_or(0), value.z, value.yaw, value.scale};
    }

    std::string id;
    std::string asset;
    prefab_placement value;
};

} // namespace khaoz::worlddata::map

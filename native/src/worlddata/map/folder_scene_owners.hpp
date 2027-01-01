#pragma once

#include "folder_buildings.hpp"
#include "folder_scene_rows.hpp"
#include "scene_owner_capture.hpp"
#include "scene_spatial_index.hpp"

#include <cstdint>
#include <memory>
#include <optional>
#include <span>
#include <string_view>
#include <utility>
#include <vector>

namespace khaoz::worlddata::map {

/// Everything in one square that has an owner, made by the code that makes it for a whole map.
struct square_owners {
    square_place place;
    /// The rows into which the owners point.
    std::vector<std::unique_ptr<const root_block>> blocks;
    scene_owners made;
    scene_owner_capture::loose_ends loose;
    /// The boxes of whole buildings and objects that somebody has asked for. Nothing for one without any point.
    std::vector<std::pair<const scene_owner*, std::optional<scene_box>>> boxes;
    /// The owners whose edges lead into other squares too.
    std::vector<const scene_owner*> linked;
    std::uint64_t bytes = 0;
};

/// The answers of a map folder about objects, buildings, lights, markers, water, roof links and roof groups, and about
/// everything that stands inside of them. It loads nothing.
class folder_scene_owners {
  public:
    /// All of them outlive this. The budget keeps the charge for what is decoded.
    folder_scene_owners(folder_scene_rows& ground, folder_reading& reading, std::shared_ptr<const map_root> root,
                        std::shared_ptr<const verified_assets> assets, std::string_view digest, folder_budget& budget)
        : ground_(ground), reading_(reading), root_(std::move(root)), assets_(std::move(assets)), digest_(digest),
          budget_(budget) {}
    folder_scene_owners(const folder_scene_owners&) = delete;
    folder_scene_owners& operator=(const folder_scene_owners&) = delete;
    ~folder_scene_owners() { budget_.release(charged_); }

    /// Whether an earlier answer has named this, so that it has an owner.
    [[nodiscard]] bool has(scene_dependency_key key) const { return find(key).has_value(); }
    /// Null for what the map itself has, and for what nobody has.
    [[nodiscard]] row_answer<const scene_resource*> row(scene_dependency_key key);
    /// An owner that an earlier answer has named, with the edges in both directions.
    [[nodiscard]] row_answer<const scene_owner*> owner(std::string_view id);
    [[nodiscard]] row_answer<std::vector<const scene_resource*>> touching(const scene_box& box, scene_channels channels,
                                                                          scene_row_filter filter);
    [[nodiscard]] row_answer<bool> is_global(scene_dependency_key key);
    [[nodiscard]] std::span<const prefab_reference* const> roofs_of(scene_dependency_key key) const;
    /// Which of the objects that are decoded are roofs, and what their buildings name in vain.
    [[nodiscard]] row_answer<const scene_roofs*> roofs();

  private:
    struct owned_row {
        square_owners* part;
        scene_resource* row;
    };
    using place_answer = row_answer<std::optional<scene_box>>;
    using floor_answer = row_answer<std::optional<outside_places::standing_floor>>;

    /// What is decoded of a loaded square. Null when nothing in it has an owner.
    [[nodiscard]] square_owners* at(square_place square);
    [[nodiscard]] std::unique_ptr<square_owners> decoded(const loaded_square& square);
    void add_objects(const loaded_square& square, scene_owner_capture& capture, scene_owners& made, growing_room& room);
    /// Charges the layout of a prefab once, because every building of it shares one.
    void know_layout(const prefab_instance& instance, square_owners& part);
    [[nodiscard]] std::optional<owned_row> find(scene_dependency_key key) const;
    /// Where a row stands. Nothing for a thing that only its links or its building bring in.
    [[nodiscard]] place_answer place_of(square_owners& part, scene_resource& row);
    [[nodiscard]] place_answer place_of_light(square_owners& part, scene_resource& row);
    /// Whether a link or a room of a building brings a roof group in, so that it needs no place.
    [[nodiscard]] row_answer<bool> is_brought(square_owners& part, const scene_resource& group);
    /// The box of a building or an object with all that it follows outside, as its row in other squares has it.
    [[nodiscard]] place_answer whole_place(square_owners& part, const scene_owner& owner);
    [[nodiscard]] place_answer measured(const square_owners& part, const scene_owner& owner);
    [[nodiscard]] floor_answer floor_named(std::string_view id);
    [[nodiscard]] row_answer<std::optional<floor_points>> chain_named(const standing_parts::outside_name& name);
    [[nodiscard]] row_answer<const effective_transform*> seat_of(std::string_view placement);
    void look_inside(const owned_row& child, const inner_work& work);
    /// Adds the edges of an owner that lead into other squares and back, or says what they wait for.
    [[nodiscard]] not_loaded link(square_owners& part, std::string_view id, scene_owner& owner);
    [[nodiscard]] folder_buildings& buildings();
    void keep(std::uint64_t bytes);
    void list_room(std::uint64_t bytes);

    folder_scene_rows& ground_;
    folder_reading& reading_;
    std::shared_ptr<const map_root> root_;
    std::shared_ptr<const verified_assets> assets_;
    std::string_view digest_;
    folder_budget& budget_;
    std::shared_ptr<effective_layout_cache> layouts_;
    std::unique_ptr<folder_buildings> buildings_;
    std::vector<std::string_view> known_layouts_;
    /// Sorted by place.
    std::vector<std::unique_ptr<square_owners>> parts_;
    /// A product can hold an earlier one, so each list stays as it was given out.
    std::vector<std::unique_ptr<const scene_roofs>> roofs_;
    std::size_t roof_parts_ = 0;
    std::uint64_t charged_ = 0;
    std::uint64_t lists_ = 0;
};

} // namespace khaoz::worlddata::map

#pragma once

#include "folder_buildings.hpp"
#include "folder_plant_chunks.hpp"
#include "folder_scene_rows.hpp"
#include "scene_foliage_capture.hpp"
#include "scene_owner_capture.hpp"
#include "scene_paint.hpp"

#include <cstdint>
#include <memory>
#include <optional>
#include <string_view>
#include <utility>
#include <vector>

namespace khaoz::worlddata::map {

/// A mask of a floor of map.json. It counts alone, and not with the other masks of its floor.
struct lone_mask {
    const foliage::mask* mask;
    std::size_t layer;
    foliage_bounds bounds;
};

/// Everything in one square that has an owner, made by the code that makes it for a whole map.
struct square_owners {
    square_place place;
    /// The rows into which the owners point.
    std::vector<std::unique_ptr<const root_block>> blocks;
    scene_owners made;
    scene_owner_capture::loose_ends loose;
    /// The floors that its buildings and objects bring, for the search for paint.
    scene_paint_catalog paint;
    /// The owners and masks of the square in the layers of map.json. Null for a map without plants.
    std::unique_ptr<foliage::block> plant_rows;
    /// What plants make room for in this square.
    scene_foliage_metadata plants;
    std::vector<lone_mask> lone_masks;
    /// The boxes of whole buildings and objects that somebody has asked for. Nothing for one without any point.
    std::vector<std::pair<const scene_owner*, std::optional<scene_box>>> boxes;
    /// The owners whose edges lead into other squares too.
    std::vector<const scene_owner*> linked;
    std::uint64_t bytes = 0;
};

/// Makes the owners of one square after the other. What the buildings of all squares share is made once.
class folder_square_capture {
  public:
    /// All of them outlive this. The budget keeps the charge for what stays.
    folder_square_capture(folder_scene_rows& ground, const folder_plant_chunks& chunks,
                          std::shared_ptr<const map_root> root, std::shared_ptr<const verified_assets> assets,
                          std::string_view digest, folder_budget& budget)
        : ground_(ground), chunks_(chunks), root_(std::move(root)), assets_(std::move(assets)), digest_(digest),
          budget_(budget) {}

    [[nodiscard]] static bool has_owners(const things_piece& things) noexcept;
    /// The ground of the square is decoded. The budget is charged for the bytes of the answer.
    [[nodiscard]] std::unique_ptr<square_owners> capture(const loaded_square& square);
    /// The one place that looks into the files of models and buildings.
    [[nodiscard]] folder_buildings& buildings();

  private:
    void add_objects(const loaded_square& square, scene_owner_capture& capture);
    /// The rules of map.json, which every square shares.
    [[nodiscard]] const foliage_rule_index* rules();
    /// Reads the plant rows of a square into its part.
    void read_plants(const things_piece& things, square_owners& part);
    /// Adds the floors and records of the square itself that a plant row names.
    void add_grounds(square_place square, square_owners& part, scene_foliage_capture& plants);
    /// Charges the layout of a prefab once, because every building of it shares one.
    void know_layout(const prefab_instance& instance, square_owners& part);

    folder_scene_rows& ground_;
    const folder_plant_chunks& chunks_;
    std::shared_ptr<const map_root> root_;
    std::shared_ptr<const verified_assets> assets_;
    std::string_view digest_;
    folder_budget& budget_;
    std::shared_ptr<effective_layout_cache> layouts_;
    std::unique_ptr<folder_buildings> buildings_;
    std::optional<foliage_rule_index> rules_;
    std::vector<std::string_view> known_layouts_;
};

} // namespace khaoz::worlddata::map

#pragma once

#include "folder_buildings.hpp"
#include "folder_scene_rows.hpp"
#include "scene_owner_capture.hpp"

#include <cstdint>
#include <memory>
#include <optional>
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

/// Makes the owners of one square after the other. What the buildings of all squares share is made once.
class folder_square_capture {
  public:
    /// All of them outlive this. The budget keeps the charge for what stays.
    folder_square_capture(folder_scene_rows& ground, std::shared_ptr<const map_root> root,
                          std::shared_ptr<const verified_assets> assets, std::string_view digest, folder_budget& budget)
        : ground_(ground), root_(std::move(root)), assets_(std::move(assets)), digest_(digest), budget_(budget) {}

    [[nodiscard]] static bool has_owners(const things_piece& things) noexcept;
    /// The ground of the square is decoded. The budget is charged for the bytes of the answer.
    [[nodiscard]] std::unique_ptr<square_owners> capture(const loaded_square& square);
    /// The one place that looks into the files of models and buildings.
    [[nodiscard]] folder_buildings& buildings();

  private:
    void add_objects(const loaded_square& square, scene_owner_capture& capture);
    /// Charges the layout of a prefab once, because every building of it shares one.
    void know_layout(const prefab_instance& instance, square_owners& part);

    folder_scene_rows& ground_;
    std::shared_ptr<const map_root> root_;
    std::shared_ptr<const verified_assets> assets_;
    std::string_view digest_;
    folder_budget& budget_;
    std::shared_ptr<effective_layout_cache> layouts_;
    std::unique_ptr<folder_buildings> buildings_;
    std::vector<std::string_view> known_layouts_;
};

} // namespace khaoz::worlddata::map

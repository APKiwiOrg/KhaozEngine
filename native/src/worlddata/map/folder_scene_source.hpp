#pragma once

#include "folder_answers.hpp"
#include "folder_density.hpp"
#include "folder_ground.hpp"
#include "folder_plants.hpp"
#include "folder_read_files.hpp"
#include "scene_source.hpp"

#include <cstdint>
#include <memory>
#include <span>
#include <string_view>
#include <variant>

namespace khaoz::worlddata::map {

class folder_scene_source;
using folder_scene_result = std::variant<std::shared_ptr<const folder_scene_source>, folder_failure>;

/// A map folder as the source of one window. It reads what the window asks for, and everything that it has read lives
/// as long as the last product of the window.
class folder_scene_source final : public scene_source {
  public:
    explicit folder_scene_source(std::shared_ptr<folder_scene_loads> loads)
        : loads_(std::move(loads)), ground_(std::make_shared<const folder_ground>(loads_)), density_(*loads_),
          plants_(*loads_) {}

    /// Reads the start page and the settings. The limit is for everything that the window reads of the folder.
    [[nodiscard]] static folder_scene_result
    open(std::string_view directory, std::shared_ptr<const verified_assets> assets, std::uint64_t limit) noexcept;
    /// Opens a window of a library shared by the caller's other windows.
    [[nodiscard]] static folder_scene_result open(std::shared_ptr<const folder_library> library,
                                                  std::uint64_t limit) noexcept;

    [[nodiscard]] const std::shared_ptr<const map_root>& root() const noexcept override { return loads_->root(); }
    [[nodiscard]] const std::shared_ptr<const stored_ground>& ground() const noexcept override { return ground_; }
    void compare_manifest(const open_map* map) const override;
    [[nodiscard]] const verified_assets& assets() const noexcept override { return *loads_->assets(); }
    [[nodiscard]] std::shared_ptr<const verified_assets> assets_owner() const noexcept override {
        return loads_->assets();
    }
    [[nodiscard]] std::string_view digest() const noexcept override { return loads_->world_digest(); }
    [[nodiscard]] std::string_view root_digest() const noexcept override { return loads_->world_digest(); }
    [[nodiscard]] const scene_refused* ended() const noexcept override { return loads_->ended(); }
    [[nodiscard]] std::optional<scene_whole_counts> whole_counts() const noexcept override { return std::nullopt; }

    [[nodiscard]] const scene_resource* row(scene_dependency_key key) const override;
    [[nodiscard]] const scene_owner* owner(std::string_view id) const override;
    [[nodiscard]] std::optional<scene_patch> patch(std::string_view id) const override;
    [[nodiscard]] std::vector<patch_key_view> patches_of(std::string_view surface) const override;
    [[nodiscard]] std::vector<patch_key_view> patches_in(std::string_view surface,
                                                         std::span<const surface_slot_rect> slots) const override;
    [[nodiscard]] const map_surface* surface(std::string_view id) const override;
    [[nodiscard]] std::optional<patch_key_view> record(std::string_view id) const override;
    [[nodiscard]] const standalone_transform* pose(scene_dependency_key key) const override;
    [[nodiscard]] std::optional<std::span<const prefab_storey>> storeys() const noexcept override {
        return std::nullopt;
    }
    [[nodiscard]] const prefab_storey* storey(std::string_view id) const override;
    [[nodiscard]] bool is_global(scene_dependency_key key) const override;
    [[nodiscard]] std::vector<scene_dependency_key> touching(scene_box box, scene_channels channels,
                                                             scene_row_filter filter, std::size_t maximum,
                                                             std::uint64_t& visits) const override;
    [[nodiscard]] std::vector<scene_dependency_key> found_by(const scene_ground_search& window, std::size_t maximum,
                                                             std::uint64_t& visits) const override;
    [[nodiscard]] std::vector<scene_painter> painters_near(const membership_rect& window) const override;
    [[nodiscard]] std::span<const prefab_reference* const> roofs_of(scene_dependency_key key) const override;
    [[nodiscard]] const scene_roofs& map_roofs() const override;
    [[nodiscard]] const scene_plants& foliage_metadata() const override { return plants_; }
    [[nodiscard]] std::optional<scene_chunk> chunk(std::string_view id) const override;
    [[nodiscard]] const foliage::density_source* foliage_source() const noexcept override {
        return root()->foliage() != nullptr ? &density_ : nullptr;
    }

    /// Finishes the reading and records a refusal in ended() if finalization fails.
    void end_reading() const noexcept { loads_->end(); }
    /// Every square of which the window has taken something, by z and then x.
    [[nodiscard]] std::span<const square_read> read_squares() const noexcept { return loads_->reading().read(); }
    /// Every rectangle in which the window has looked for squares, those without anything included.
    [[nodiscard]] std::span<const asked_squares> searched() const noexcept { return loads_->reading().searched(); }
    /// Every file out of which the window was made. Another opening of the map gives the same window when it names the
    /// same content for each of them and has nothing new where the window has searched.
    [[nodiscard]] read_files files() const { return loads_->files(); }
    [[nodiscard]] const folder_load_counts& loads() const noexcept { return loads_->counts(); }
    [[nodiscard]] std::uint64_t held_bytes() const noexcept { return loads_->held_bytes(); }

  private:
    std::shared_ptr<folder_scene_loads> loads_;
    std::shared_ptr<const stored_ground> ground_;
    folder_density density_;
    folder_plants plants_;
};

} // namespace khaoz::worlddata::map

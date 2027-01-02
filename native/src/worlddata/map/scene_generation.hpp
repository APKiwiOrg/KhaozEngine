#pragma once

#include "leased_ground.hpp"
#include "scene_foliage_metadata.hpp"
#include "scene_metadata.hpp"
#include "scene_observer.hpp"
#include "scene_paint.hpp"
#include "scene_source.hpp"

#include <memory>
#include <optional>
#include <span>
#include <string>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

enum class scene_status : std::uint8_t {
    ready,
    invalid,
    incomplete,
    missing,
    corrupt,
    stale,
    not_representable,
    capacity_exceeded,
    out_of_memory
};

struct scene_capture_failure {
    scene_status status;
    scene_scan_work work;
    std::optional<refusal> detail;
};

struct scene_native_rows {
    [[nodiscard]] std::vector<patch_key_view> patches_in(std::string_view surface,
                                                         std::span<const surface_slot_rect> slots) const;

    std::map<std::string, const surface_index_entry*, ordinal_less> patches;
    std::map<std::string_view, patch_key_view, ordinal_less> records;
    std::map<std::string_view, std::vector<const surface_index_entry*>, ordinal_less> by_surface;
    std::map<scene_dependency_key, const standalone_transform*, scene_key_less> poses;
    /// The widest reach of a floor.
    double search_reach = 0;
    bool posed_floors = false;
};

class scene_generation;
using scene_capture_result = std::variant<std::shared_ptr<const scene_generation>, scene_capture_failure>;

/// Immutable attestation of the resources and storage of one open-map generation.
class scene_generation final : public scene_source {
  public:
    [[nodiscard]] static scene_capture_result capture(const open_map& map,
                                                      std::shared_ptr<const verified_assets> assets,
                                                      scene_scan_limits limits = {},
                                                      const scene_observer& observer = {}) noexcept;

    [[nodiscard]] const std::shared_ptr<const map_root>& root() const noexcept override {
        return lease_->picture().root;
    }
    [[nodiscard]] const std::shared_ptr<const stored_ground>& ground() const noexcept override { return ground_; }
    void compare_manifest(const open_map* map) const override;
    [[nodiscard]] const verified_assets& assets() const noexcept override { return *assets_; }
    [[nodiscard]] std::shared_ptr<const verified_assets> assets_owner() const noexcept override { return assets_; }
    [[nodiscard]] std::string_view digest() const noexcept override { return digest_; }
    [[nodiscard]] std::string_view root_digest() const noexcept override { return root_digest_; }
    [[nodiscard]] std::optional<scene_whole_counts> whole_counts() const noexcept override;

    [[nodiscard]] const scene_resource* row(scene_dependency_key key) const override;
    [[nodiscard]] const scene_owner* owner(std::string_view id) const override;
    [[nodiscard]] std::optional<scene_patch> patch(std::string_view id) const override;
    [[nodiscard]] std::vector<patch_key_view> patches_of(std::string_view surface) const override;
    [[nodiscard]] std::vector<patch_key_view> patches_in(std::string_view surface,
                                                         std::span<const surface_slot_rect> slots) const override;
    [[nodiscard]] const map_surface* surface(std::string_view id) const override { return lease_->surface(id); }
    [[nodiscard]] std::optional<patch_key_view> record(std::string_view id) const override;
    [[nodiscard]] const standalone_transform* pose(scene_dependency_key key) const override;
    [[nodiscard]] std::optional<std::span<const prefab_storey>> storeys() const noexcept override;
    [[nodiscard]] const prefab_storey* storey(std::string_view id) const override;
    [[nodiscard]] bool is_global(scene_dependency_key key) const override;
    [[nodiscard]] std::vector<scene_dependency_key> found_by(const scene_ground_search& window, std::size_t maximum,
                                                             std::uint64_t& visits) const override;
    [[nodiscard]] std::vector<scene_painter> painters_near(const membership_rect& window) const override {
        return paint_.near(*this, window);
    }
    [[nodiscard]] std::vector<scene_dependency_key> touching(scene_box box, scene_channels channels,
                                                             scene_row_filter filter, std::size_t maximum,
                                                             std::uint64_t& visits) const override;
    [[nodiscard]] std::span<const prefab_reference* const> roofs_of(scene_dependency_key key) const override;
    [[nodiscard]] const scene_roofs& map_roofs() const noexcept override { return contents_.roofs; }
    [[nodiscard]] const scene_foliage_metadata& foliage_metadata() const noexcept override { return foliage_; }
    [[nodiscard]] std::optional<scene_chunk> chunk(std::string_view id) const override;
    [[nodiscard]] const foliage::density_source* foliage_source() const noexcept override {
        return foliage_source_.get();
    }

    [[nodiscard]] const map_lease& lease() const noexcept { return *lease_; }
    [[nodiscard]] const scene_spatial_index& spatial() const noexcept { return spatial_; }
    [[nodiscard]] const scene_owners& contents() const noexcept { return contents_; }
    [[nodiscard]] const scene_paint_catalog& paint() const noexcept { return paint_; }
    [[nodiscard]] const scene_native_rows& native() const noexcept { return native_; }
    [[nodiscard]] std::span<const scene_resource* const> metadata() const noexcept { return ordered_; }
    [[nodiscard]] scene_scan_work work() const noexcept { return work_; }

  private:
    friend class scene_capture;
    scene_generation(std::shared_ptr<const map_lease> lease, std::shared_ptr<const verified_assets> assets,
                     scene_scan_limits limits)
        : lease_(std::move(lease)), ground_(std::make_shared<const leased_ground>(lease_)), assets_(std::move(assets)),
          limits_(limits) {}

    std::shared_ptr<const map_lease> lease_;
    std::shared_ptr<const stored_ground> ground_;
    std::shared_ptr<const verified_assets> assets_;
    std::shared_ptr<const foliage::density_source> foliage_source_;
    scene_scan_limits limits_;
    scene_scan_work work_;
    std::optional<scene_surface_metadata> surface_metadata_;
    scene_owners contents_;
    scene_native_rows native_;
    scene_spatial_index spatial_;
    scene_foliage_metadata foliage_;
    std::vector<const scene_resource*> ordered_;
    std::string root_digest_;
    std::string digest_;
    scene_paint_catalog paint_;
};

[[nodiscard]] std::string scene_patch_id(patch_key_view key);

} // namespace khaoz::worlddata::map

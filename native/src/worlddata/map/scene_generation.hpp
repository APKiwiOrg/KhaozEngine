#pragma once

#include "scene_foliage_metadata.hpp"
#include "scene_metadata.hpp"
#include "scene_owners.hpp"
#include "scene_paint.hpp"
#include "scene_spatial_index.hpp"
#include "surface_pages.hpp"
#include "verified_assets.hpp"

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

namespace foliage {
class foliage_pack_source;
}

class scene_generation;
using scene_capture_result = std::variant<std::shared_ptr<const scene_generation>, scene_capture_failure>;

/// Immutable attestation of the resources and storage of one open-map generation.
class scene_generation {
  public:
    [[nodiscard]] static scene_capture_result
    capture(const open_map& map, std::shared_ptr<const verified_assets> assets, scene_scan_limits limits = {}) noexcept;

    [[nodiscard]] const map_lease& lease() const noexcept { return *lease_; }
    [[nodiscard]] const verified_assets& assets() const noexcept { return *assets_; }
    [[nodiscard]] std::shared_ptr<const verified_assets> assets_owner() const noexcept { return assets_; }
    [[nodiscard]] std::shared_ptr<const map_lease> lease_owner() const noexcept { return lease_; }
    [[nodiscard]] const scene_owners& contents() const noexcept { return contents_; }
    [[nodiscard]] const scene_paint_catalog& paint() const noexcept { return paint_; }
    [[nodiscard]] const scene_native_rows& native() const noexcept { return native_; }
    [[nodiscard]] std::span<const scene_resource* const> metadata() const noexcept { return ordered_; }
    [[nodiscard]] const scene_foliage_metadata& foliage_metadata() const noexcept { return foliage_; }
    [[nodiscard]] const scene_spatial_index& spatial() const noexcept { return spatial_; }
    [[nodiscard]] const scene_scan_limits& limits() const noexcept { return limits_; }
    [[nodiscard]] const std::shared_ptr<const foliage::foliage_pack_source>& foliage_source() const noexcept {
        return foliage_source_;
    }
    [[nodiscard]] scene_scan_work work() const noexcept { return work_; }
    [[nodiscard]] std::string_view digest() const noexcept { return digest_; }
    [[nodiscard]] std::string_view root_digest() const noexcept { return root_digest_; }

  private:
    friend class scene_capture;
    scene_generation(std::shared_ptr<const map_lease> lease, std::shared_ptr<const verified_assets> assets,
                     scene_scan_limits limits)
        : lease_(std::move(lease)), assets_(std::move(assets)), limits_(limits) {}

    std::shared_ptr<const map_lease> lease_;
    std::shared_ptr<const verified_assets> assets_;
    std::shared_ptr<const foliage::foliage_pack_source> foliage_source_;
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

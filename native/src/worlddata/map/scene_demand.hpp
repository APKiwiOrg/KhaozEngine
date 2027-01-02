#pragma once

#include "scene_acquisition_admission.hpp"
#include "scene_manifest.hpp"
#include "scene_merge.hpp"
#include "space_effective_view.hpp"

#include <set>

namespace khaoz::worlddata::map {

enum class scene_channels : std::uint8_t {
    none = 0,
    terrain = 1,
    placements = 2,
    water = 4,
    annotations = 8,
    foliage = 16,
    rooms = 32,
    all = 63
};

enum class scene_merge_mode : std::uint8_t { merge_owners, defer };

struct scene_scope {
    space_scope surfaces;
    scene_box draw;
    scene_channels channels;
    double motion_padding = 0;
};

struct scene_foliage_demand {
    std::span<const scene_dependency_key> owners;
    std::span<const space_scope> seats;
    std::uint64_t prepared_bytes = 0;
};

[[nodiscard]] std::variant<std::string, refusal> hash_scene_scope(const scene_scope& scope) noexcept;

struct scene_foliage_limits {
    std::int64_t source_bytes = 134'217'728;
    std::int32_t chunks = 65'536;
    std::int32_t placements = 65'536;
    std::int32_t patches = 65'536;
    std::int32_t paint_targets = 4096;
};

struct scene_demand_limits {
    std::int32_t selected_resources = 4096;
    std::int64_t prepared_bytes = 67'108'864;
    std::optional<scene_foliage_limits> foliage{};
};

struct scene_demand_result {
    scene_status status = scene_status::ready;
    std::optional<refusal> detail;
    std::string scope_digest;
    std::uint64_t nodes_visited = 0;
    std::uint64_t memberships = 0;
    std::uint64_t prepared_bytes = 0;
    scene_foliage_discovery_work foliage_work;
    std::uint64_t metadata_rows = 0;
    std::uint64_t payload_reads = 0;
    std::vector<scene_dependency_key> required;
    std::vector<scene_dependency_key> unavailable;
    std::vector<std::string_view> foliage_selection;
    std::uint64_t discovery_bytes = 0;
    std::uint64_t source_bytes = 0;
    std::vector<std::string_view> owners;
    std::vector<patch_key_view> native_patches;
    std::vector<std::string_view> native_surfaces;
    /// The ground of every window that the scene opens, the main one first.
    std::vector<membership_rect> windows;
    /// False for plants that read no ground. Their window only says where they stand.
    bool searches_ground = true;
    bool main_paint = false;
    std::vector<std::size_t> windows_without_paint;
    std::vector<membership_rect> paint_only_windows;
    /// The footprints of the chosen buildings that end at ground of the map.
    std::vector<const scene_built_footprint*> footprints;
    std::optional<scene_merge_result> merged;
    std::shared_ptr<const scene_source> backing;
    std::shared_ptr<const std::set<std::string, ordinal_less>> retained_names;
};

[[nodiscard]] scene_box scene_discovery_bounds(const scene_scope& scope);
[[nodiscard]] std::string scene_scope_identity(const fp::FpScope& fp, const scene_scope& scope,
                                               std::string_view surfaces);

/// Discovers rows and their producers, then merges the owners before native payload acquisition.
[[nodiscard]] scene_demand_result discover_scene(scene_manifest manifest, std::shared_ptr<const scene_source> source,
                                                 const scene_scope& scope, scene_demand_limits limits = {},
                                                 std::optional<scene_foliage_demand> foliage = {},
                                                 scene_merge_mode mode = scene_merge_mode::merge_owners,
                                                 scene_acquisition_admission* shared = nullptr,
                                                 scene_acquisition_admission::workspace* workspace = nullptr) noexcept;

} // namespace khaoz::worlddata::map

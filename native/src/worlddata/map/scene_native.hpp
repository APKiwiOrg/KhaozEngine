#pragma once

#include "effective_source_input.hpp"
#include "membership_coordinates.hpp"
#include "scene_acquisition_admission.hpp"
#include "stored_ground.hpp"

#include <cstdint>
#include <memory>
#include <optional>
#include <span>
#include <string>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

class scene_dependency_store;
struct scene_built_footprint;
class scene_source;

struct scene_native_limits {
    space_query_limits query;
    std::int32_t patch_scopes = 256;
};

struct scene_native_work {
    std::int32_t patch_scopes = 0;
    std::uint64_t queries_opened = 0;
};

/// The ground that the windows of a scene lie over.
struct scene_native_ground {
    std::span<const membership_rect> windows{};
    /// Windows of plants find patches by their place. All others know the patches that they find before.
    bool placed = false;
    /// Knows the poses and the patches of the map. Needed with any window.
    const scene_source* source = nullptr;
    /// The surfaces that the windows know, also without a patch.
    std::span<const std::string_view> declared{};
    /// The footprints of buildings that end at ground of the map.
    std::span<const scene_built_footprint* const> built{};
    /// False when no window looks for ground.
    bool searched = true;
};

enum class scene_native_status : std::uint8_t { incomplete, missing, corrupt, capacity_exceeded, not_representable };

struct scene_native_failure {
    scene_native_status status;
    std::optional<refusal> capacity;
};

struct scene_native_patch {
    std::shared_ptr<const scene_acquisition_admission::retention> ownership;
    std::shared_ptr<const surface_patch> payload;
    std::string digest;
    /// The records that count, when no window has held all of them. The names stand in the payload.
    std::optional<held_record_ids> held{};
    /// No search had read the patch when those records came. Nobody searches around it, and it brings nothing else.
    bool alone = false;
};

struct scene_native_input {
    std::shared_ptr<const stored_ground> ground;
    /// Descriptors retain their first arrival order.
    std::vector<const map_surface*> surfaces;
    /// The admitted payloads in key order.
    std::vector<scene_native_patch> patches;
    std::uint64_t retained_payload_bytes = 0;
};

using scene_native_result = std::variant<scene_native_input, scene_native_failure, refusal>;

/// Loads the selected native patch closure and borrows its immutable payloads.
[[nodiscard]] scene_native_result acquire_scene_native(std::shared_ptr<const stored_ground> ground,
                                                       const map_root& root, std::span<const patch_key_view> needed,
                                                       const scene_native_limits& limits, scene_native_work& work,
                                                       scene_acquisition_admission* shared = nullptr,
                                                       scene_acquisition_admission::workspace* workspace = nullptr,
                                                       scene_dependency_store* dependencies = nullptr,
                                                       const scene_native_ground& scene = {}) noexcept;

} // namespace khaoz::worlddata::map

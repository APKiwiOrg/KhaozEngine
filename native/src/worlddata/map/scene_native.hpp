#pragma once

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

struct scene_native_limits {
    space_query_limits query;
    std::int32_t patch_scopes = 256;
};

struct scene_native_work {
    std::int32_t patch_scopes = 0;
    std::uint64_t queries_opened = 0;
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
                                                       scene_dependency_store* dependencies = nullptr) noexcept;

} // namespace khaoz::worlddata::map

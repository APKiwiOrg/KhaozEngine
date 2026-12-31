#pragma once

#include "scene_foliage_acquire.hpp"

namespace khaoz::worlddata::map {

struct scene_foliage_window {
    std::shared_ptr<const scene_generation> generation;
    scene_scope dependency_scope;
    std::string scope_digest;
    std::vector<scene_foliage_chunk_request> chunks;
    std::vector<scene_dependency_key> owners;
    std::vector<space_scope> seats;
    std::uint64_t chunk_descriptors{};
    std::uint64_t prepared_bytes{};
    scene_demand_limits limits{};
    std::uint64_t owner_candidates{};
    std::uint64_t owner_key_visits{};

    [[nodiscard]] scene_foliage_demand demand() const noexcept { return {owners, seats, prepared_bytes}; }
};

struct scene_foliage_window_failure {
    scene_status status;
    std::optional<refusal> detail;
    std::uint64_t chunk_descriptors{};
};

using scene_foliage_window_result = std::variant<scene_foliage_window, scene_foliage_window_failure>;

/// A workspace takes the bytes of the plan while it is made and keeps the prepared ones.
[[nodiscard]] scene_foliage_window_result
plan_scene_foliage(scene_manifest manifest, std::shared_ptr<const scene_generation> generation,
                   const scene_scope& scope, scene_demand_limits limits = {}, std::int32_t owner_limit = 1'048'576,
                   scene_acquisition_admission::workspace* workspace = nullptr) noexcept;

} // namespace khaoz::worlddata::map

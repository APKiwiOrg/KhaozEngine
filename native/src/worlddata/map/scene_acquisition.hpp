#pragma once

#include "scene_acquisition_admission.hpp"
#include "scene_foliage_acquire.hpp"
#include "scene_witness.hpp"
#include "scoped_scene.hpp"

namespace khaoz::worlddata::map {

enum class scoped_scene_status : std::uint8_t {
    complete_for_scope,
    whole_world_complete,
    incomplete,
    missing,
    corrupt,
    stale,
    capacity_exceeded,
    not_representable,
    invalid,
    out_of_memory
};

struct scene_acquisition_work {
    std::uint64_t metadata_rows = 0;
    std::uint64_t memberships = 0;
    std::uint64_t retained_bytes = 0;
    std::uint64_t prepared_faces = 0;
    std::uint64_t payload_reads = 0;
    std::uint64_t index_nodes_visited = 0;
    std::int32_t patch_scopes = 0;
    std::uint64_t native_queries = 0;
    std::uint64_t resolutions = 0;
    /// What the shared admission counted against the context ceilings, zero without one.
    scene_foliage_discovery_work foliage{};
    std::uint64_t paint_targets = 0;
};

struct scene_acquisition_foliage {
    scene_foliage_demand demand;
    std::span<const scene_foliage_chunk_request> chunks;
    /// The caller compares map.json after its own last step, so the acquisition leaves its end comparison out.
    bool caller_checks_manifest = false;
};

struct scene_acquisition_result {
    scoped_scene_status status = scoped_scene_status::invalid;
    std::shared_ptr<const scoped_scene> scene;
    scene_witness witness;
    scene_acquisition_work work;
    std::optional<refusal> detail;
    std::optional<refusal> capacity;
};

/// Acquires the scene and every requested seat against a single pinned generation.
[[nodiscard]] scene_acquisition_result
acquire_scene(const open_map& map, std::shared_ptr<const scene_generation> source, const scene_scope& scope,
              const scene_acquisition_limits& limits = {}, std::optional<scene_acquisition_foliage> foliage = {},
              scene_acquisition_admission* shared = nullptr) noexcept;

/// Acquires another view from a captured scene under its surface and refinement allowances.
[[nodiscard]] scene_acquisition_result
acquire_scene_dependencies(const open_map& map, const scoped_scene& scene, const scene_scope& scope,
                           scene_acquisition_admission* shared = nullptr) noexcept;

class scene_dependency_store;

[[nodiscard]] scene_acquisition_result acquire_scene_dependencies(const open_map& map, const scoped_scene& scene,
                                                                  const scene_scope& scope,
                                                                  scene_dependency_store& dependencies) noexcept;

} // namespace khaoz::worlddata::map

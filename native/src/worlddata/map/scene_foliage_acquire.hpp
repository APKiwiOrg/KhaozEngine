#pragma once

#include "foliage_density_source.hpp"
#include "scene_demand.hpp"

namespace khaoz::worlddata::map {

struct scene_foliage_chunk_request {
    std::string_view layer_id;
    foliage::coord key;
    /// The layer as the plan of a window describes it, or null for the one of the source.
    const foliage::layer* layer = nullptr;
};

struct scene_foliage_layer {
    const foliage::layer* description;
    std::vector<const foliage::chunk*> advertised;
    std::vector<foliage::density_read> densities;
};

struct scene_foliage_result {
    scene_status status = scene_status::ready;
    std::optional<refusal> detail;
    std::uint64_t file_reads = 0;
    std::uint64_t payload_reads = 0;
    std::uint64_t source_bytes = 0;
    std::uint64_t prepared_bytes = 0;
    std::vector<scene_dependency_key> required;
    std::vector<scene_dependency_key> present;
    std::vector<scene_dependency_key> empty;
    std::vector<scene_dependency_key> unavailable;
    std::vector<scene_foliage_layer> layers;
    std::shared_ptr<const std::set<std::string, ordinal_less>> names;
    std::shared_ptr<const std::set<std::string, ordinal_less>> discovery_names;
    std::shared_ptr<const scene_source> generation;
};

/// Resolves the selected foliage reads using the same pinned generation and admission at the end of discovery.
[[nodiscard]] scene_foliage_result
acquire_scene_foliage(const scene_demand_result& demand, scene_demand_limits limits = {},
                      std::optional<std::span<const scene_foliage_chunk_request>> explicit_chunks = {},
                      scene_acquisition_admission* shared = nullptr,
                      scene_acquisition_admission::workspace* workspace = nullptr) noexcept;

} // namespace khaoz::worlddata::map

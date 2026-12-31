#pragma once

#include "foliage.hpp"
#include "ground_shape.hpp"
#include "space_effective_view.hpp"

#include <cstddef>
#include <cstdint>
#include <optional>
#include <span>
#include <string_view>

namespace khaoz::worlddata::map {

/// MapFoliageStatus with its numbers.
enum class plant_status : std::uint8_t {
    complete,
    missing_support,
    unavailable,
    partial_residency,
    ambiguous,
    capacity_exceeded,
    not_representable,
    invalid
};

struct plant_failure {
    plant_failure(plant_status value, std::optional<refusal_reason> detail = {}) noexcept
        : status(detail == refusal_reason::out_of_memory ? plant_status::capacity_exceeded : value), refusal(detail) {}

    plant_status status;
    std::optional<refusal_reason> refusal;
};

[[nodiscard]] inline plant_failure plant_allocation_failure() noexcept {
    return {plant_status::capacity_exceeded, refusal_reason::out_of_memory};
}

/// MapFoliageReason with its numbers.
enum class plant_reason : std::uint8_t {
    accepted,
    outside_domain,
    raster_zero,
    missing_underlay,
    material_not_allowed,
    water_material,
    indoor,
    solid,
    roof_above,
    door,
    edge_zero,
    density_rejected,
    refused
};

/// The members of MapFoliageLimits that count things of the map.
struct plant_limits {
    std::int32_t candidates = 4'000'000;
    std::int32_t prepare_scopes = 256;
    std::int32_t faces = 262'144;
    std::int32_t rule_candidates = 4096;
    std::int32_t mask_candidates = 4096;
    std::int32_t samples = 262'144;
    std::int64_t query_samples = 262'144;
};

struct plant_work {
    std::int64_t candidates{};
    std::int64_t samples{};
    std::int64_t prepare_scopes{};
    std::int64_t faces{};
    std::int64_t rule_candidates{};
    std::int64_t mask_candidates{};
    std::int64_t surface_queries{};
    std::int64_t retained_bytes{};

    bool operator==(const plant_work&) const noexcept = default;
};

class plant_ledger;
class scene_acquisition_admission;
class scene_foliage_kernel;
class plant_dependency_parts;

/// An owner of clearing as the managed side prepared it: its pose, and the surface it is seated on or the status
/// that its seat refused with.
struct plant_owner {
    space_pose pose;
    std::string_view seat;
    plant_status refused = plant_status::complete;
};

/// One placement of the chunk's read rectangle, MapResolvedPlacement.
struct plant_blocker {
    std::string_view asset_id;
    std::span<const std::string_view> tags;
    plant_owner owner;
    std::string_view id{};
};

/// MapPaintRegion, the partial coverage of one face.
struct plant_paint_region {
    std::string_view owner_id;
    patch_key_view patch;
    std::int32_t primitive;
    std::uint8_t parent_triangle;
    std::uint16_t child;
    std::uint8_t side;
    paint_coverage material;
    std::span<const exact_xz> polygon;
};

struct plant_candidate_counts {
    std::int64_t blockers;
    std::int64_t masks;
};

/// Borrows what one chunk of plants needs beside the effective view. The layer passed its validation.
struct plant_chunk_view {
    explicit plant_chunk_view(plant_candidate_counts counts) noexcept
        : blocker_candidates(counts.blockers), masks_inspected(counts.masks) {}

    const map_effective_view* effective = nullptr;
    const foliage::layer* layer = nullptr;
    /// One entry for each of layer->chunks, which stand in row-major key order. Null for a chunk that is not
    /// resident, which is not the same as absent and zero.
    std::span<const foliage::density* const> densities;
    foliage::coord chunk{};
    /// The declared support floors, of which the effective view may hold a part.
    std::span<const std::string_view> declared_floors;
    /// By target in ordinal order, then as published.
    std::span<const plant_paint_region> paint_regions;
    plant_limits limits;
    /// In the order the managed context returns them.
    std::span<const plant_blocker> blockers{};
    /// One for each of layer->masks, empty when its owner is outside the captured window.
    std::span<const std::optional<plant_owner>> mask_owners{};
    /// How many entries the managed spatial indexes looked at, which its two candidate limits count.
    std::int64_t blocker_candidates;
    std::int64_t masks_inspected;
    /// False for a chunk outside the window a window context captured, which MapWindowFoliageContext refuses.
    bool captured = true;
    const scene_foliage_kernel* kernel = nullptr;
    plant_dependency_parts* dependencies = nullptr;
    std::size_t* grid_discovery_steps = nullptr;
    scene_acquisition_admission* admission = nullptr;
    /// Settled before each compilation, so that paint finds the faces of the chunk on the ledger.
    plant_ledger* ledger = nullptr;
};

} // namespace khaoz::worlddata::map

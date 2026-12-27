#pragma once

#include "foliage.hpp"

#include <cstdint>
#include <span>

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

/// Borrows what one chunk of plants needs beside the effective view. The layer passed its validation.
struct plant_chunk_view {
    const foliage::layer* layer;
    /// One entry for each of layer->chunks, which stand in row-major key order. Null for a chunk that is not
    /// resident, which is not the same as absent and zero.
    std::span<const foliage::density* const> densities;
    foliage::coord chunk;
    std::int32_t max_candidates = 4'000'000;
};

} // namespace khaoz::worlddata::map

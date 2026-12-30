#pragma once

#include "common/fp_scope.hpp"
#include "khaoz/khaoz_producers.h"

#include <cstdint>
#include <span>
#include <vector>

namespace khaoz::render::producers {

/// Instances and the meshes they name. Every mesh index is inside the table and every state is a known one.
struct foliage_input {
    std::span<const khaoz_producers_foliage_instance> instances;
    std::span<const khaoz_producers_foliage_mesh> meshes;
    const float* roots; // two per instance, or null
    double anchor_x;
    double anchor_z;
    float patch_size;
};

struct foliage_layout {
    std::vector<uint32_t> input_order; // one per kept instance, in draw order
    std::vector<khaoz_producers_foliage_patch> patches;
};

/// Fills the layout, or names the first instance in input order that refuses it and leaves the layout empty.
khaoz_producers_foliage_refusal lay_out_foliage(const fp::FpScope& scope, const foliage_input& input,
                                                foliage_layout& layout);

/// Writes one packed instance per entry of the order.
void pack_foliage(const fp::FpScope& scope, const foliage_input& input, std::span<const uint32_t> order,
                  khaoz_producers_foliage_packed* packed) noexcept;

} // namespace khaoz::render::producers

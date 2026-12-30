#include "abi/abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "khaoz/khaoz_producers.h"
#include "khaoz/worlddata/tiles_read.hpp"
#include "producer_lease.hpp"

#include <cstddef>
#include <cstring>

namespace {

namespace tiles = khaoz::worlddata::tiles;
using khaoz::render::producers::take_lease;

constexpr std::uint32_t known_flags =
    KHAOZ_PRODUCERS_GROUND_COVER_SMOOTH_NORMALS | KHAOZ_PRODUCERS_GROUND_COVER_CHECK_ONLY;

bool valid_buffers(const khaoz_producers_ground_cover_buffers& buffers) noexcept {
    return buffers.plant_stride == sizeof(khaoz_producers_cover_plant) &&
           buffers.model_stride == sizeof(khaoz_producers_cover_model) && buffers.reserved0 == 0 &&
           (buffers.plant_capacity == 0 || buffers.plants) && (buffers.model_capacity == 0 || buffers.models) &&
           (buffers.text_capacity == 0 || buffers.text);
}

/// Inputs that only the managed build serves answer unsupported, so that a caller can tell them from a fault.
khaoz_status refused(khaoz_status status, const tiles::region_read_refusal& refusal) noexcept {
    using enum tiles::region_read_refusal_reason;
    if (refusal.reason == ManagedOnlyInputs) {
        khaoz::abi::set_last_error("Ground cover: the region requires the managed build");
        return KHAOZ_ERROR_UNSUPPORTED;
    }
    if (refusal.reason != None)
        khaoz::abi::set_last_error("Ground cover: the region could not be read");
    return status;
}

void write_plants(const khaoz::fp::FpScope& scope, const tiles::cover_channel& cover,
                  khaoz_producers_cover_plant* plants) noexcept {
    for (std::size_t at = 0; at < cover.instances.size(); ++at) {
        const auto& row = cover.instances[at];
        const auto transform = tiles::cover_transform(scope, row);
        auto& plant = plants[at];
        static_assert(sizeof(transform.rows) == sizeof(plant.transform));
        std::memcpy(plant.transform, &transform.rows, sizeof(plant.transform));
        plant.position[0] = row.position.x;
        plant.position[1] = row.position.y;
        plant.position[2] = row.position.z;
        plant.rank = row.thinning_rank;
        plant.model = row.model;
        plant.reserved0 = 0;
    }
}

khaoz_status build(const khaoz::fp::FpScope& scope, khaoz_worldstore_token lease,
                   const khaoz_producers_ground_cover_desc& desc, const khaoz_producers_ground_cover_buffers& targets,
                   khaoz_producers_ground_cover_result& result) {
    khaoz::worlddata::version_lease version;
    if (const auto status = take_lease(lease, version); status != KHAOZ_OK)
        return status;

    const bool smooth = (desc.flags & KHAOZ_PRODUCERS_GROUND_COVER_SMOOTH_NORMALS) != 0;
    // A batch holds every layer whichever plane is named, and plane zero always exists.
    const tiles::region_read_request request{{desc.rx, desc.rz},
                                             0,
                                             smooth ? tiles::tile_channel::Cover : tiles::tile_channel::CoverFlat,
                                             desc.context.expected_lineage,
                                             desc.context.expected_binding};
    tiles::region_read_refusal refusal{};
    if ((desc.flags & KHAOZ_PRODUCERS_GROUND_COVER_CHECK_ONLY) != 0) {
        tiles::region_generations generations{};
        if (const auto status = tiles::read_region_generations(version, request, generations, refusal);
            status != KHAOZ_OK)
            return refused(status, refusal);
        result = {};
        return KHAOZ_OK;
    }

    // The cache lives for this call, so no channel outlives the rows that were copied from it.
    tiles::tile_product_cache cache;
    tiles::tile_region_products products;
    if (const auto status = tiles::read_region_products(cache, version, request, products, refusal); status != KHAOZ_OK)
        return refused(status, refusal);
    const auto& cover = smooth ? *products.cover : *products.cover_flat;

    const khaoz_producers_ground_cover_result counts{
        static_cast<std::uint32_t>(cover.instances.size()), static_cast<std::uint32_t>(cover.models.size()),
        static_cast<std::uint32_t>(cover.text_utf16le.size() / sizeof(uint16_t)), 0};
    if (targets.plant_capacity < counts.plant_count || targets.model_capacity < counts.model_count ||
        targets.text_capacity < counts.text_length) {
        result = counts;
        return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
    }

    // Nothing below can fail, so a refusal above has written nothing.
    result = counts;
    write_plants(scope, cover, targets.plants);
    for (std::size_t at = 0; at < cover.models.size(); ++at)
        targets.models[at] = {cover.models[at].offset_bytes / 2, cover.models[at].length_bytes / 2};
    if (!cover.text_utf16le.empty())
        std::memcpy(targets.text, cover.text_utf16le.data(), cover.text_utf16le.size());
    return KHAOZ_OK;
}

} // namespace

khaoz_status KHAOZ_CALL khaoz_producers_ground_cover(khaoz_worldstore_token lease,
                                                     const khaoz_producers_ground_cover_desc* desc,
                                                     const khaoz_producers_ground_cover_buffers* buffers,
                                                     khaoz_producers_ground_cover_result* result) {
    if (!desc || !buffers || !result || desc->byte_size != sizeof(*desc))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (desc->abi_version != khaoz_native_abi_version() || desc->context.byte_size != sizeof(desc->context) ||
        desc->context.abi_version != khaoz_native_abi_version())
        return KHAOZ_ERROR_UNSUPPORTED;

    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const auto settings = *desc;
        const auto targets = *buffers;
        if ((settings.flags & ~known_flags) != 0 || settings.reserved0 != 0 || !valid_buffers(targets))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        return build(scope, lease, settings, targets, *result);
    });
}

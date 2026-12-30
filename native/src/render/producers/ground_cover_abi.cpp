#include "abi/abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "khaoz/khaoz_producers.h"
#include "khaoz/worlddata/tiles_read.hpp"
#include "producer_lease.hpp"
#include "producer_results.hpp"

#include <cstdint>
#include <cstring>
#include <memory>
#include <vector>

namespace {

namespace tiles = khaoz::worlddata::tiles;
using namespace khaoz::render::producers;

constexpr std::uint32_t known_flags =
    KHAOZ_PRODUCERS_GROUND_COVER_SMOOTH_NORMALS | KHAOZ_PRODUCERS_GROUND_COVER_CHECK_ONLY;

struct cover_rows final : producer_result {
    std::vector<khaoz_producers_cover_plant> plants;
    std::vector<khaoz_producers_text_range> models;
    std::vector<std::uint16_t> text;
};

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

khaoz_producers_cover_plant plant_of(const khaoz::fp::FpScope& scope, const tiles::cover_instance& row) noexcept {
    khaoz_producers_cover_plant plant{};
    const auto transform = tiles::cover_transform(scope, row);
    static_assert(sizeof(transform.rows) == sizeof(plant.transform));
    std::memcpy(plant.transform, &transform.rows, sizeof(plant.transform));
    plant.position[0] = row.position.x;
    plant.position[1] = row.position.y;
    plant.position[2] = row.position.z;
    plant.rank = row.thinning_rank;
    plant.model = row.model;
    return plant;
}

khaoz_status build(const khaoz::fp::FpScope& scope, khaoz_worldstore_token lease,
                   const khaoz_producers_ground_cover_desc& desc, khaoz_producers_ground_cover_result& result) {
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

    const auto rows = std::make_shared<cover_rows>();
    rows->plants.reserve(cover.instances.size());
    for (const auto& row : cover.instances)
        rows->plants.push_back(plant_of(scope, row));
    rows->models.reserve(cover.models.size());
    for (const auto& model : cover.models)
        rows->models.push_back({model.offset_bytes / 2, model.length_bytes / 2});
    rows->text.resize(cover.text_utf16le.size() / sizeof(std::uint16_t));
    if (!rows->text.empty())
        std::memcpy(rows->text.data(), cover.text_utf16le.data(), rows->text.size() * sizeof(std::uint16_t));

    khaoz_producers_ground_cover_result made{};
    made.plants = rows_of<khaoz_producers_cover_plant>(rows->plants);
    made.models = rows_of<khaoz_producers_text_range>(rows->models);
    made.text = rows_of<std::uint16_t>(rows->text);
    made.plant_count = static_cast<std::uint32_t>(rows->plants.size());
    made.model_count = static_cast<std::uint32_t>(rows->models.size());
    made.text_length = static_cast<std::uint32_t>(rows->text.size());
    if (const auto status = keep_result(rows, made.token); status != KHAOZ_OK)
        return status;
    result = made;
    return KHAOZ_OK;
}

} // namespace

khaoz_status KHAOZ_CALL khaoz_producers_ground_cover(khaoz_worldstore_token lease,
                                                     const khaoz_producers_ground_cover_desc* desc,
                                                     khaoz_producers_ground_cover_result* result) {
    if (!desc || !result || desc->byte_size != sizeof(*desc))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (desc->abi_version != khaoz_native_abi_version() || desc->context.byte_size != sizeof(desc->context) ||
        desc->context.abi_version != khaoz_native_abi_version())
        return KHAOZ_ERROR_UNSUPPORTED;

    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const auto settings = *desc;
        if ((settings.flags & ~known_flags) != 0 || settings.reserved0 != 0)
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        return build(scope, lease, settings, *result);
    });
}

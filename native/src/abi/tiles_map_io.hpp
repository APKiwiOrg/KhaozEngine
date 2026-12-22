#pragma once

#include "tiles_outputs.hpp"
#include "worlddata/store/document_registry.hpp"
#include "worlddata/tiles/collision_map.hpp"
#include "worlddata/tiles/manifest_input.hpp"

#include <memory>
#include <utility>

namespace khaoz::worlddata::tiles {

/// Admits one flag map lease. KHAOZ_OK with an empty owner is a refusal, and the call must stop there.
[[nodiscard]] inline khaoz_status acquire_map(khaoz_worldstore_token lease, const khaoz_tiles_read_context* context,
                                              std::shared_ptr<const version>& owner, khaoz_tiles_refusal& refusal) {
    owner.reset();
    refusal = {};
    if (const auto status = check_descriptor(context); status != KHAOZ_OK)
        return status;
    std::shared_ptr<const version> snapshot;
    if (const auto status = acquire_leased_version(lease, snapshot); status != KHAOZ_OK)
        return status;
    refusal_detail error;
    error.admission_reason = admit_map(*snapshot, *context).reason;
    if (error.admission_reason)
        return input_result(KHAOZ_ERROR_INVALID_ARGUMENT, error, refusal);
    owner = std::move(snapshot);
    return KHAOZ_OK;
}

} // namespace khaoz::worlddata::tiles

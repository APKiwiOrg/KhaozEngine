#pragma once

#include "khaoz/khaoz_worldstore.h"
#include "khaoz/worlddata/read.hpp"

#include <memory>
#include <utility>

namespace khaoz::worlddata {

// Not in khaoz/worlddata yet. Declared here so that no producer includes an internal world data header.
khaoz_status acquire_leased_version(khaoz_worldstore_token token, std::shared_ptr<const version>& value);

} // namespace khaoz::worlddata

namespace khaoz::render::producers {

/// Takes a share of the version behind a lease token, so the caller's lease may end during the call.
inline khaoz_status take_lease(khaoz_worldstore_token token, worlddata::version_lease& lease) {
    std::shared_ptr<const worlddata::version> snapshot;
    if (const auto status = worlddata::acquire_leased_version(token, snapshot); status != KHAOZ_OK)
        return status;
    lease = worlddata::version_lease{std::move(snapshot)};
    return KHAOZ_OK;
}

} // namespace khaoz::render::producers

#pragma once

#include "khaoz/khaoz_worldstore.h"

#include <memory>

namespace khaoz::worlddata {

class version;

/// Shares the version of a live lease, so native work may go on after the lease has ended.
[[nodiscard]] khaoz_status acquire_leased_version(khaoz_worldstore_token token, std::shared_ptr<const version>& value);

} // namespace khaoz::worlddata

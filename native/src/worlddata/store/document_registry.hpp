#pragma once

#include "khaoz/khaoz_worldstore.h"

#include <memory>

namespace khaoz::worlddata {

class document;
class version;
khaoz_status acquire_document(khaoz_worldstore_token token, std::shared_ptr<document>& value);
khaoz_status acquire_leased_version(khaoz_worldstore_token token, std::shared_ptr<const version>& value);

} // namespace khaoz::worlddata

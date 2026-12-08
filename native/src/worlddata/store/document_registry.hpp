#pragma once

#include "khaoz/khaoz_worldstore.h"

#include <memory>

namespace khaoz::worlddata {

class document;
khaoz_status acquire_document(khaoz_worldstore_token token, std::shared_ptr<document>& value);

} // namespace khaoz::worlddata

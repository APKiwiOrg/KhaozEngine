#pragma once

#include "worlddata/store/document.hpp"
#include "worlddata/store/document_registry.hpp"

namespace khaoz::worlddata {

// Writer permissions belong to the live token. Retained versions only carry immutable progress.
struct registered_document {
    document data;
    bool catalog_active = false;
};

[[nodiscard]] khaoz_status acquire_document(khaoz_worldstore_token token, std::shared_ptr<registered_document>& value);

} // namespace khaoz::worlddata

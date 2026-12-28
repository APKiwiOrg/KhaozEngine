#pragma once

#include "manifest_text.hpp"

namespace khaoz::worlddata::tiles {

struct source_hash {
    nullable_manifest_text text;
    bool verified_original = false;
    bool operator==(const source_hash&) const = default;
};

} // namespace khaoz::worlddata::tiles

#pragma once

#include "../common/sha256.hpp"
#include "manifest_text.hpp"

#include <cstdint>

namespace khaoz::worlddata::tiles {

struct canonical_content {
    std::uint64_t revision;
    digest256 digest;
    bool operator==(const canonical_content&) const = default;
};

struct source_hash {
    nullable_manifest_text text;
    bool verified_original = false;
    bool operator==(const source_hash&) const = default;
};

} // namespace khaoz::worlddata::tiles

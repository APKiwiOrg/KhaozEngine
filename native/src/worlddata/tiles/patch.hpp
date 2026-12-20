#pragma once

#include "../store/document.hpp"
#include "admission.hpp"
#include "byte_codec.hpp"
#include "live_input.hpp"

namespace khaoz::worlddata::tiles {

struct patch_view {
    uint64_t receiver;
    const khaoz_tiles_patch_desc& desc;
    khaoz_tiles_publication_info& info;
};

struct canonical_content {
    uint64_t revision;
    digest256 digest;
    bool operator==(const canonical_content&) const = default;
};

struct source_hash {
    nullable_manifest_text text;
    bool verified_original = false;
    bool operator==(const source_hash&) const = default;
};

[[nodiscard]] khaoz_tiles_publication_info publish_catalog(document& owner, const version& previous, admission next,
                                                           std::optional<catalog_block> replacement);

[[nodiscard]] khaoz_status set_canonical(document& owner, const fp::FpScope& scope, uint64_t receiver,
                                         const version& producing, const khaoz_tiles_canonical_desc& desc,
                                         refusal_detail& error);

[[nodiscard]] khaoz_status apply_patch(document& owner, const fp::FpScope& scope, const patch_view& patch,
                                       refusal_detail& refusal);

} // namespace khaoz::worlddata::tiles

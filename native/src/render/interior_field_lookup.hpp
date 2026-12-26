#pragma once

#include "khaoz/khaoz_render.h"

namespace khaoz::render {

struct interior_field_facts {
    khaoz_render_resource_token token{};
    uint32_t cells{};
};

// Resolves a packet key to the live interior field, or to no token when the key is stale.
struct interior_field_lookup {
    const void* context{};
    interior_field_facts (*resolve)(const void*, uint64_t key) noexcept {};

    [[nodiscard]] interior_field_facts operator()(uint64_t key) const noexcept {
        return resolve == nullptr ? interior_field_facts{} : resolve(context, key);
    }
};

} // namespace khaoz::render

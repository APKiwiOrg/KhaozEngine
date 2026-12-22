#pragma once

#include "khaoz/khaoz_render.h"

#include <cstdint>
#include <optional>

namespace khaoz::render {

// A failure belongs to the registered look that recorded it, so a look rebuilt under the same key is tried again.
struct grade_request_state {
    uint64_t look_key{};
    khaoz_render_resource_token look{};
    std::optional<khaoz_render_grade_failure> failure{};
};

} // namespace khaoz::render

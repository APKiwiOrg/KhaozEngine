#pragma once

#include "khaoz/khaoz_tiles.h"
#include "tiles_product_publication.hpp"
#include "worldstore_checks.hpp"

#include <memory>

#include <doctest/doctest.h>

namespace khaoz::test {

struct view_release {
    void operator()(void* view) const noexcept { static_cast<void>(khaoz_tiles_release_query_view(view)); }
};
using held_view = std::unique_ptr<void, view_release>;

/// A context without a binding holds the world alone.
[[nodiscard]] inline held_view hold(const product_publication& world, const khaoz_tiles_read_context& context) {
    void* view = nullptr;
    khaoz_tiles_refusal refusal{};
    REQUIRE(khaoz_tiles_hold_query_view(world.lease.token, &context, &view, &refusal) == KHAOZ_OK);
    REQUIRE(all_zero(refusal));
    return held_view(view);
}

} // namespace khaoz::test

#pragma once

#include "worlddata/nav/map_handles.hpp"

#include <doctest/doctest.h>

#include <memory>

namespace nav_test {

struct token {
    khaoz_worldstore_token value{};

    token() = default;
    token(const token&) = delete;
    token& operator=(const token&) = delete;
    ~token() {
        if (value)
            static_cast<void>(khaoz_nav_map_release(value));
    }

    [[nodiscard]] std::shared_ptr<const khaoz::worlddata::nav::view> hold() const {
        std::shared_ptr<const khaoz::worlddata::nav::view> result;
        REQUIRE(khaoz::worlddata::nav::acquire_view(value, result) == KHAOZ_OK);
        return result;
    }
};

} // namespace nav_test

#include "failing_allocations.hpp"
#include "map_open_folder.hpp"
#include "worlddata/map/generation_identity.hpp"
#include "worlddata/map/surface_session.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cstddef>
#include <memory>
#include <optional>
#include <string>
#include <variant>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;
using namespace map_trace;

template <typename Result> bool ran_out(const Result& result) {
    const auto* refused = std::get_if<refusal>(&result);
    if (refused == nullptr)
        return false;
    return refused->reason == refusal_reason::out_of_memory;
}

space_scope whole_map(std::span<const surface_role> roles) {
    space_scope scope;
    scope.minimum = {-900, -900};
    scope.maximum = {900, 900};
    scope.roles = roles;
    return scope;
}

} // namespace

TEST_SUITE_BEGIN("map_session_allocations");

TEST_CASE("a session reports every failed allocation and leaves the map whole for the next one") {
    const std::array roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};
    const auto scope = whole_map(roles);
    const auto stacked = fs::path("fixtures/map/maps/stacked");
    const auto place = text_of(stacked / "tiled");
    const auto document = bytes_of(stacked / "whole.json");
    bool one_file = false;
    SUBCASE("of a folder") {}
    SUBCASE("of one file") { one_file = true; }
    std::unique_ptr<open_map> map;
    std::optional<std::size_t> patches;
    const auto find_all = [&]() -> bool {
        auto opened = surface_session::open(map->lease(), scope);
        if (ran_out(opened))
            return true;
        auto& session = **std::get_if<std::unique_ptr<surface_session>>(&opened);
        const auto found = session.find();
        if (ran_out(found))
            return true;
        const auto* answer = std::get_if<found_patches>(&found);
        REQUIRE(answer != nullptr);
        REQUIRE(answer->status == find_status::complete);
        REQUIRE(answer->patches.size() == patches.value_or(answer->patches.size()));
        patches = answer->patches.size();
        return ran_out(session.read(answer->patches.back().key.view()));
    };
    khaoz::test::fail_each_allocation(
        [&] {
            // What a failed session had begun to read must not change the next answer.
            if (map)
                REQUIRE_FALSE(find_all());
            map = opened(one_file ? open_map::from_memory(document) : open_map::from_folder(place));
        },
        find_all);
    CHECK(patches.value_or(0) > 1);
}

TEST_CASE("a whole identity and a tile report every failed allocation") {
    const auto map = opened(open_map::from_folder(text_of(fs::path("fixtures/map/maps/river/tiled"))));
    authored_options options;
    options.builder_id = "b";
    options.builder_version = 1;
    options.options_hash = "o";
    options.resolver_version = 2;
    std::size_t length = 0;
    khaoz::test::fail_each_allocation([] {},
                                      [&] {
                                          const auto result = hash_generation_identity(map->lease(), "c", options);
                                          if (const auto* failure = std::get_if<map_tile_failure>(&result))
                                              return failure->first.reason == refusal_reason::out_of_memory;
                                          const auto* made = std::get_if<std::string>(&result);
                                          REQUIRE(made != nullptr);
                                          length = made->size();
                                          return false;
                                      });
    CHECK(length == 64);
}

TEST_SUITE_END();

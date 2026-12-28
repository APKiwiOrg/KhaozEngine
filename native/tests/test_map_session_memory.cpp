#include "counted_allocations.hpp"
#include "failing_allocations.hpp"
#include "map_open_folder.hpp"
#include "worlddata/map/generation_identity.hpp"
#include "worlddata/map/scoped_acquisition.hpp"
#include "worlddata/map/surface_session.hpp"

#include <doctest/doctest.h>

#include <array>
#include <chrono>
#include <cstddef>
#include <iostream>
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

TEST_CASE("failed scoped acquisitions release their draft facts and preserve the map" *
          doctest::test_suite("map_acquisition_allocations")) {
    constexpr std::array roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};
    space_scope scope;
    scope.minimum = {-1, -1};
    scope.maximum = {17, 17};
    scope.roles = roles;
    const auto document = bytes_of(fs::path("fixtures/map/maps/cave/whole.json"));
    const auto map = opened(open_map::from_memory(document));
    const auto run = [&]() {
        auto session = surface_session::open(map->lease(), scope);
        if (ran_out(session))
            return true;
        auto result = scoped_acquisition::acquire(**std::get_if<std::unique_ptr<surface_session>>(&session), {scope});
        if (ran_out(result))
            return true;
        const auto* window = std::get_if<std::shared_ptr<const scoped_acquisition>>(&result);
        REQUIRE(window != nullptr);
        CHECK((*window)->view().status == space_acquire_status::complete);
        CHECK_FALSE((*window)->view().reads.empty());
        return false;
    };
    REQUIRE_FALSE(run());
    khaoz::test::fail_each_allocation([] {}, run);
    CHECK_FALSE(run());
}

TEST_CASE("public cave window retains its acquired record closure" * doctest::test_suite("map_acquisition_probe")) {
    constexpr std::array roles{surface_role::support_floor};
    space_scope scope;
    scope.minimum = {-1, -1};
    scope.maximum = {17, 17};
    scope.roles = roles;
    const auto bytes = bytes_of(fs::path("fixtures/map/maps/cave/whole.json"));
    const auto map = opened(open_map::from_memory(bytes));
    auto session = surface_session::open(map->lease(), scope);
    REQUIRE(std::holds_alternative<std::unique_ptr<surface_session>>(session));
    const auto baseline = khaoz::test::live_bytes();
    khaoz::test::reset_peak_bytes();
    const auto start = std::chrono::steady_clock::now();
    const auto acquired =
        scoped_acquisition::acquire(**std::get_if<std::unique_ptr<surface_session>>(&session), {scope});
    const auto duration = std::chrono::duration<double>(std::chrono::steady_clock::now() - start);
    const auto peak = khaoz::test::peak_bytes() - baseline;
    const auto* view = std::get_if<std::shared_ptr<const scoped_acquisition>>(&acquired);
    REQUIRE(view != nullptr);
    CHECK((*view)->view().status == space_acquire_status::complete);
    CHECK((*view)->record_reads() > 0);
    std::cout << "map bytes=" << bytes.size() << " reads=" << (*view)->view().reads.size()
              << " records=" << (*view)->view().records.size() << " peak additional heap=" << peak
              << " seconds=" << duration.count() << '\n';
}

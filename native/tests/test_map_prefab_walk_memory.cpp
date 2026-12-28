#include "counted_allocations.hpp"
#include "failing_allocations.hpp"
#include "worlddata/map/prefab_walk.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cstddef>
#include <optional>
#include <string>
#include <string_view>
#include <utility>
#include <variant>

namespace {

using namespace khaoz::worlddata::map;
namespace counted = khaoz::test;

surface_patch make_patch(std::string_view id) {
    const auto input = std::string(R"({"key":{"surfaceId":")").append(id).append(R"(","slotX":"0","slotZ":"0"},
        "cellMinX":0,"cellMinZ":0,"width":1,"depth":1,"heights":"AAAAAAAAAAAAAAAAAAAAAA==",
        "cells":"AAAAAAAAAAA=","presence":"AAAAAAAAAAA=","cornerDependencies":[],"edgeSubdivisions":[],"records":[]})");
    auto decoded = decode_surface_patch(input, {id, 0, 0});
    REQUIRE(std::holds_alternative<surface_patch>(decoded));
    return std::get<surface_patch>(std::move(decoded));
}

std::optional<refusal> count(void* context, const prefab_occurrence&) noexcept {
    ++*static_cast<std::size_t*>(context);
    return std::nullopt;
}

void count_annotation(void* context, const prefab_reference&) noexcept { ++*static_cast<std::size_t*>(context); }

template <typename Run> void sweep(Run run) {
    bool completed = false;
    bool clean = true;
    counted::fail_each_allocation([] {},
                                  [&] {
                                      const auto baseline = counted::live_bytes();
                                      const auto code = [&]() -> std::optional<refusal_reason> {
                                          std::size_t visits = 0;
                                          const auto result = run(prefab_occurrence_visitor{&visits, count});
                                          if (result)
                                              return result->reason;
                                          completed = visits == 2;
                                          return std::nullopt;
                                      }();
                                      clean &= counted::live_bytes() == baseline;
                                      return code == refusal_reason::out_of_memory;
                                  });
    CHECK(completed);
    CHECK(clean);
}

} // namespace

TEST_CASE("child and support walks release scratch when ordering runs out of memory" *
          doctest::test_suite("map_prefab_walk_allocations")) {
    prefab_surface_child surface{};
    surface.patches.push_back(make_patch("z"));
    surface.patches.push_back(make_patch("a"));
    const prefab_child child{{"Surface", "floor"}, std::move(surface), {}, {}, "Surface"};
    const auto& patches = std::get<prefab_surface_child>(child.value).patches;
    sweep([&](prefab_occurrence_visitor visitor) { return walk_prefab_child(child, visitor); });
    sweep([&](prefab_occurrence_visitor visitor) { return walk_prefab_support({}, patches, {}, visitor); });
}

TEST_CASE("annotations and their borrowed scope need no scratch allocation" *
          doctest::test_suite("map_prefab_walk_allocations")) {
    prefab_roof_group group{"group", {{"World", "Record", "room"}}};
    const prefab_child child{{"RoofGroup", "group"}, std::move(group), {}, {}, "RoofGroup"};
    std::size_t visits = 0;
    const auto before = counted::scalar_allocations();
    walk_prefab_annotations(child, {&visits, count_annotation});
    const auto allocations = counted::scalar_allocations() - before;
    CHECK(allocations == 0);
    CHECK(visits == 1);
}

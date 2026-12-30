#include "counted_allocations.hpp"
#include "failing_allocations.hpp"
#include "map_trace_environment.hpp"
#include "worlddata/map/annotation_rules.hpp"
#include "worlddata/map/prefab_child_rules.hpp"

#include <doctest/doctest.h>

#include <chrono>
#include <cstddef>
#include <cstdint>
#include <iostream>
#include <memory>
#include <optional>
#include <string>
#include <string_view>
#include <variant>

namespace {

using namespace khaoz::worlddata::map;
namespace counted = khaoz::test;

constexpr prefab_transform identity{{0, 0, 0}, 0, 1};

prefab_marker disputed_marker() {
    return {2,         "dock", " ",      {1, -0.0F, 2}, 1,
            "landing", true,   {"", {}}, "Support",     prefab_marker_binding{"Space", "", 1, -2, -3},
            ""};
}

std::string patch_json(std::int64_t slot) {
    constexpr std::string_view body =
        R"(,"slotZ":"0"},"cellMinX":0,"cellMinZ":0,"width":1,"depth":1,)"
        R"("heights":"AAAAAAAAAAAAAAAAAAAAAA==","cells":"AAAAAAAAAAA=",)"
        R"("presence":"AAAAAAAAAAA=","cornerDependencies":[],"edgeSubdivisions":[],"records":[]})";
    std::string input = R"({"key":{"surfaceId":"floor","slotX":")";
    input.append(std::to_string(slot));
    input.push_back('"');
    input.append(body);
    return input;
}

surface_patch patch(std::int64_t slot) {
    auto result = decode_surface_patch(patch_json(slot), {"floor", slot, 0});
    REQUIRE(std::holds_alternative<surface_patch>(result));
    return std::get<surface_patch>(std::move(result));
}

template <typename Run> void sweep(Run run) {
    bool clean = true;
    counted::fail_each_allocation([] {},
                                  [&] {
                                      const auto baseline = counted::live_bytes();
                                      const bool exhausted = run();
                                      clean &= baseline == counted::live_bytes();
                                      return exhausted;
                                  });
    CHECK(clean);
}

bool exhausted(const std::optional<refusal>& error) { return error && error->reason == refusal_reason::out_of_memory; }

bool exhausted(const std::optional<prefab_child_refusal>& error) {
    if (!error)
        return false;
    if (const auto* findings = std::get_if<findings_refusal>(&*error))
        return findings->first.reason == refusal_reason::out_of_memory && findings->all.empty();
    return std::get<refusal>(*error).reason == refusal_reason::out_of_memory;
}

} // namespace

TEST_CASE("child validation drops duplicate indexes, encoded patches and marker findings on allocation failure" *
          doctest::test_suite("map_prefab_child_rule_allocations")) {
    prefab_surface_child surface{};
    surface.surface.id = "floor";
    surface.patches.push_back(patch(1));
    surface.patches.push_back(patch(0));
    prefab_child tile{{"Surface", "floor"}, std::move(surface), identity, {}, "Surface"};
    sweep([&] { return exhausted(validate_prefab_child(tile)); });
    std::get<prefab_surface_child>(tile.value).patches.push_back(patch(1));
    sweep([&] { return exhausted(validate_prefab_child(tile)); });

    const prefab_child marker{{"Marker", "dock"}, disputed_marker(), identity, {}, "Marker"};
    sweep([&] { return exhausted(validate_prefab_child(marker)); });

    const prefab_child slots{
        {"Storey", "deck"}, std::string_view("Deck"), identity, {{"x", {"World", "Record", " "}}}, "Storey"};
    sweep([&] { return exhausted(validate_prefab_slot_targets(slots)); });
}

TEST_CASE("annotation validation reports allocation failure without publishing partial fields or findings" *
          doctest::test_suite("map_prefab_child_rule_allocations")) {
    const auto marker = disputed_marker();
    sweep([&] {
        const auto result = validate_marker(marker);
        return result && result->first.reason == refusal_reason::out_of_memory && result->all.empty();
    });

    const prefab_shadow_exclusion shadow{"FixtureBox", {}, {}, {}, {}};
    const prefab_light light{1, "lamp", {}, {0, 0, 0}, {1, 1, 1}, 1, 2, true, shadow};
    const prefab_reference roof{"World", "Surface", "deck"};
    const prefab_roof_link link{"link", roof, {}, {}, 1};
    const prefab_roof_group group{"group", {roof}};
    sweep([&] { return exhausted(validate_light_shadow_exclusion(shadow, false)); });
    sweep([&] { return exhausted(validate_light(light)); });
    sweep([&] { return exhausted(validate_roof_reference(roof)); });
    sweep([&] { return exhausted(validate_roof_link(link)); });
    sweep([&] { return exhausted(validate_roof_group(group)); });
    sweep([&] { return exhausted(validate_prefab_reference({"7", "Placement", "roof"}, "$.roof")); });
}

TEST_CASE("surface validation admits distinct small patches within the prefab limit" *
          doctest::test_suite("map_prefab_child_rule_probe")) {
    const bool report = map_trace::environment("KE_MEASURE_CHILD_RULES").has_value();
    const std::size_t target = report ? 16 * 1024 * 1024 : 64 * 1024;
    prefab_surface_child surface{};
    surface.surface.id = "floor";
    std::size_t bytes = 0;
    for (std::int64_t slot = 0; bytes < target; ++slot) {
        const auto input = patch_json(slot);
        bytes += input.size() + 1;
        auto decoded = decode_surface_patch(input, {"floor", slot, 0});
        REQUIRE(std::holds_alternative<surface_patch>(decoded));
        surface.patches.push_back(std::get<surface_patch>(std::move(decoded)));
    }
    const auto count = surface.patches.size();
    const prefab_child child{{"Surface", "floor"}, std::move(surface), identity, {}, "Surface"};
    counted::reset_peak_bytes();
    const auto baseline = counted::live_bytes();
    const auto start = std::chrono::steady_clock::now();
    const auto error = validate_prefab_child(child);
    const auto elapsed = std::chrono::duration<double>(std::chrono::steady_clock::now() - start);
    const auto peak = counted::peak_bytes() - baseline;
    CHECK_FALSE(error.has_value());
    if (report)
        std::cout << "patch JSON bytes=" << bytes << " patches=" << count << " peak additional heap=" << peak
                  << " seconds=" << elapsed.count() << '\n';
}

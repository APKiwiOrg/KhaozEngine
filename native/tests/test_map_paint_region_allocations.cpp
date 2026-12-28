#include "failing_allocations.hpp"
#include "map_paint_region_fixture.hpp"

#include <doctest/doctest.h>

namespace {

using namespace khaoz::test::paint_fixture;

scene single_patch() {
    std::ifstream file("fixtures/map/paint-regions.tsv");
    REQUIRE(file.good());
    std::optional<scene> fixture;
    for (std::string line; std::getline(file, line);) {
        const auto row = fields(line);
        if (row[0] == "C" && row[2] == "single")
            fixture.emplace(row);
        else if (fixture && row[0] == "X")
            return std::move(*fixture);
        else if (fixture)
            fixture->add(row);
    }
    FAIL("the single-patch fixture is missing");
    std::terminate();
}

} // namespace

TEST_CASE("an interrupted paint compilation releases the draft and the same view can retry" *
          doctest::test_suite("map_paint_region_allocations")) {
    auto fixture = single_patch();
    const auto view = fixture.view();
    const auto clean = compile_paint_regions(view, fixture.target, fixture.limits);
    REQUIRE(std::holds_alternative<paint_region_set>(clean));
    const auto& expected = std::get<paint_region_set>(clean);
    REQUIRE_FALSE(expected.regions.empty());
    bool released = true;
    khaoz::test::fail_each_allocation([] {},
                                      [&] {
                                          const auto baseline = khaoz::test::live_bytes();
                                          const auto reason = [&] {
                                              const auto stopped =
                                                  compile_paint_regions(view, fixture.target, fixture.limits);
                                              if (const auto* error = std::get_if<refusal>(&stopped))
                                                  return std::optional(error->reason);
                                              return std::optional<refusal_reason>{};
                                          }();
                                          released &= khaoz::test::live_bytes() == baseline;
                                          return reason == refusal_reason::out_of_memory;
                                      });
    CHECK(released);
    const auto recovered = compile_paint_regions(view, fixture.target, fixture.limits);
    REQUIRE(std::holds_alternative<paint_region_set>(recovered));
    CHECK(std::get<paint_region_set>(recovered).digest == expected.digest);
}

TEST_CASE("prepared byte refusal leaves the next paint answer intact" *
          doctest::test_suite("map_paint_region_allocations")) {
    auto fixture = single_patch();
    const auto view = fixture.view();
    const auto stopped = compile_paint_regions(view, fixture.target, fixture.limits, {.prepared_bytes = 0});
    REQUIRE(std::holds_alternative<refusal>(stopped));
    const auto& error = std::get<refusal>(stopped);
    CHECK(error.reason == refusal_reason::work_capacity_exceeded);
    CHECK(error.budget().view() == "MaxPreparedBytes");
    CHECK(error.limit() == 0);
    CHECK(error.actual_count() > 0);
    const auto recovered = compile_paint_regions(view, fixture.target, fixture.limits);
    REQUIRE(std::holds_alternative<paint_region_set>(recovered));
    CHECK_FALSE(std::get<paint_region_set>(recovered).regions.empty());
}

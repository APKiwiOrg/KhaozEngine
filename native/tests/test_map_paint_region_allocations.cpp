#include "failing_allocations.hpp"
#include "map_paint_region_fixture.hpp"
#include "worlddata/map/paint_preparation.hpp"

#include <doctest/doctest.h>

namespace {

using namespace khaoz::test::paint_fixture;

scene patch_case(std::string_view name) {
    std::ifstream file("fixtures/map/paint-regions.tsv");
    REQUIRE(file.good());
    std::optional<scene> fixture;
    for (std::string line; std::getline(file, line);) {
        const auto row = fields(line);
        if (row[0] == "C" && row[2] == name)
            fixture.emplace(row);
        else if (fixture && row[0] == "X")
            return std::move(*fixture);
        else if (fixture)
            fixture->add(row);
    }
    FAIL("the paint fixture is missing");
    std::terminate();
}

} // namespace

TEST_CASE("an interrupted paint compilation releases the draft and the same view can retry" *
          doctest::test_suite("map_paint_region_allocations")) {
    auto fixture = patch_case("single");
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
    auto fixture = patch_case("single");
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

TEST_CASE("paint target copies remain charged through target compilation" *
          doctest::test_suite("map_paint_region_allocations")) {
    auto fixture = patch_case("target-copy-budget");
    const auto view = fixture.view();
    const auto result = compile_paint_regions(view, fixture.target, fixture.limits);
    const auto* painted = std::get_if<paint_region_set>(&result);
    REQUIRE(painted != nullptr);
    const auto faces = painted->regions.size();
    REQUIRE(faces > 2);
    constexpr auto copies = khaoz::worlddata::map::paint::preparation_bytes::target_copies;
    constexpr std::size_t compile_workspace = 1280;
    const auto byte_limit = faces * (compile_workspace + copies / 2);
    paint_face_work control_faces{faces - 1};
    const auto control = compile_paint_regions(view, fixture.target, fixture.limits, {.scene_faces = &control_faces});
    const auto* face_refusal = std::get_if<refusal>(&control);
    REQUIRE(face_refusal != nullptr);
    CHECK(face_refusal->budget().view() == "MaxPreparedFaces");

    paint_face_work bounded_faces{faces - 1};
    const auto bounded = compile_paint_regions(view, fixture.target, fixture.limits,
                                               {.prepared_bytes = byte_limit, .scene_faces = &bounded_faces});
    const auto* byte_refusal = std::get_if<refusal>(&bounded);
    REQUIRE(byte_refusal != nullptr);
    CHECK(byte_refusal->budget().view() == "MaxPreparedBytes");
    CHECK(byte_refusal->limit() == static_cast<std::int64_t>(byte_limit));
}

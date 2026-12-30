#include "failing_allocations.hpp"
#include "map_verified_asset_cases.hpp"
#include "worlddata/map/prefab_digest.hpp"
#include "worlddata/map/verified_assets.hpp"

namespace {

using namespace khaoz::worlddata::map;

} // namespace

TEST_CASE("a verified closure releases every typed payload on allocation failure" *
          doctest::test_suite("map_verified_asset_allocations")) {
    std::shared_ptr<const asset_graph> graph;
    map_verified_trace::visit([&](const auto& input) {
        if (input.group != "directed" || input.name != "73/valid")
            return true;
        graph = input.load();
        return false;
    });
    REQUIRE(graph);
    bool complete = false;
    bool unchanged = true;
    khaoz::test::fail_each_allocation([] {},
                                      [&] {
                                          const auto baseline = khaoz::test::live_bytes();
                                          const bool exhausted = [&] {
                                              const auto result = verify_assets(graph);
                                              if (const auto* error = std::get_if<refusal>(&result))
                                                  return error->reason == refusal_reason::out_of_memory;
                                              if (const auto* findings = std::get_if<findings_refusal>(&result))
                                                  return findings->first.reason == refusal_reason::out_of_memory;
                                              complete = true;
                                              return false;
                                          }();
                                          unchanged &= khaoz::test::live_bytes() == baseline;
                                          return exhausted;
                                      });
    CHECK(complete);
    CHECK(unchanged);
}

TEST_CASE("an effective frame digest releases its draft on allocation failure" *
          doctest::test_suite("map_verified_asset_allocations")) {
    constexpr effective_transform placement{1, -2, 3, 0.5, 2};
    constexpr effective_transform local{0.25, 4, -7, 0.125, 1};
    bool complete = false;
    bool unchanged = true;
    khaoz::test::fail_each_allocation([] {},
                                      [&] {
                                          const auto baseline = khaoz::test::live_bytes();
                                          const bool exhausted = [&] {
                                              const auto digest = prefab_frame_digest("captured", placement, local);
                                              if (const auto* error = std::get_if<refusal>(&digest))
                                                  return error->reason == refusal_reason::out_of_memory;
                                              complete = !std::get<std::string>(digest).empty();
                                              return false;
                                          }();
                                          unchanged &= khaoz::test::live_bytes() == baseline;
                                          return exhausted;
                                      });
    CHECK(complete);
    CHECK(unchanged);
}

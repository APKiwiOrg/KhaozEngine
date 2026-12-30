#include "counted_allocations.hpp"
#include "failing_allocations.hpp"
#include "map_prefab_inventory_trace.hpp"
#include "worlddata/map/effective_context.hpp"
#include "worlddata/map/prefab_document_rules.hpp"
#include "worlddata/map/verified_assets.hpp"

#include <doctest/doctest.h>

namespace {
using namespace map_prefab_inventory_trace;
namespace counted = khaoz::test;

template <typename Call> void sweep(Call call) {
    bool clean = true;
    counted::fail_each_allocation([] {},
                                  [&] {
                                      const auto baseline = counted::live_bytes();
                                      const bool refused = [&] {
                                          const auto result = call();
                                          const auto* failure = std::get_if<refusal>(&result);
                                          return failure && failure->reason == refusal_reason::out_of_memory;
                                      }();
                                      clean &= counted::live_bytes() == baseline;
                                      return refused;
                                  });
    CHECK(clean);
}
} // namespace

TEST_CASE("effective drafts release owned state on allocation failure" *
          doctest::test_suite("map_effective_children_allocations")) {
    const auto parsed = read_map_root(file("fixtures/map/maps/cave/whole.json"));
    REQUIRE(std::holds_alternative<std::shared_ptr<const map_root>>(parsed));
    const auto root = std::get<std::shared_ptr<const map_root>>(parsed);
    const auto verified = verify_assets(source(*root, "cave"));
    REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(verified));
    const auto assets = std::get<std::shared_ptr<const verified_assets>>(verified);
    sweep([&]() -> effective_enumeration_result {
        const auto result = prepare_prefab_document(*root, assets);
        if (const auto* error = std::get_if<prefab_child_refusal>(&result))
            if (const auto* detail = std::get_if<refusal>(error))
                return *detail;
        return std::shared_ptr<const effective_enumeration>{};
    });
    sweep([&] { return enumerate_effective_children(root, assets, {.metadata_only = true}); });
    sweep([&] { return enumerate_effective_children(root, assets); });
    const auto expanded = enumerate_effective_children(root, assets);
    REQUIRE(std::holds_alternative<std::shared_ptr<const effective_enumeration>>(expanded));
    const auto enumeration = std::get<std::shared_ptr<const effective_enumeration>>(expanded);
    sweep([&] { return build_effective_context(enumeration); });
}

#include "counted_allocations.hpp"
#include "failing_allocations.hpp"
#include "map_prefab_inventory_trace.hpp"
#include "worlddata/map/effective_product.hpp"
#include "worlddata/map/verified_assets.hpp"

#include <doctest/doctest.h>

#include <array>
#include <memory>
#include <string>
#include <string_view>

namespace {
using namespace map_prefab_inventory_trace;
namespace counted = khaoz::test;
} // namespace

TEST_CASE("an interrupted effective product releases its draft and can be retried" *
          doctest::test_suite("map_effective_product_allocations")) {
    const auto parsed = read_map_root(file("fixtures/map/maps/cave/whole.json"));
    REQUIRE(std::holds_alternative<std::shared_ptr<const map_root>>(parsed));
    const auto root = std::get<std::shared_ptr<const map_root>>(parsed);
    const auto verified = verify_assets(source(*root, "cave"));
    REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(verified));
    const auto assets = std::get<std::shared_ptr<const verified_assets>>(verified);
    const auto lights = std::make_shared<const std::array<prefab_light, 1>>(
        std::array<prefab_light, 1>{{{1, "point", {}, {2, 3, 4}, {1, 1, 1}, 1, 2, true, {}}}});
    effective_enumeration_options options;
    auto& authored = options.authored;
    authored.backing = lights;
    authored.lights = std::span(*lights);
    authored.markers.emplace();
    authored.placements.emplace();
    authored.instances.emplace();
    authored.transfers.emplace();
    authored.attachments.emplace();
    authored.roofs.emplace();
    authored.roof_links.emplace();
    authored.roof_groups.emplace();
    authored.water_bodies.emplace();
    authored.water_media.emplace();
    authored.transforms.emplace();
    authored.geometry.surfaces.emplace();
    authored.geometry.patches.emplace();
    const auto enumerated = enumerate_effective_children(root, assets, options);
    REQUIRE(std::holds_alternative<std::shared_ptr<const effective_enumeration>>(enumerated));
    const auto built = build_effective_context(std::get<std::shared_ptr<const effective_enumeration>>(enumerated));
    REQUIRE(std::holds_alternative<std::shared_ptr<const effective_context>>(built));
    const auto context = std::get<std::shared_ptr<const effective_context>>(built);

    const auto first = build_effective_product(context);
    REQUIRE(std::holds_alternative<std::shared_ptr<const effective_product>>(first));
    const std::string expected(std::get<std::shared_ptr<const effective_product>>(first)->annotation_digest());
    REQUIRE_FALSE(expected.empty());
    bool all_drafts_released = true;
    counted::fail_each_allocation([] {},
                                  [&] {
                                      const auto baseline = counted::live_bytes();
                                      const auto refused = [&] {
                                          const auto result = build_effective_product(context);
                                          const auto* failure = std::get_if<refusal>(&result);
                                          return failure && failure->reason == refusal_reason::out_of_memory;
                                      }();
                                      all_drafts_released &= counted::live_bytes() == baseline;
                                      return refused;
                                  });
    CHECK(all_drafts_released);
    const auto after = build_effective_product(context);
    REQUIRE(std::holds_alternative<std::shared_ptr<const effective_product>>(after));
    CHECK(std::get<std::shared_ptr<const effective_product>>(after)->annotation_digest() == expected);
}

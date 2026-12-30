#include "counted_allocations.hpp"
#include "failing_allocations.hpp"
#include "map_prefab_inventory_trace.hpp"
#include "worlddata/map/foliage_pack_source.hpp"

#include <doctest/doctest.h>

namespace {
using namespace map_prefab_inventory_trace;
namespace counted = khaoz::test;

template <typename Call, typename Refused> void sweep(Call call, Refused refused) {
    bool clean = true;
    counted::fail_each_allocation([] {},
                                  [&] {
                                      const auto live = counted::live_bytes();
                                      const bool failed = refused(call());
                                      clean &= counted::live_bytes() == live;
                                      return failed;
                                  });
    CHECK(clean);
}
} // namespace

TEST_CASE("foliage pack allocation refusals release the read and permit the next lookup" *
          doctest::test_suite("map_foliage_pack_allocations")) {
    const auto opened = open_map::from_folder("fixtures/map/maps/shore/tiled");
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
    const auto& map = *std::get<std::unique_ptr<open_map>>(opened);
    const auto lease = std::make_shared<const map_lease>(map.lease());
    const auto raw = foliage::foliage_pack_source::open(lease);
    REQUIRE(std::holds_alternative<std::shared_ptr<const foliage::foliage_pack_source>>(raw));
    const auto source = std::get<std::shared_ptr<const foliage::foliage_pack_source>>(raw);
    const auto* bank = source->find_layer("bank");
    REQUIRE(bank != nullptr);
    REQUIRE_FALSE(bank->chunks.empty());
    const auto key = bank->chunks.front().key;
    const auto load = [&] {
        std::uint64_t reads = 0;
        return source->read("bank", key, reads);
    };
    REQUIRE(load().status == foliage::density_read_status::found);
    sweep([&] { return foliage::foliage_pack_source::open(lease); },
          [](const auto& result) {
              const auto* error = std::get_if<refusal>(&result);
              return error && error->reason == refusal_reason::out_of_memory;
          });
    sweep(load, [](const auto& result) { return result.status == foliage::density_read_status::out_of_memory; });
    REQUIRE(load().status == foliage::density_read_status::found);
}

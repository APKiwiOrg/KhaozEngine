#include "khaoz/khaoz_producers.h"
#include "producer_result_fixture.hpp"
#include "tiles_cover_fixture.hpp"
#include "tiles_handover_fixture.hpp"

#include <doctest/doctest.h>

#include <span>
#include <string>

namespace {

namespace test = khaoz::test;

/// Two planted regions, a lease of their world and a call for the first.
struct cover_call {
    explicit cover_call(float spacing = 2.0F) {
        auto layer = test::cover::grass_on();
        layer.spacing = spacing;
        const auto publication = world.prepare_world(test::cover::planted_world({{0, 0}, {1, 0}}, {layer}));
        world.publish(publication);
        desc.byte_size = sizeof(desc);
        desc.abi_version = khaoz_native_abi_version();
        desc.context = publication.context;
        khaoz_worldstore_lease_info info{};
        REQUIRE(khaoz_worldstore_lease_current(world.token(), &info) == KHAOZ_OK);
        lease.token = info.lease;
    }

    khaoz_status run() { return khaoz_producers_ground_cover(lease.token, &desc, result.out()); }

    test::handover_document world;
    test::RetainedLease lease;
    khaoz_producers_ground_cover_desc desc{};
    test::producer_answer<khaoz_producers_ground_cover_result> result;
};

} // namespace

TEST_SUITE_BEGIN("RenderProducersGroundCover");

TEST_CASE("a ground cover door answers the plants of a region with their model names") {
    cover_call call;

    REQUIRE(call.run() == KHAOZ_OK);
    REQUIRE(call.result->plant_count > 0);
    REQUIRE(call.result->model_count == 1);
    const auto& name = call.result->models[0];
    const std::span text(call.result->text, call.result->text_length);
    const auto units = text.subspan(name.offset, name.count);
    CHECK(std::u16string(units.begin(), units.end()) == u"grass");
    const std::span plants(call.result->plants, call.result->plant_count);
    for (const auto& plant : plants) {
        // The translation row of the transform is the place of the plant.
        CHECK(plant.transform[12] == plant.position[0]);
        CHECK(plant.transform[14] == plant.position[2]);
        CHECK(plant.model == 0);
    }
}

TEST_CASE("plants stay as they are until their release, without the lease and beside another result") {
    cover_call call;
    REQUIRE(call.run() == KHAOZ_OK);
    const auto& first = call.result;
    REQUIRE(first->plant_count > 0);
    const auto plants = test::bytes_of(first->plants, first->plant_count);
    const auto text = test::bytes_of(first->text, first->text_length);

    call.desc.rx = 1;
    test::producer_answer<khaoz_producers_ground_cover_result> second;
    REQUIRE(khaoz_producers_ground_cover(call.lease.token, &call.desc, second.out()) == KHAOZ_OK);
    REQUIRE(call.lease.release() == KHAOZ_OK);
    static_cast<void>(call.world.abandon());
    CHECK(test::bytes_of(first->plants, first->plant_count) == plants);
    CHECK(second.end() == KHAOZ_OK);
    CHECK(test::bytes_of(first->plants, first->plant_count) == plants);
    CHECK(test::bytes_of(first->text, first->text_length) == text);
    CHECK(call.result.end() == KHAOZ_OK);
}

TEST_CASE("a check of ground cover answers without a result") {
    cover_call call;
    call.desc.flags = KHAOZ_PRODUCERS_GROUND_COVER_CHECK_ONLY;

    CHECK(call.run() == KHAOZ_OK);
    CHECK(call.result->token == 0);
    CHECK(call.result->plants == nullptr);
    CHECK(call.result->plant_count == 0);
}

TEST_CASE("a layer that only the managed build serves answers unsupported, to a check as well") {
    cover_call call(0.0F);
    CHECK(call.run() == KHAOZ_ERROR_UNSUPPORTED);
    CHECK(call.result.untouched());
    call.desc.flags = KHAOZ_PRODUCERS_GROUND_COVER_CHECK_ONLY;
    CHECK(call.run() == KHAOZ_ERROR_UNSUPPORTED);
    CHECK(call.result.untouched());
}

TEST_CASE("a refused ground cover call writes nothing") {
    cover_call call;
    auto expected = KHAOZ_ERROR_INVALID_ARGUMENT;
    SUBCASE("a lineage of another world") { call.desc.context.expected_lineage += 1; }
    SUBCASE("an unknown flag") { call.desc.flags = 4; }
    SUBCASE("a lease that has ended") {
        REQUIRE(call.lease.release() == KHAOZ_OK);
        expected = KHAOZ_ERROR_STALE_HANDLE;
    }
    CHECK(call.run() == expected);
    CHECK(call.result.untouched());
}

TEST_SUITE_END();

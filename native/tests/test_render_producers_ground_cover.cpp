#include "khaoz/khaoz_producers.h"
#include "tiles_cover_fixture.hpp"
#include "tiles_handover_fixture.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <span>
#include <vector>

namespace {

namespace test = khaoz::test;

/// One planted region, its lease and buffers that hold every plant.
struct cover_call {
    explicit cover_call(float spacing = 2.0F) {
        auto layer = test::cover::grass_on();
        layer.spacing = spacing;
        const auto publication = world.prepare_world(test::cover::planted_world({{0, 0}}, {layer}));
        world.publish(publication);
        desc.byte_size = sizeof(desc);
        desc.abi_version = khaoz_native_abi_version();
        desc.context = publication.context;
        khaoz_worldstore_lease_info info{};
        REQUIRE(khaoz_worldstore_lease_current(world.token(), &info) == KHAOZ_OK);
        lease.token = info.lease;
        plants.resize(2048);
        buffers.plant_stride = sizeof(khaoz_producers_cover_plant);
        buffers.model_stride = sizeof(khaoz_producers_text_range);
        bind();
    }

    void bind() {
        buffers.plants = plants.data();
        buffers.models = models.data();
        buffers.text = text.data();
        buffers.plant_capacity = static_cast<std::uint32_t>(plants.size());
        buffers.model_capacity = static_cast<std::uint32_t>(models.size());
        buffers.text_capacity = static_cast<std::uint32_t>(text.size());
    }

    khaoz_status run() { return khaoz_producers_ground_cover(lease.token, &desc, &buffers, &result); }

    bool wrote_no_row() const {
        const auto zero = [](std::span<const std::byte> bytes) {
            return std::ranges::all_of(bytes, [](std::byte value) { return value == std::byte{0}; });
        };
        return zero(std::as_bytes(std::span{plants})) && zero(std::as_bytes(std::span{models})) &&
               zero(std::as_bytes(std::span{text}));
    }

    test::handover_document world;
    test::RetainedLease lease;
    std::vector<khaoz_producers_cover_plant> plants;
    std::vector<khaoz_producers_text_range> models = std::vector<khaoz_producers_text_range>(4);
    std::vector<std::uint16_t> text = std::vector<std::uint16_t>(64);
    khaoz_producers_ground_cover_desc desc{};
    khaoz_producers_ground_cover_buffers buffers{};
    khaoz_producers_ground_cover_result result{};
};

} // namespace

TEST_SUITE_BEGIN("RenderProducersGroundCover");

TEST_CASE("a ground cover door answers the plants of a region with their model names") {
    cover_call call;

    REQUIRE(call.run() == KHAOZ_OK);
    REQUIRE(call.result.plant_count > 0);
    REQUIRE(call.result.model_count == 1);
    CHECK(std::u16string(call.text.begin() + call.models[0].offset,
                         call.text.begin() + call.models[0].offset + call.models[0].count) == u"grass");
    const std::span plants = std::span{call.plants}.first(call.result.plant_count);
    for (const auto& plant : plants) {
        // The translation row of the transform is the place of the plant.
        CHECK(plant.transform[12] == plant.position[0]);
        CHECK(plant.transform[14] == plant.position[2]);
        CHECK(plant.model == 0);
    }
}

TEST_CASE("a check of ground cover writes no row") {
    cover_call call;
    call.desc.flags = KHAOZ_PRODUCERS_GROUND_COVER_CHECK_ONLY;

    CHECK(call.run() == KHAOZ_OK);
    CHECK(call.wrote_no_row());
}

TEST_CASE("a layer that only the managed build serves answers unsupported, to a check as well") {
    cover_call call(0.0F);
    CHECK(call.run() == KHAOZ_ERROR_UNSUPPORTED);
    call.desc.flags = KHAOZ_PRODUCERS_GROUND_COVER_CHECK_ONLY;
    CHECK(call.run() == KHAOZ_ERROR_UNSUPPORTED);
    CHECK(call.wrote_no_row());
}

TEST_CASE("a ground cover door refuses and writes no row") {
    cover_call call;

    SUBCASE("a short plant buffer reports the counts it needs") {
        call.plants.resize(1);
        call.bind();
        CHECK(call.run() == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        CHECK(call.result.plant_count > 1);
        CHECK(call.result.model_count == 1);
        CHECK(call.wrote_no_row());
    }

    SUBCASE("a lineage of another world") {
        call.desc.context.expected_lineage += 1;
        CHECK(call.run() != KHAOZ_OK);
        CHECK(call.wrote_no_row());
    }

    SUBCASE("an unknown flag") {
        call.desc.flags = 4;
        CHECK(call.run() == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(call.wrote_no_row());
    }
}

TEST_SUITE_END();

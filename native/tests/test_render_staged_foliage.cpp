#include "khaoz/khaoz_assets.h"
#include "render/asset_checks.hpp"
#include "render/foliage_anchor.hpp"
#include "render_staged_assets_fixture.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <span>
#include <vector>

namespace {
using khaoz::gpu::test::ok;
using namespace khaoz::render::test;

constexpr uint64_t batch_key = 42;
constexpr khaoz::render::anchor_position far_out{65539, -4, -32770};

// Two casting patches around one that does not cast.
struct meadow {
    std::array<std::array<float, 24>, 6> instances{};
    std::array<khaoz_assets_foliage_patch, 3> patches{};

    meadow() {
        float value = 0.5F;
        for (auto& instance : instances)
            for (auto& lane : instance)
                lane = value++;
        constexpr std::array<uint32_t, 3> counts{2, 1, 3};
        uint32_t first = 0;
        for (std::size_t index = 0; index < patches.size(); ++index) {
            auto& patch = patches.at(index);
            patch.mesh_key = first_mesh_key;
            patch.first_instance = first;
            patch.instance_count = counts.at(index);
            patch.flags = index == 1 ? 0U : uint32_t{KHAOZ_ASSETS_FOLIAGE_CASTS_SHADOWS};
            first += patch.instance_count;
        }
    }

    [[nodiscard]] khaoz_assets_foliage_batch_desc desc(bool anchored) const {
        khaoz_assets_foliage_batch_desc result{sizeof(result),
                                               KHAOZ_ASSETS_DESCRIPTOR_VERSION,
                                               batch_key,
                                               instances.data(),
                                               patches.data(),
                                               static_cast<uint32_t>(instances.size()),
                                               sizeof(instances),
                                               static_cast<uint32_t>(patches.size()),
                                               sizeof(patches),
                                               0,
                                               0,
                                               {}};
        if (anchored) {
            result.flags = KHAOZ_ASSETS_FOLIAGE_ANCHORED;
            std::ranges::copy(far_out, result.anchor);
        }
        return result;
    }
};

token begin_batch(const staged_scene& stage, const khaoz_assets_foliage_batch_desc& plain) {
    const auto desc = without_streams(plain);
    auto staged = staged_request(KHAOZ_ASSETS_FOLIAGE_BATCH);
    staged.foliage_batch = &desc;
    return stage.begin(staged);
}

void check_staged_batch(const staged_scene& stage) {
    const auto renderer = stage.scene.renderer;
    auto& assets = stage.state().assets;
    const auto& store = assets.foliage();
    const meadow plants;
    const auto instances = std::as_bytes(std::span{plants.instances});
    for (const bool anchored : {false, true}) {
        const auto desc = plants.desc(anchored);
        token plain{};
        ok(khaoz_assets_foliage_batch_create(renderer, &desc, &plain, nullptr));
        CHECK(store.unclaimed_upload(plain) == instances.size());
        ok(khaoz_assets_foliage_batch_unpublish(renderer, plain, nullptr));
        // 20 bytes end inside a transform and inside what follows it.
        for (const std::size_t piece : {std::size_t{20}, instances.size()}) {
            const auto batch = begin_batch(stage, desc);
            stage.write_all(batch, KHAOZ_ASSETS_STREAM_INSTANCES, instances, piece);
            CHECK(assets.foliage_for_packet(batch_key).token == 0);
            CHECK(store.batch(batch).token == 0);
            const auto packed = khaoz::render::newest_asset();
            ok(stage.publish(batch, publication(batch_key, 0)));
            {
                // The patches of a frame packed before the publication were never held against this batch.
                const khaoz::render::asset_store::packet_hold hold{assets, packed};
                CHECK(assets.foliage_for_packet(batch_key).token == 0);
            }

            const auto expected = store.batch(plain);
            const auto actual = assets.foliage_for_packet(batch_key);
            REQUIRE(actual.token == batch);
            CHECK(std::ranges::equal(std::as_bytes(actual.patches), std::as_bytes(expected.patches)));
            CHECK(std::ranges::equal(actual.rest->plants(), expected.rest->plants()));
            CHECK(actual.rest->plants().size() == 5);
            CHECK(std::ranges::equal(stage.read(batch, KHAOZ_ASSETS_STREAM_INSTANCES, instances.size()), instances));
            // The host counted these bytes itself, one update after the other.
            CHECK(store.unclaimed_upload(batch) == 0);
            CHECK((actual.anchor != nullptr) == anchored);
            CHECK((expected.anchor != nullptr) == anchored);
            if (anchored) {
                CHECK(actual.anchor->position == far_out);
                CHECK(expected.anchor->position == far_out);
                CHECK(actual.anchor->set.borrow().id() != 0);
            }
            stage.release({batch});
            expect_stale_release(stage.scene, KHAOZ_ASSETS_FOLIAGE_BATCH, batch);
        }
        stage.release({plain});
    }
}

TEST_SUITE("RenderStagedFoliage") {
    TEST_CASE("AnAnchorIsRoundedOnceFromTheRenderOrigin") {
        // Both terms are exact in double alone, and their rounded difference is not the difference of rounded ones.
        const auto block = khaoz::render::anchor_block({16777217, -3, 1}, {16777216.0F, 0.25F, 1.0F});
        CHECK(block.relative == std::array<float, 4>{1.0F, -3.25F, 0.0F, 0.0F});
        CHECK(block.absolute == std::array<float, 4>{16777216.0F, -3.0F, 1.0F, 0.0F});
    }

    TEST_CASE("PlantsInPiecesEqualTheirPlainLoad") { with_staged_scene(check_staged_batch); }

    TEST_CASE("ARefusedBatchNamesItsFieldAndCanBeTriedAgain") {
        with_staged_scene([](const staged_scene& stage) {
            const auto renderer = stage.scene.renderer;
            const meadow plants;
            const auto instances = std::as_bytes(std::span{plants.instances});
            khaoz_render_refusal refusal{};
            const auto begin_refuses = [&](auto edit, khaoz_assets_field field) {
                auto desc = without_streams(plants.desc(true));
                edit(desc);
                auto staged = staged_request(KHAOZ_ASSETS_FOLIAGE_BATCH);
                staged.foliage_batch = &desc;
                token begun = 1;
                CHECK(khaoz_assets_staged_begin(renderer, &staged, &begun, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
                CHECK(begun == 0);
                return field_refused(refusal, field);
            };
            CHECK(begin_refuses([](auto& desc) { desc.caller_key = 5; }, KHAOZ_ASSETS_CALLER_KEY) == values{0, 5});
            CHECK(begin_refuses([&](auto& desc) { desc.instances = plants.instances.data(); },
                                KHAOZ_ASSETS_INSTANCES) == values{0, 1});
            CHECK(begin_refuses([](auto& desc) { desc.instance_bytes -= 4; }, KHAOZ_ASSETS_INSTANCE_BYTES) ==
                  values{sizeof(plants.instances), sizeof(plants.instances) - 4});
            CHECK(begin_refuses([](auto& desc) { desc.flags = 0; }, KHAOZ_ASSETS_ANCHOR) ==
                  values{0, static_cast<uint64_t>(far_out[0])});

            const auto batch = begin_batch(stage, plants.desc(true));
            constexpr float infinite = std::numeric_limits<float>::infinity();
            auto broken = plants.instances;
            broken[3][23] = infinite;
            CHECK(stage.write(batch, KHAOZ_ASSETS_STREAM_INSTANCES, 0, std::as_bytes(std::span{broken}), &refusal) ==
                  KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(field_refused(refusal, KHAOZ_ASSETS_INSTANCES) == values{0, std::bit_cast<uint32_t>(infinite)});
            ok(stage.write(batch, KHAOZ_ASSETS_STREAM_INSTANCES, 0, instances.first(instances.size() - 4)));
            CHECK(stage.publish(batch, publication(batch_key, 0), &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(refused(refusal, KHAOZ_ASSETS_REASON_INCOMPLETE, KHAOZ_ASSETS_STREAM_INSTANCES) ==
                  values{instances.size(), instances.size() - 4});
            ok(stage.write(batch, KHAOZ_ASSETS_STREAM_INSTANCES, instances.size() - 4, instances.last(4)));

            CHECK(stage.publish(batch, publication(0, 0), &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(field_refused(refusal, KHAOZ_ASSETS_CALLER_KEY) == values{1, 0});
            CHECK(stage.publish(batch, publication(batch_key, 9), &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(field_refused(refusal, KHAOZ_ASSETS_REFERENCE) == values{0, 9});
            const auto desc = plants.desc(false);
            token holder{};
            ok(khaoz_assets_foliage_batch_create(renderer, &desc, &holder, nullptr));
            CHECK(stage.publish(batch, publication(batch_key, 0), &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(refusal.reason == KHAOZ_ASSETS_REASON_DUPLICATE_KEY);
            stage.release({holder});
            ok(stage.publish(batch, publication(batch_key, 0)));
            CHECK(std::ranges::equal(stage.read(batch, KHAOZ_ASSETS_STREAM_INSTANCES, instances.size()), instances));
            std::vector<std::byte> bytes(instances.size());
            CHECK(khaoz_assets_stream_read(renderer, batch, KHAOZ_ASSETS_STREAM_VERTICES, bytes.data(),
                                           static_cast<uint32_t>(bytes.size()),
                                           &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(field_refused(refusal, KHAOZ_ASSETS_STREAM) == values{0, KHAOZ_ASSETS_STREAM_VERTICES});
            stage.release({batch});
        });
    }

    TEST_CASE("ACancelledBatchGoesAtEveryPoint") {
        with_staged_scene([](const staged_scene& stage) {
            const meadow plants;
            const auto instances = std::as_bytes(std::span{plants.instances});
            const auto untouched = begin_batch(stage, plants.desc(true));
            const auto half = begin_batch(stage, plants.desc(true));
            ok(stage.write(half, KHAOZ_ASSETS_STREAM_INSTANCES, 0, instances.first(100)));
            const auto written = begin_batch(stage, plants.desc(false));
            ok(stage.write(written, KHAOZ_ASSETS_STREAM_INSTANCES, 0, instances));
            stage.release({untouched, half, written});
            for (const auto batch : {untouched, half, written})
                expect_stale_release(stage.scene, KHAOZ_ASSETS_FOLIAGE_BATCH, batch);

            // The renderer goes with these open.
            ok(stage.write(begin_batch(stage, plants.desc(true)), KHAOZ_ASSETS_STREAM_INSTANCES, 0,
                           instances.first(100)));
            const auto open = begin_batch(stage, plants.desc(true));
            ok(stage.write(open, KHAOZ_ASSETS_STREAM_INSTANCES, 0, instances));
            ok(stage.publish(open, publication(batch_key, 0)));
        });
    }
}

#if defined(__APPLE__)
TEST_SUITE("RenderAssetsMetal") {
    TEST_CASE("MetalStagesTheSamePlants") {
        metal_test_device device;
        {
            const staged_scene stage(device.id, true);
            check_staged_batch(stage);
        }
        device.close();
    }
}
#endif
} // namespace

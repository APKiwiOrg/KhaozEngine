#include "common/fp_scope.hpp"
#include "producer_result_fixture.hpp"
#include "window_plant_producer_fixture.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <latch>
#include <limits>
#include <memory>
#include <optional>
#include <thread>
#include <vector>

namespace {

using namespace khaoz::worlddata;
using namespace khaoz::test;
using answer = producer_answer<khaoz_producers_window_plants_result>;

std::size_t check_parity(std::uint64_t window, const khaoz_producers_window_plants_desc& settings,
                         const answer& result) {
    std::optional<prepared_plant_chunk> share;
    REQUIRE(share_plant_chunk(window, settings.chunk, share) == KHAOZ_OK);
    if (!share) {
        FAIL("A successful share must contain a plant chunk");
        return 0;
    }
    const auto& plants = share->view();
    const khaoz::fp::FpScope scope;
    const auto expanded = expand_window_plants(plants, {settings.models, settings.model_count});
    const auto desc = expanded_plant_desc(plants, expanded, settings);
    std::vector<khaoz_producers_foliage_packed> packed(desc.instance_count);
    std::vector<khaoz_producers_foliage_patch> patches(desc.instance_count);
    std::vector<std::uint32_t> order(desc.instance_count);
    const khaoz_producers_foliage_buffers buffers{packed.data(),          order.data(),        patches.data(),
                                                  desc.instance_count,    desc.instance_count, sizeof(packed.front()),
                                                  sizeof(patches.front())};
    khaoz_producers_foliage_result counts{};
    khaoz_producers_foliage_refusal refusal{};
    REQUIRE(khaoz_producers_foliage_patches(&desc, &buffers, &counts, &refusal) == KHAOZ_OK);
    REQUIRE(result->instance_count == counts.instance_count);
    REQUIRE(result->patch_count == counts.patch_count);
    CHECK(std::ranges::equal(result->anchor, plants.anchor));
    CHECK(bytes_of(result->packed, result->instance_count) == bytes_of(packed.data(), counts.instance_count));
    CHECK(bytes_of(result->patches, result->patch_count) == bytes_of(patches.data(), counts.patch_count));
    return result->instance_count;
}

std::shared_ptr<map::window_plant_chunk> two_plants() {
    auto chunk = make_test_plant_chunk();
    chunk->columns.transforms = {test_plant_at({0.0F, 0.0F, 0.0F}), test_plant_at({1.0F, 1.0F, 1.0F})};
    chunk->columns.ranks = {0.4F, 0.4F};
    chunk->columns.model_indices = {1, 0};
    chunk->models = {1, 0};
    return chunk;
}

void check_refused(const test_plant_window& window, const khaoz_producers_window_plants_desc& desc,
                   const khaoz_producers_window_plant_refusal& expected) {
    constexpr auto token = std::numeric_limits<khaoz_producers_token>::max();
    khaoz_producers_window_plants_result result{};
    result.token = token;
    REQUIRE(khaoz_producers_window_plants(window.token, &desc, &result) == KHAOZ_ERROR_INVALID_ARGUMENT);
    CHECK(result.token == token);
    CHECK(result.refusal.reason == expected.reason);
    CHECK(result.refusal.row == expected.row);
    CHECK(result.refusal.part == expected.part);
}

} // namespace

TEST_SUITE("RenderProducersWindowPlants") {
    TEST_CASE("prepared map chunks pack in expanded order with the same bytes") {
        prepared_window_fixture window;
        const window_plant_bindings bindings;
        REQUIRE(window.models.size() == bindings.models.size());
        std::size_t made = 0;
        for (std::uint32_t chunk = 0; chunk < window.chunk_count; ++chunk) {
            CAPTURE(chunk);
            const auto desc = bindings.desc(chunk);
            answer result;
            REQUIRE(khaoz_producers_window_plants(window.token, &desc, result.out()) == KHAOZ_OK);
            made += check_parity(window.token, desc, result);
        }
        CHECK(made > 0);
    }

    TEST_CASE("far anchored plants keep their absolute cell and round their relative transform once") {
        constexpr std::array<std::int64_t, 3> anchor{16'777'217, -16'777'217, 20'000'001};
        auto chunk = two_plants();
        chunk->columns.model_indices = {1, 1, 1};
        chunk->columns.ranks.push_back(chunk->columns.ranks.front());
        auto& left = chunk->columns.transforms[0].rows[3];
        auto& right = chunk->columns.transforms[1].rows[3];
        left[2] = right[2];
        auto space = plant_space::world;
        SUBCASE("world roots are used even when both relative roots round to the same float") {
            left[0] = std::nextafter(8.0F, 0.0F);
            right[0] = 8.0F;
        }
        SUBCASE("local roots choose a cell after adding the anchor") {
            space = plant_space::anchor_local;
            left[0] = 6.0F;
            right[0] = 7.0F;
        }
        auto same_cell = chunk->columns.transforms.front();
        same_cell.rows[3][1] = 4.0F;
        chunk->columns.transforms.push_back(same_cell);
        const test_plant_window window(chunk, space, anchor);
        const window_plant_bindings bindings;
        const auto desc = bindings.desc(0);
        answer result;
        REQUIRE(khaoz_producers_window_plants(window.token, &desc, result.out()) == KHAOZ_OK);
        REQUIRE(check_parity(window.token, desc, result) == 3);
        REQUIRE(result->patch_count == 2);
        CHECK(result->patches[0].instance_count == 2);
        CHECK(result->packed[0].model[13] < result->packed[1].model[13]);
    }

    TEST_CASE("a chunk without rows gets an empty result token whatever its bindings hold") {
        window_plant_bindings bindings;
        bindings.models[0] = {};
        for (auto& mesh : bindings.meshes)
            mesh.state = KHAOZ_PRODUCERS_FOLIAGE_MESH_ABSENT;
        const test_plant_window window(make_test_plant_chunk());
        const auto desc = bindings.desc(0);
        answer result;
        REQUIRE(khaoz_producers_window_plants(window.token, &desc, result.out()) == KHAOZ_OK);
        CHECK(result->instance_count == 0);
        CHECK(result->patch_count == 0);
        CHECK(result->packed == nullptr);
        CHECK(result->patches == nullptr);
        CHECK(result.end() == KHAOZ_OK);
    }

    TEST_CASE("window and chunk refusals propagate without changing the result") {
        prepared_window_fixture window;
        const window_plant_bindings bindings;
        auto desc = bindings.desc(0);
        answer result;
        REQUIRE(khaoz_producers_window_plants(window.token, &desc, result.out()) == KHAOZ_OK);
        const auto other_kind = result->token;
        answer refused;
        CHECK(khaoz_producers_window_plants(other_kind, &desc, refused.out()) == KHAOZ_ERROR_WRONG_KIND);
        CHECK(refused.untouched());
        desc.chunk = window.chunk_count;
        CHECK(khaoz_producers_window_plants(window.token, &desc, refused.out()) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refused.untouched());
        desc.chunk = 0;
        REQUIRE(window.owner()->drop(desc.chunk) == KHAOZ_OK);
        const auto token = window.token;
        CHECK(khaoz_producers_window_plants(token, &desc, refused.out()) == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(refused.untouched());
        window.release();
        desc.chunk = window.chunk_count;
        CHECK(khaoz_producers_window_plants(token, &desc, refused.out()) == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(refused.untouched());
    }

    TEST_CASE("invalid window descriptors write no result") {
        const test_plant_window window(two_plants());
        window_plant_bindings bindings;
        auto desc = bindings.desc(0);
        answer result;
        REQUIRE(khaoz_producers_window_plants(window.token, &desc, result.out()) == KHAOZ_OK);
        auto expected = KHAOZ_ERROR_INVALID_ARGUMENT;
        SUBCASE("descriptor size") { --desc.byte_size; }
        SUBCASE("ABI version") {
            desc.abi_version = 0;
            expected = KHAOZ_ERROR_UNSUPPORTED;
        }
        SUBCASE("model stride") { --desc.model_stride; }
        SUBCASE("mesh stride") { --desc.mesh_stride; }
        SUBCASE("model table") { desc.models = nullptr; }
        SUBCASE("mesh table") { desc.meshes = nullptr; }
        SUBCASE("part table") { bindings.models[0].parts = nullptr; }
        SUBCASE("casts flag") { bindings.models[0].casts_shadows = 2; }
        SUBCASE("mesh state") { bindings.meshes[0].state = 3; }
        SUBCASE("zero cell size") { desc.patch_size = 0.0F; }
        SUBCASE("invalid cell size") { desc.patch_size = std::numeric_limits<float>::infinity(); }
        CHECK(khaoz_producers_window_plants(window.token, &desc, result.out()) == expected);
        CHECK(result.untouched());
        CHECK(khaoz_producers_window_plants(window.token, nullptr, result.out()) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(result.untouched());
        CHECK(khaoz_producers_window_plants(window.token, &desc, nullptr) == KHAOZ_ERROR_INVALID_ARGUMENT);
    }

    TEST_CASE("more parts than 32 bits count are refused before any of them is read") {
        const test_plant_window window(two_plants());
        window_plant_bindings bindings;
        bindings.models[0].part_count = std::numeric_limits<std::uint32_t>::max();
        const auto desc = bindings.desc(0);
        answer result;
        CHECK(khaoz_producers_window_plants(window.token, &desc, result.out()) == KHAOZ_ERROR_OUT_OF_MEMORY);
        CHECK(result.untouched());
        CHECK(khaoz_last_error_message(nullptr, 0) > 0);
    }

    TEST_CASE("the first bad row and part name their foliage refusal") {
        auto chunk = two_plants();
        window_plant_bindings bindings;
        auto desc = bindings.desc(0);
        std::uint32_t reason = KHAOZ_PRODUCERS_FOLIAGE_REASON_NONE;
        std::uint32_t part = 0;
        std::uint32_t row = 1;
        constexpr auto no_part = std::numeric_limits<std::uint32_t>::max();
        auto& transform = chunk->columns.transforms[1].rows;
        const auto huge = std::numeric_limits<float>::max();
        SUBCASE("missing model") {
            desc.model_count = 1;
            reason = KHAOZ_PRODUCERS_FOLIAGE_REASON_MODEL_MISSING;
            part = no_part;
        }
        SUBCASE("model without parts") {
            bindings.models[1] = {};
            chunk->columns.ranks[1] = 1.0F;
            reason = KHAOZ_PRODUCERS_FOLIAGE_REASON_MODEL_MISSING;
            part = no_part;
        }
        SUBCASE("negative model index") {
            chunk->columns.model_indices[1] = -1;
            reason = KHAOZ_PRODUCERS_FOLIAGE_REASON_MODEL_MISSING;
            part = no_part;
        }
        SUBCASE("model index past the list of the chunk") {
            chunk->columns.model_indices[1] = 2;
            reason = KHAOZ_PRODUCERS_FOLIAGE_REASON_MODEL_MISSING;
            part = no_part;
        }
        SUBCASE("absent mesh") {
            bindings.meshes[2].state = KHAOZ_PRODUCERS_FOLIAGE_MESH_ABSENT;
            reason = KHAOZ_PRODUCERS_FOLIAGE_REASON_MESH_ABSENT;
            part = 1;
        }
        SUBCASE("two bad rows") {
            chunk->columns.ranks = {1.0F, 1.0F};
            reason = KHAOZ_PRODUCERS_FOLIAGE_REASON_RANK;
            row = 0;
        }
        SUBCASE("mesh out of range") {
            bindings.multipart[2] = desc.mesh_count;
            reason = KHAOZ_PRODUCERS_FOLIAGE_REASON_MESH_INDEX;
            part = 2;
        }
        SUBCASE("rank") {
            chunk->columns.ranks[1] = 1.0F;
            reason = KHAOZ_PRODUCERS_FOLIAGE_REASON_RANK;
        }
        SUBCASE("not affine") {
            transform[0][3] = 1.0F;
            reason = KHAOZ_PRODUCERS_FOLIAGE_REASON_NOT_AFFINE;
        }
        SUBCASE("singular") {
            transform[0][0] = 0.0F;
            reason = KHAOZ_PRODUCERS_FOLIAGE_REASON_SINGULAR;
        }
        SUBCASE("unusable mesh") {
            bindings.meshes[3].state = KHAOZ_PRODUCERS_FOLIAGE_MESH_UNUSABLE;
            reason = KHAOZ_PRODUCERS_FOLIAGE_REASON_MESH_UNUSABLE;
            part = 2;
        }
        SUBCASE("mesh bounds") {
            bindings.meshes[3].bounds_min[2] = 4.0F;
            reason = KHAOZ_PRODUCERS_FOLIAGE_REASON_MESH_BOUNDS;
            part = 2;
        }
        SUBCASE("transformed bounds overflow") {
            bindings.meshes[1].bounds_max[0] = 2.0F;
            transform[0][0] = huge;
            reason = KHAOZ_PRODUCERS_FOLIAGE_REASON_WORLD_BOUNDS;
        }
        SUBCASE("transformed sphere overflow") {
            transform[0][0] = huge;
            reason = KHAOZ_PRODUCERS_FOLIAGE_REASON_WORLD_HEIGHT;
        }
        const test_plant_window window(chunk);
        check_refused(window, desc, {reason, row, part});
    }

    TEST_CASE("two threads can produce independently and keep the rows after their window ends") {
        const window_plant_bindings bindings;
        test_plant_window window(two_plants());
        const auto desc = bindings.desc(0);
        answer reference;
        REQUIRE(khaoz_producers_window_plants(window.token, &desc, reference.out()) == KHAOZ_OK);
        REQUIRE(check_parity(window.token, desc, reference) == 4);
        const auto packed = bytes_of(reference->packed, reference->instance_count);
        const auto patches = bytes_of(reference->patches, reference->patch_count);
        REQUIRE(reference.end() == KHAOZ_OK);

        std::array<answer, 2> answers;
        std::array<khaoz_status, 2> statuses{};
        std::latch start(2);
        const auto produce = [&](std::size_t index) {
            start.arrive_and_wait();
            statuses[index] = khaoz_producers_window_plants(window.token, &desc, answers[index].out());
        };
        std::jthread left(produce, 0);
        std::jthread right(produce, 1);
        left.join();
        right.join();
        REQUIRE(statuses[0] == KHAOZ_OK);
        REQUIRE(statuses[1] == KHAOZ_OK);
        CHECK(answers[0]->token != answers[1]->token);
        std::shared_ptr<map::window_owner> owner;
        REQUIRE(map::find_window(window.token, owner) == KHAOZ_OK);
        std::shared_ptr<const plant_chunk_view> share;
        REQUIRE(owner->share(0, share) == KHAOZ_OK);
        const std::weak_ptr<const plant_chunk_view> released_chunk = share;
        share.reset();
        window.release();
        REQUIRE(owner->drop(0) == KHAOZ_OK);
        CHECK(released_chunk.expired());
        REQUIRE(answers[0].end() == KHAOZ_OK);
        CHECK(bytes_of(answers[1]->packed, answers[1]->instance_count) == packed);
        CHECK(bytes_of(answers[1]->patches, answers[1]->patch_count) == patches);
        CHECK(answers[1].end() == KHAOZ_OK);
    }
}

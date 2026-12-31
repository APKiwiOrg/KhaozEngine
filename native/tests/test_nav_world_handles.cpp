#include "nav_answer_judge.hpp"
#include "nav_world_fixture.hpp"

#include <array>
#include <cmath>
#include <functional>
#include <thread>

using nav_test::level_map;
using nav_test::nav::block_place;
using nav_test::nav::direction;

namespace {

namespace nav = nav_test::nav;

/// What a caller needs to make a path world by itself.
struct world_input {
    nav::world_identity identity;
    std::vector<khaoz_nav_square_body> bodies;
    std::vector<khaoz_nav_world_square> squares;
    khaoz_nav_world_desc desc{};

    explicit world_input(const nav_test::cut_pieces& pieces) : identity(nav_test::identity_of(pieces)) {
        for (const auto& body : identity.bodies)
            bodies.push_back(nav_test::described(body));
        for (const auto place : identity.squares)
            squares.push_back({place.x, place.z});
        const auto& [cell_size, origin_x, origin_z, edge] = identity.frame;
        desc.byte_size = sizeof(desc);
        desc.abi_version = khaoz_native_abi_version();
        desc.bodies = bodies.data();
        desc.squares = squares.data();
        desc.body_count = static_cast<uint32_t>(bodies.size());
        desc.square_count = static_cast<uint32_t>(squares.size());
        desc.rules = identity.rules;
        desc.cell_size = cell_size;
        desc.origin_x = origin_x;
        desc.origin_z = origin_z;
        desc.edge = {edge.min_x, edge.min_z, edge.max_x, edge.max_z};
    }
    /// Some blocks of a square, one bit for each.
    [[nodiscard]] khaoz_worldstore_token blocks(const nav_test::cut_pieces& pieces, block_place square,
                                                uint32_t chosen) const {
        khaoz_nav_square_expected expected{};
        expected.byte_size = sizeof(expected);
        expected.abi_version = khaoz_native_abi_version();
        expected.bodies = bodies.data();
        expected.body_count = desc.body_count;
        expected.square_x = square.x;
        expected.square_z = square.z;
        expected.rules = desc.rules;
        expected.cell_size = desc.cell_size;
        expected.origin_x = desc.origin_x;
        expected.origin_z = desc.origin_z;
        expected.edge = desc.edge;
        std::vector<uint8_t> bytes;
        for (const auto byte : pieces.files.at(square))
            bytes.push_back(std::to_integer<uint8_t>(byte));
        khaoz_worldstore_token token = 0;
        khaoz_nav_refusal refusal{};
        REQUIRE(khaoz_nav_square_read(bytes.data(), bytes.size(), &expected, chosen, &token, &refusal) == KHAOZ_OK);
        REQUIRE(refusal.present == 0);
        return token;
    }
};

level_map strip() {
    level_map map(140, 5);
    map.fill(0, 0.0F);
    return map;
}

} // namespace

TEST_SUITE("nav_world_handles") {

    TEST_CASE("a new list leaves the old one and its searches alone, and each token closes by itself") {
        const nav_test::loaded_world loaded(strip());
        const world_input input(loaded.pieces);
        const std::array some{input.blocks(loaded.pieces, {0, 0}, 0b0011), input.blocks(loaded.pieces, {0, 0}, 0b0100)};
        auto desc = input.desc;
        desc.blocks = some.data();
        desc.block_count = 1;
        khaoz_worldstore_token world = 0, whole = 0;
        khaoz_nav_refusal refusal{};
        REQUIRE(khaoz_nav_world_create(&desc, &world, &refusal) == KHAOZ_OK);
        REQUIRE(refusal.present == 0);
        REQUIRE(khaoz_nav_world_put(world, &some[1], 1, &whole, &refusal) == KHAOZ_OK);
        REQUIRE(refusal.present == 0);
        for (const auto blocks : some)
            REQUIRE(khaoz_nav_blocks_release(blocks) == KHAOZ_OK);

        const nav_test::search_token search;
        auto question = nav_test::point_question(world, search.value, loaded.feet({0, 2, 2}), loaded.feet({0, 100, 2}));
        question.radius = 0.2F;
        auto far = question;
        far.goal.anchor = loaded.feet({0, 137, 2});
        const auto expected = nav_test::ask(question);
        REQUIRE(expected.answer.status == KHAOZ_NAV_STATUS_COMPLETE);
        // The last block exists and is not in the first list. The search takes the next question all the same.
        CHECK(nav_test::ask(far).answer.reason == KHAOZ_NAV_REASON_BLOCK);
        far.resume = 1;
        CHECK(nav_test::ask(far).answer.reason == KHAOZ_NAV_REASON_NOTHING_TO_RESUME);
        far.resume = 0;
        far.view = whole;
        const auto over_all = nav_test::ask(far);
        REQUIRE(over_all.answer.status == KHAOZ_NAV_STATUS_COMPLETE);

        far.work_limit = 500;
        REQUIRE(nav_test::ask(far).answer.state == KHAOZ_NAV_STATE_WORK_LIMIT);
        REQUIRE(khaoz_nav_world_release(whole) == KHAOZ_OK);
        CHECK(khaoz_nav_world_release(whole) == KHAOZ_ERROR_STALE_HANDLE);
        far.resume = 1;
        far.work_limit = 0;
        CHECK(nav_test::same_answer(nav_test::ask(far), over_all));
        far.resume = 0;
        CHECK(nav_test::ask(far).answer.reason == KHAOZ_NAV_REASON_VIEW);
        CHECK(nav_test::same_answer(nav_test::ask(question), expected));

        uint8_t allowed = 7;
        const khaoz_nav_segment segment{question.start, question.start};
        CHECK(khaoz_nav_check_segments(whole, KHAOZ_NAV_SEGMENT_WALK, &segment, 1, &allowed) ==
              KHAOZ_ERROR_STALE_HANDLE);
        CHECK(khaoz_nav_check_segments(search.value, KHAOZ_NAV_SEGMENT_WALK, &segment, 1, &allowed) ==
              KHAOZ_ERROR_WRONG_KIND);
        khaoz_worldstore_token view = 0;
        CHECK(khaoz_nav_map_exclude(world, 1, &view) == KHAOZ_ERROR_WRONG_KIND);
        CHECK(khaoz_nav_world_view(world, 1, 0, &view) == KHAOZ_ERROR_INVALID_ARGUMENT);
        REQUIRE(khaoz_nav_world_view(world, 0, 0, &view) == KHAOZ_OK);
        REQUIRE(khaoz_nav_world_release(world) == KHAOZ_OK);
        question.view = view;
        CHECK(nav_test::same_answer(nav_test::ask(question), expected));
        CHECK(khaoz_nav_world_release(view) == KHAOZ_OK);
    }

    TEST_CASE("each body of a path world has a view of its own") {
        auto map = strip();
        map.at({0, 70, 0}) = nav_test::gap;
        const nav_test::held_map narrow(map);
        map.radius = 0.4;
        const nav_test::held_map wide(map);
        const auto pieces = nav_test::cut_and_read({{narrow.whole.bodies[0], wide.whole.bodies[0]}, {}, {}, {}, {}});
        const nav_test::world_token world(pieces);
        khaoz_worldstore_token second = 0;
        REQUIRE(khaoz_nav_world_view(world.value(), 1, 0, &second) == KHAOZ_OK);
        // Half a metre from the hole, where only the narrow body has room.
        const auto feet = narrow.whole.bodies[0]->owner->layers[0].feet(70, 2);
        const khaoz_nav_segment standing{feet, feet};
        uint8_t allowed = 7;
        REQUIRE(khaoz_nav_check_segments(world.value(), KHAOZ_NAV_SEGMENT_WALK, &standing, 1, &allowed) == KHAOZ_OK);
        CHECK(allowed == 1);
        REQUIRE(khaoz_nav_check_segments(second, KHAOZ_NAV_SEGMENT_WALK, &standing, 1, &allowed) == KHAOZ_OK);
        CHECK(allowed == 0);
        const nav_test::search_token search;
        auto question = nav_test::point_question(second, search.value, feet, feet);
        question.radius = 0.2F;
        CHECK(nav_test::ask(question).answer.reason == KHAOZ_NAV_REASON_RADIUS);
        CHECK(khaoz_nav_world_release(second) == KHAOZ_OK);
    }

    TEST_CASE("what lies in a block that is not loaded is never taken for closed or empty ground") {
        const nav_test::loaded_world loaded(strip());
        const world_input input(loaded.pieces);
        const auto first = input.blocks(loaded.pieces, {0, 0}, 1);
        auto desc = input.desc;
        desc.blocks = &first;
        desc.block_count = 1;
        khaoz_worldstore_token world = 0;
        khaoz_nav_refusal refusal{};
        REQUIRE(khaoz_nav_world_create(&desc, &world, &refusal) == KHAOZ_OK);
        const std::array feet{loaded.feet({0, 80, 2}), loaded.feet({0, 3, 2}), loaded.feet({0, 63, 2})};
        std::array<khaoz_nav_cell, 3> cells{};
        std::array<uint8_t, 3> admitted{7, 7, 7};
        REQUIRE(khaoz_nav_find_starts(world, feet.data(), 3, 0.0F, 0.0F, cells.data(), admitted.data()) == KHAOZ_OK);
        // One point that waits does not spoil the next one. The last one has its cell, and its footprint waits.
        CHECK(cells[0].layer == -1);
        CHECK(cells[1].x == 3);
        CHECK(cells[2].x == 63);
        CHECK(admitted ==
              std::array<uint8_t, 3>{KHAOZ_NAV_VERDICT_BLOCK, KHAOZ_NAV_VERDICT_YES, KHAOZ_NAV_VERDICT_BLOCK});
        const std::array segments{khaoz_nav_segment{feet[1], feet[0]}, khaoz_nav_segment{feet[1], feet[1]}};
        std::array<uint8_t, 2> allowed{7, 7};
        REQUIRE(khaoz_nav_check_segments(world, KHAOZ_NAV_SEGMENT_WALK, segments.data(), 2, allowed.data()) ==
                KHAOZ_OK);
        CHECK(allowed == std::array<uint8_t, 2>{KHAOZ_NAV_VERDICT_BLOCK, KHAOZ_NAV_VERDICT_YES});
        // Beyond the edge there is nothing to load, so the answer is no.
        const khaoz_nav_vector outside{feet[1].x - 100.0F, feet[1].y, feet[1].z};
        REQUIRE(khaoz_nav_find_starts(world, &outside, 1, 0.0F, 0.0F, cells.data(), admitted.data()) == KHAOZ_OK);
        CHECK(cells[0].layer == -1);
        CHECK(admitted[0] == KHAOZ_NAV_VERDICT_NO);
        uint32_t needed = 0;
        std::array<khaoz_nav_cell, 32> listed{};
        CHECK(khaoz_nav_list_cells(world, feet[2], 1.0F, listed.data(), 32, &needed) == KHAOZ_ERROR_UNSUPPORTED);
        std::array<uint32_t, 3> starts{};
        CHECK(khaoz_nav_read_columns(world, 63, 2, 2, 1, starts.data(), nullptr, 0, &needed) ==
              KHAOZ_ERROR_UNSUPPORTED);
        CHECK(khaoz_nav_blocks_release(first) == KHAOZ_OK);
        CHECK(khaoz_nav_world_release(world) == KHAOZ_OK);
    }

    TEST_CASE("a path world that does not hold together is refused with its reason and gives no token") {
        const nav_test::loaded_world loaded(strip());
        const world_input input(loaded.pieces);
        const auto blocks = input.blocks(loaded.pieces, {0, 0}, 0b0111);
        khaoz_worldstore_token world = 9;
        khaoz_nav_refusal refusal{};
        const auto refused = [&](const std::function<void(khaoz_nav_world_desc&)>& change) {
            auto desc = input.desc;
            desc.blocks = &blocks;
            desc.block_count = 1;
            change(desc);
            world = 9;
            const auto status = khaoz_nav_world_create(&desc, &world, &refusal);
            CHECK(world == 0);
            return status == KHAOZ_OK ? refusal.reason : 100U + static_cast<uint32_t>(status);
        };
        const auto other_square = khaoz_nav_world_square{3, 3};
        CHECK(refused([](auto& desc) { ++desc.rules; }) == KHAOZ_NAV_PIECE_REASON_RULES);
        CHECK(refused([&](auto& desc) { desc.squares = &other_square; }) == KHAOZ_NAV_PIECE_REASON_SQUARE);
        const std::array twice{blocks, blocks};
        CHECK(refused([&](auto& desc) {
                  desc.blocks = twice.data();
                  desc.block_count = 2;
              }) == KHAOZ_NAV_PIECE_REASON_ORDER);
        CHECK(refused([](auto& desc) { desc.edge.max_x = std::nextafter(desc.edge.max_x, 0.0F); }) ==
              KHAOZ_NAV_PIECE_REASON_FRAME);
        CHECK(refused([](auto& desc) { desc.reserved = 1; }) == 100U + KHAOZ_ERROR_INVALID_ARGUMENT);
        auto body = input.bodies.front();
        body.numbers.radius = -1.0;
        CHECK(refused([&](auto& desc) { desc.bodies = &body; }) == 100U + KHAOZ_ERROR_INVALID_ARGUMENT);
        const khaoz_worldstore_token closed = blocks + 1000;
        CHECK(refused([&](auto& desc) { desc.blocks = &closed; }) == 100U + KHAOZ_ERROR_STALE_HANDLE);
        CHECK(khaoz_nav_blocks_release(blocks) == KHAOZ_OK);
    }

    TEST_CASE("a path world that is released during a search on another thread serves it to the end") {
        const nav_test::loaded_world loaded(strip());
        nav_test::reply expected;
        for (int round = 0; round < 4; ++round) {
            auto world = std::make_unique<nav_test::world_token>(loaded.pieces);
            const nav_test::search_token search;
            auto question = nav_test::point_question(world->value(), search.value, loaded.feet({0, 2, 2}),
                                                     loaded.feet({0, 137, 2}));
            question.radius = 0.2F;
            question.work_limit = 1;
            if (round == 0) {
                question.work_limit = 0;
                expected = nav_test::ask(question);
                continue;
            }
            REQUIRE(nav_test::ask(question).answer.state == KHAOZ_NAV_STATE_WORK_LIMIT);
            question.resume = 1;
            question.work_limit = 50;
            nav_test::reply found;
            std::thread searching([&] {
                do
                    found = nav_test::ask(question);
                while (found.answer.state == KHAOZ_NAV_STATE_WORK_LIMIT);
            });
            world.reset();
            searching.join();
            CHECK(nav_test::same_answer(found, expected));
        }
    }

    TEST_CASE("rest reports an unavailable block and finds the same point once it is loaded") {
        const nav_test::loaded_world loaded(strip());
        const world_input input(loaded.pieces);
        const auto first = input.blocks(loaded.pieces, {0, 0}, 0b0001);
        const auto both = input.blocks(loaded.pieces, {0, 0}, 0b0011);
        auto desc = input.desc;
        desc.blocks = &first;
        desc.block_count = 1;
        khaoz_worldstore_token partial = 0, complete = 0;
        khaoz_nav_refusal refusal{};
        REQUIRE(khaoz_nav_world_create(&desc, &partial, &refusal) == KHAOZ_OK);
        REQUIRE(refusal.present == 0);
        desc.blocks = &both;
        REQUIRE(khaoz_nav_world_create(&desc, &complete, &refusal) == KHAOZ_OK);
        REQUIRE(refusal.present == 0);
        const auto point = loaded.feet({0, 65, 2});
        khaoz_nav_rest rest{};
        uint8_t admitted = 0;
        REQUIRE(khaoz_nav_find_rests(partial, &point, 1, &rest, &admitted) == KHAOZ_OK);
        CHECK(rest.state == KHAOZ_NAV_REST_BLOCK);
        CHECK(admitted == KHAOZ_NAV_VERDICT_BLOCK);
        REQUIRE(khaoz_nav_find_rests(complete, &point, 1, &rest, &admitted) == KHAOZ_OK);
        CHECK(rest.state == KHAOZ_NAV_REST_FOUND);
        CHECK(admitted == KHAOZ_NAV_VERDICT_YES);
        CHECK(khaoz_nav_world_release(partial) == KHAOZ_OK);
        CHECK(khaoz_nav_world_release(complete) == KHAOZ_OK);
        CHECK(khaoz_nav_blocks_release(first) == KHAOZ_OK);
        CHECK(khaoz_nav_blocks_release(both) == KHAOZ_OK);
    }
}

#include "nav_answer_judge.hpp"
#include "nav_world_fixture.hpp"

#include <array>
#include <bit>
#include <cmath>
#include <cstdlib>
#include <functional>
#include <string>
#include <thread>
#include <utility>

#if defined(_WIN32)
#include <windows.h>
#else
#include <dlfcn.h>
#endif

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
    [[nodiscard]] khaoz_worldstore_token
    blocks(const nav_test::cut_pieces& pieces, block_place square, uint32_t chosen,
           decltype(&khaoz_nav_square_read) read_blocks = khaoz_nav_square_read) const {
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
        REQUIRE(read_blocks(bytes.data(), bytes.size(), &expected, chosen, &token, &refusal) == KHAOZ_OK);
        REQUIRE(refusal.present == 0);
        return token;
    }
};

level_map strip() {
    level_map map(140, 5);
    map.fill(0, 0.0F);
    return map;
}

struct stream_question {
    nav_test::search_token search;
    std::array<khaoz_nav_waypoint, 256> waypoints;
    khaoz_nav_world_question input{};

    stream_question(khaoz_worldstore_token world, const nav_test::loaded_world& loaded) {
        input.byte_size = sizeof(input);
        input.abi_version = khaoz_native_abi_version();
        input.question =
            nav_test::point_question(world, search.value, loaded.feet({0, 2, 2}), loaded.feet({0, 136, 2}));
        input.question.radius = 0.2F;
        input.waypoints = waypoints.data();
        input.waypoint_capacity = static_cast<uint32_t>(waypoints.size());
    }

    khaoz_nav_world_answer ask() const {
        khaoz_nav_world_answer answer{};
        REQUIRE(khaoz_nav_world_path(&input, &answer) == KHAOZ_OK);
        return answer;
    }
};

struct retirement_calls {
    decltype(&khaoz_nav_square_read) read_blocks = khaoz_nav_square_read;
    decltype(&khaoz_nav_world_create) create_world = khaoz_nav_world_create;
    decltype(&khaoz_nav_world_change) change_world = khaoz_nav_world_change;
    decltype(&khaoz_nav_world_release) release_world = khaoz_nav_world_release;
    decltype(&khaoz_nav_blocks_release) release_blocks = khaoz_nav_blocks_release;
    decltype(&khaoz_nav_world_budget_create) create_budget = khaoz_nav_world_budget_create;
    decltype(&khaoz_nav_world_budget_counts) counts = khaoz_nav_world_budget_counts;
    decltype(&khaoz_nav_world_budget_drain) drain = khaoz_nav_world_budget_drain;
    decltype(&khaoz_nav_world_budget_release) release_budget = khaoz_nav_world_budget_release;
};

void queue_navigation_storage(const retirement_calls& calls, bool drain_before_unload) {
    const nav_test::loaded_world loaded(strip());
    const world_input input(loaded.pieces);
    const auto blocks = input.blocks(loaded.pieces, {0, 0}, 0b0011, calls.read_blocks);
    khaoz_worldstore_token budget = 0, world = 0;
    REQUIRE(calls.create_budget(0, &budget) == KHAOZ_OK);
    auto desc = input.desc;
    desc.budget = budget;
    desc.blocks = &blocks;
    desc.block_count = 1;
    khaoz_nav_refusal refusal{};
    REQUIRE(calls.create_world(&desc, &world, &refusal) == KHAOZ_OK);
    REQUIRE(refusal.present == 0);
    const khaoz_nav_block_place removed{1, 0};
    REQUIRE(calls.change_world(world, nullptr, 0, &removed, 1, &refusal) == KHAOZ_OK);
    REQUIRE(refusal.present == 0);
    khaoz_nav_old_blocks counts{};
    REQUIRE(calls.counts(budget, &counts) == KHAOZ_OK);
    CHECK(counts.deferred_bytes == 0);

    REQUIRE(calls.release_blocks(blocks) == KHAOZ_OK);
    REQUIRE(calls.release_world(world) == KHAOZ_OK);
    REQUIRE(calls.counts(budget, &counts) == KHAOZ_OK);
    CHECK(counts.deferred_bytes > 0);
    CHECK(counts.bytes == 0);
    if (drain_before_unload) {
        REQUIRE(calls.drain(budget) == KHAOZ_OK);
        REQUIRE(calls.counts(budget, &counts) == KHAOZ_OK);
        CHECK(counts.deferred_bytes == 0);
        CHECK(calls.release_budget(budget) == KHAOZ_OK);
    }
}

class navigation_module {
  public:
    navigation_module() {
#if defined(_WIN32)
        const wchar_t* const variable = L"KHAOZ_NAV_TEST_LIBRARY";
        const auto size = GetEnvironmentVariableW(variable, nullptr, 0);
        REQUIRE(size > 1);
        std::wstring location(size, L'\0');
        REQUIRE(GetEnvironmentVariableW(variable, location.data(), size) == size - 1);
        handle_ = LoadLibraryW(location.c_str());
#else
        const auto* location = std::getenv("KHAOZ_NAV_TEST_LIBRARY");
        REQUIRE(location != nullptr);
        handle_ = dlopen(location, RTLD_NOW | RTLD_LOCAL);
#endif
        REQUIRE(handle_ != nullptr);
    }

    navigation_module(const navigation_module&) = delete;
    navigation_module& operator=(const navigation_module&) = delete;
    ~navigation_module() { close(); }

    template <class Function> [[nodiscard]] Function symbol(const char* name) const {
#if defined(_WIN32)
        const auto address = GetProcAddress(handle_, name);
        REQUIRE(address != nullptr);
        // NOLINTNEXTLINE(bugprone-bitwise-pointer-cast): GetProcAddress returns FARPROC for the named C export.
        return std::bit_cast<Function>(address);
#else
        const auto address = dlsym(handle_, name);
        REQUIRE(address != nullptr);
        // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast): POSIX allows recovering the named function type.
        return reinterpret_cast<Function>(address);
#endif
    }

    bool close() noexcept {
        const auto handle = std::exchange(handle_, nullptr);
#if defined(_WIN32)
        return !handle || FreeLibrary(handle) != 0;
#else
        return !handle || dlclose(handle) == 0;
#endif
    }

  private:
#if defined(_WIN32)
    HMODULE handle_{};
#else
    void* handle_{};
#endif
};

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

        const nav_test::search_token search;
        auto question = nav_test::point_question(world, search.value, loaded.feet({0, 2, 2}), loaded.feet({0, 100, 2}));
        question.radius = 0.2F;
        auto crossing = question;
        crossing.goal.anchor = loaded.feet({0, 137, 2});
        const auto expected = nav_test::ask(question);
        REQUIRE(expected.answer.status == KHAOZ_NAV_STATUS_COMPLETE);
        // The last block exists and is not in the first list. The search takes the next question all the same.
        CHECK(nav_test::ask(crossing).answer.reason == KHAOZ_NAV_REASON_BLOCK);
        crossing.resume = 1;
        CHECK(nav_test::ask(crossing).answer.reason == KHAOZ_NAV_REASON_NOTHING_TO_RESUME);
        crossing.resume = 0;
        REQUIRE(khaoz_nav_world_view(world, 0, 0, &whole) == KHAOZ_OK);
        REQUIRE(khaoz_nav_world_change(world, &some[1], 1, nullptr, 0, &refusal) == KHAOZ_OK);
        REQUIRE(refusal.present == 0);
        for (const auto blocks : some)
            REQUIRE(khaoz_nav_blocks_release(blocks) == KHAOZ_OK);
        crossing.view = whole;
        const auto over_all = nav_test::ask(crossing);
        REQUIRE(over_all.answer.status == KHAOZ_NAV_STATUS_COMPLETE);

        crossing.work_limit = 500;
        REQUIRE(nav_test::ask(crossing).answer.state == KHAOZ_NAV_STATE_WORK_LIMIT);
        REQUIRE(khaoz_nav_world_release(whole) == KHAOZ_OK);
        CHECK(khaoz_nav_world_release(whole) == KHAOZ_ERROR_STALE_HANDLE);
        crossing.resume = 1;
        crossing.work_limit = 0;
        CHECK(nav_test::same_answer(nav_test::ask(crossing), over_all));
        crossing.resume = 0;
        CHECK(nav_test::ask(crossing).answer.reason == KHAOZ_NAV_REASON_VIEW);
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
        std::array<khaoz_nav_world_verdict, 3> detailed_starts{};
        REQUIRE(khaoz_nav_world_find_starts(world, feet.data(), 3, cells.data(), detailed_starts.data()) == KHAOZ_OK);
        for (const auto index : {0U, 2U}) {
            CHECK(detailed_starts[index].need.present == 1);
            CHECK(detailed_starts[index].need.block.x == 1);
            CHECK(detailed_starts[index].need.block.z == 0);
        }
        CHECK(detailed_starts[1].need.present == 0);
        std::array<khaoz_nav_world_verdict, 2> detailed_segments{};
        REQUIRE(khaoz_nav_world_check_segments(world, KHAOZ_NAV_SEGMENT_WALK, segments.data(), 2,
                                               detailed_segments.data()) == KHAOZ_OK);
        CHECK(detailed_segments[0].need.present == 1);
        CHECK(detailed_segments[0].need.block.x == 1);
        CHECK(detailed_segments[1].need.present == 0);
        khaoz_nav_block_need missing_cells{};
        REQUIRE(khaoz_nav_world_list_cells(world, feet[2], 1.0F, listed.data(), 32, &needed, &missing_cells) ==
                KHAOZ_OK);
        CHECK(missing_cells.present == 1);
        CHECK(missing_cells.block.x == 1);
        CHECK(needed == 0);
        khaoz_nav_block_need missing_columns{};
        REQUIRE(khaoz_nav_world_read_columns(world, 63, 2, 2, 1, starts.data(), nullptr, 0, &needed,
                                             &missing_columns) == KHAOZ_OK);
        CHECK(missing_columns.present == 1);
        CHECK(missing_columns.block.x == 1);
        CHECK(needed == 0);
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
        CHECK(rest.missing.x == 1);
        CHECK(rest.missing.z == 0);
        CHECK(admitted == KHAOZ_NAV_VERDICT_BLOCK);
        REQUIRE(khaoz_nav_find_rests(complete, &point, 1, &rest, &admitted) == KHAOZ_OK);
        CHECK(rest.state == KHAOZ_NAV_REST_FOUND);
        CHECK(admitted == KHAOZ_NAV_VERDICT_YES);
        CHECK(khaoz_nav_world_release(partial) == KHAOZ_OK);
        CHECK(khaoz_nav_world_release(complete) == KHAOZ_OK);
        CHECK(khaoz_nav_blocks_release(first) == KHAOZ_OK);
        CHECK(khaoz_nav_blocks_release(both) == KHAOZ_OK);
    }

    TEST_CASE("world questions name a missing block, resume and reject another question or world") {
        const nav_test::loaded_world loaded(strip());
        const world_input input(loaded.pieces);
        const auto edges = input.blocks(loaded.pieces, {0, 0}, 0b0101);
        const auto middle = input.blocks(loaded.pieces, {0, 0}, 0b0010);
        auto desc = input.desc;
        desc.blocks = &edges;
        desc.block_count = 1;
        khaoz_worldstore_token world = 0, other = 0;
        khaoz_nav_refusal refusal{};
        REQUIRE(khaoz_nav_world_create(&desc, &world, &refusal) == KHAOZ_OK);
        REQUIRE(khaoz_nav_world_create(&desc, &other, &refusal) == KHAOZ_OK);
        stream_question path(world, loaded);
        const auto waiting = path.ask();
        REQUIRE(waiting.answer.state == KHAOZ_NAV_STATE_MISSING_BLOCK);
        CHECK(waiting.missing.x == 1);
        CHECK(waiting.missing.z == 0);
        path.input.question.resume = 1;
        path.input.question.view = other;
        CHECK(path.ask().answer.reason == KHAOZ_NAV_REASON_VIEW);
        path.input.question.view = world;
        const auto goal = path.input.question.goal.anchor;
        path.input.question.goal.anchor.x -= 1.0F;
        CHECK(path.ask().answer.reason == KHAOZ_NAV_REASON_QUESTION);
        path.input.question.goal.anchor = goal;
        const std::array twice{middle, middle};
        REQUIRE(khaoz_nav_world_change(world, twice.data(), 2, nullptr, 0, &refusal) == KHAOZ_OK);
        CHECK(refusal.reason == KHAOZ_NAV_PIECE_REASON_ORDER);
        CHECK(path.ask().answer.state == KHAOZ_NAV_STATE_MISSING_BLOCK);
        REQUIRE(khaoz_nav_world_change(world, &middle, 1, nullptr, 0, &refusal) == KHAOZ_OK);
        REQUIRE(refusal.present == 0);
        const auto resumed = path.ask();
        REQUIRE(resumed.answer.state == KHAOZ_NAV_STATE_READY);
        CHECK(resumed.answer.status == KHAOZ_NAV_STATUS_COMPLETE);
        const auto first = path.waypoints.front().x;
        path.input.question.resume = 0;
        const auto loaded_answer = path.ask();
        CHECK(loaded_answer.answer.price == resumed.answer.price);
        CHECK(loaded_answer.answer.waypoint_count == resumed.answer.waypoint_count);
        CHECK(path.waypoints.front().x == first);
        REQUIRE(khaoz_nav_blocks_release(middle) == KHAOZ_OK);
        CHECK(khaoz_nav_world_change(world, &middle, 1, nullptr, 0, &refusal) == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(khaoz_nav_blocks_release(edges) == KHAOZ_OK);
        CHECK(khaoz_nav_world_release(other) == KHAOZ_OK);
        CHECK(khaoz_nav_world_release(world) == KHAOZ_OK);
    }

    TEST_CASE("a finished world question checks the blocks of its route before filling a larger buffer") {
        // The way around the wall leads along the third block, which only a straightening would read.
        level_map map(140, 14);
        map.fill(0, 0.0F);
        for (int x = 0; x < 127; ++x)
            map.at({0, x, 6}) = nav_test::gap;
        const nav_test::loaded_world loaded(map);
        enum class use : uint8_t { none, touched, read };
        for (const auto removed_block : {use::none, use::touched, use::read})
            for (const bool closing : {false, true}) {
                CAPTURE(static_cast<int>(removed_block));
                CAPTURE(closing);
                const nav_test::world_token world(loaded.pieces);
                stream_question path(world.value(), loaded);
                path.input.question.start = loaded.feet({0, 120, 3});
                path.input.question.straighten = 0;
                path.input.question.goal.anchor = loaded.feet(removed_block == use::none      ? nav::node{0, 100, 3}
                                                              : removed_block == use::touched ? nav::node{0, 120, 9}
                                                                                              : nav::node{0, 136, 3});
                path.input.keep_route = 1;
                path.input.close_missing = static_cast<uint8_t>(closing);
                path.input.waypoint_capacity = 0;
                const auto short_buffer = path.ask();
                REQUIRE(short_buffer.answer.state == KHAOZ_NAV_STATE_ROUTE_ROOM);
                REQUIRE(short_buffer.answer.waypoint_count > 0);
                const khaoz_nav_block_place removed{2, 0};
                khaoz_nav_refusal refusal{};
                REQUIRE(khaoz_nav_world_change(world.value(), nullptr, 0, &removed, 1, &refusal) == KHAOZ_OK);
                REQUIRE(refusal.present == 0);

                path.input.question.resume = 1;
                path.input.waypoint_capacity = static_cast<uint32_t>(path.waypoints.size());
                const auto fetched = path.ask();
                if (fetched.route)
                    REQUIRE(khaoz_nav_route_release(fetched.route) == KHAOZ_OK);
                if (removed_block == use::none) {
                    CHECK(fetched.answer.state == KHAOZ_NAV_STATE_READY);
                    CHECK(fetched.answer.waypoint_count == short_buffer.answer.waypoint_count);
                    CHECK(fetched.answer.price == short_buffer.answer.price);
                    continue;
                }
                CHECK(fetched.route == 0);
                const bool waits = removed_block == use::touched && !closing;
                CHECK(fetched.answer.state == (waits ? KHAOZ_NAV_STATE_MISSING_BLOCK : KHAOZ_NAV_STATE_CHANGED));
                const auto again = path.ask();
                CHECK(again.answer.state == (closing ? KHAOZ_NAV_STATE_READY : KHAOZ_NAV_STATE_MISSING_BLOCK));
                CHECK(again.used_closed == static_cast<uint8_t>(closing));
                if (again.route)
                    REQUIRE(khaoz_nav_route_release(again.route) == KHAOZ_OK);
            }
    }

    TEST_CASE("a stopped path can close missing blocks and has a separate block limit") {
        const nav_test::loaded_world loaded(strip());
        const world_input input(loaded.pieces);
        const auto edges = input.blocks(loaded.pieces, {0, 0}, 0b0101);
        auto desc = input.desc;
        desc.blocks = &edges;
        desc.block_count = 1;
        khaoz_worldstore_token world = 0;
        khaoz_nav_refusal refusal{};
        REQUIRE(khaoz_nav_world_create(&desc, &world, &refusal) == KHAOZ_OK);
        stream_question path(world, loaded);
        path.input.block_limit = 1;
        CHECK(path.ask().answer.state == KHAOZ_NAV_STATE_BLOCK_LIMIT);
        path.input.block_limit = 0;
        REQUIRE(path.ask().answer.state == KHAOZ_NAV_STATE_MISSING_BLOCK);
        path.input.question.resume = 1;
        path.input.close_missing = 1;
        const auto closed = path.ask();
        CHECK(closed.answer.state == KHAOZ_NAV_STATE_READY);
        CHECK(closed.answer.status == KHAOZ_NAV_STATUS_PARTIAL);
        CHECK(closed.used_closed == 1);
        path.input.question.resume = 0;
        const auto from_start = path.ask();
        CHECK(from_start.answer.price == closed.answer.price);
        CHECK(from_start.answer.waypoint_count == closed.answer.waypoint_count);
        CHECK(khaoz_nav_blocks_release(edges) == KHAOZ_OK);
        CHECK(khaoz_nav_world_release(world) == KHAOZ_OK);
    }

    TEST_CASE("only the path interface that began a question can resume it") {
        const nav_test::loaded_world loaded(strip());
        const nav_test::world_token world(loaded.pieces);
        for (const bool began_streaming : {false, true}) {
            CAPTURE(began_streaming);
            stream_question path(world.value(), loaded);
            const auto invoke = [&](bool streaming) {
                return streaming ? path.ask().answer : nav_test::ask(path.input.question).answer;
            };
            path.input.question.work_limit = 4;
            REQUIRE(invoke(began_streaming).state == KHAOZ_NAV_STATE_WORK_LIMIT);
            path.input.question.resume = 1;
            path.input.question.work_limit = 0;
            const auto refused = invoke(!began_streaming);
            CHECK(refused.state == KHAOZ_NAV_STATE_REFUSED);
            CHECK(refused.reason == KHAOZ_NAV_REASON_QUESTION);
            const auto resumed = invoke(began_streaming);
            CHECK(resumed.state == KHAOZ_NAV_STATE_READY);
            CHECK(resumed.status == KHAOZ_NAV_STATUS_COMPLETE);
        }
    }

    TEST_CASE("a budget revokes searches before routes and waits on a drop") {
        const nav_test::loaded_world loaded(strip());
        const world_input input(loaded.pieces);
        const auto blocks = input.blocks(loaded.pieces, {0, 0}, 0b0111);
        khaoz_worldstore_token budget = 0, world = 0, drop = 0;
        REQUIRE(khaoz_nav_world_budget_create(0, &budget) == KHAOZ_OK);
        auto desc = input.desc;
        desc.blocks = &blocks;
        desc.block_count = 1;
        desc.budget = budget;
        khaoz_nav_refusal refusal{};
        REQUIRE(khaoz_nav_world_create(&desc, &world, &refusal) == KHAOZ_OK);

        stream_question moving(world, loaded);
        moving.input.keep_route = 1;
        const auto delivered = moving.ask();
        REQUIRE(delivered.answer.status == KHAOZ_NAV_STATUS_COMPLETE);
        const auto route = delivered.route;
        REQUIRE(route != 0);
        const std::array dropping{khaoz_nav_block_place{0, 0}, khaoz_nav_block_place{1, 0}};
        REQUIRE(khaoz_nav_drop_hold(route, dropping.data(), 2, &drop) == KHAOZ_OK);

        stream_question searching(world, loaded);
        searching.input.question.work_limit = 4;
        REQUIRE(searching.ask().answer.state == KHAOZ_NAV_STATE_WORK_LIMIT);
        const khaoz_nav_block_place place{1, 0};
        const auto change = [&] {
            REQUIRE(khaoz_nav_world_change(world, nullptr, 0, &place, 1, &refusal) == KHAOZ_OK);
            return refusal.reason;
        };
        CHECK(change() == KHAOZ_NAV_PIECE_REASON_OLD_BLOCKS);
        searching.input.question.resume = 1;
        CHECK(searching.ask().answer.state == KHAOZ_NAV_STATE_CHANGED);
        uint8_t newest = 1;
        REQUIRE(khaoz_nav_route_step(route, &newest) == KHAOZ_OK);
        CHECK(newest == 0);
        CHECK(change() == KHAOZ_NAV_PIECE_REASON_OLD_BLOCKS);
        CHECK(khaoz_nav_drop_release(drop) == KHAOZ_OK);
        CHECK(change() == KHAOZ_NAV_PIECE_REASON_NONE);
        searching.input.question.work_limit = 0;
        CHECK(searching.ask().answer.state == KHAOZ_NAV_STATE_MISSING_BLOCK);
        khaoz_nav_old_blocks counts{};
        REQUIRE(khaoz_nav_world_budget_counts(budget, &counts) == KHAOZ_OK);
        CHECK(counts.waiting_changes == 2);
        CHECK(counts.bytes == 0);
        CHECK(counts.blocks == 0);
        CHECK(khaoz_nav_route_release(route) == KHAOZ_OK);
        CHECK(khaoz_nav_blocks_release(blocks) == KHAOZ_OK);
        CHECK(khaoz_nav_world_release(world) == KHAOZ_OK);
        CHECK(khaoz_nav_world_budget_release(budget) == KHAOZ_OK);
    }

    TEST_CASE("the loader drains deferred navigation storage outside the block budget") {
        queue_navigation_storage({}, true);
        khaoz_nav_old_blocks shared{};
        CHECK(khaoz_nav_world_budget_counts(0, &shared) == KHAOZ_OK);
    }

    TEST_CASE("a retained route beside a block loses currency when its footprint loses that block") {
        level_map flat(90, 12);
        flat.fill(0, 0.0F);
        const nav_test::loaded_world loaded(flat);
        const nav_test::world_token world(loaded.pieces);
        stream_question path(world.value(), loaded);
        path.input.question.start = loaded.feet({0, 63, 3});
        path.input.question.goal.anchor = loaded.feet({0, 63, 8});
        path.input.keep_route = 1;
        const auto delivered = path.ask();
        REQUIRE(delivered.answer.status == KHAOZ_NAV_STATUS_COMPLETE);
        REQUIRE(delivered.route != 0);
        REQUIRE(delivered.answer.waypoint_count == 1);
        const khaoz_nav_segment leg{path.input.question.start, path.input.question.goal.anchor};
        khaoz_nav_world_verdict verdict{};
        const auto walk = [&] {
            REQUIRE(khaoz_nav_world_check_segments(world.value(), KHAOZ_NAV_SEGMENT_WALK, &leg, 1, &verdict) ==
                    KHAOZ_OK);
            return verdict.verdict;
        };
        uint8_t newest = 0;
        REQUIRE(khaoz_nav_route_step(delivered.route, &newest) == KHAOZ_OK);
        CHECK(newest == 1);
        CHECK(walk() == KHAOZ_NAV_VERDICT_YES);

        const khaoz_nav_block_place touched{1, 0};
        khaoz_nav_refusal refusal{};
        REQUIRE(khaoz_nav_world_change(world.value(), nullptr, 0, &touched, 1, &refusal) == KHAOZ_OK);
        REQUIRE(refusal.present == 0);
        REQUIRE(khaoz_nav_route_step(delivered.route, &newest) == KHAOZ_OK);
        CHECK(newest == 0);
        CHECK(walk() == KHAOZ_NAV_VERDICT_BLOCK);
        CHECK(verdict.need.block.x == touched.x);
        CHECK(verdict.need.block.z == touched.z);
        CHECK(khaoz_nav_route_release(delivered.route) == KHAOZ_OK);
    }

    TEST_CASE("a delivered route needs no block that is not there, whether it waits for one or closes it") {
        struct wall {
            int left, right, top, bottom;
        };
        struct rim_case {
            double radius;
            std::vector<wall> walls;
            direction start, goal;
            float shift;     ///< Of the start from the centre of its cell, along both axes.
            uint32_t absent; ///< One bit for each block of the square.
            unsigned stops;
            bool passes_closed;
        };
        // A passage of one column along the border and one of two, a wide body that also touches it from the second
        // row, a way beside two blocks, a drop whose landing alone lies beside one, and a start from which the first
        // line passes nearer to a corner than either of its ends lies.
        const std::array cases{
            rim_case{0.2, {{0, 63, 6, 7}}, {58, 3}, {58, 9}, 0.0F, 0b0010, 1, false},
            rim_case{0.2, {{0, 62, 6, 7}}, {58, 3}, {58, 9}, 0.0F, 0b0010, 0, true},
            rim_case{0.38, {{66, 67, 0, 62}, {66, 67, 63, 90}}, {59, 60}, {72, 60}, 0.0F, 0b10'0000, 1, false},
            rim_case{0.2, {{0, 63, 58, 71}}, {60, 56}, {60, 73}, 0.0F, 0b10'0010, 2, false},
            rim_case{0.2, {}, {58, 30}, {58, 40}, 0.0F, 0b0010, 1, false},
            rim_case{0.35705, {{0, 1, 0, 1}}, {62, 62}, {70, 62}, 0.1225F, 0b10'0000, 1, true}};
        for (std::size_t i = 0; i < cases.size(); ++i) {
            const auto& [radius, walls, start, goal, shift, absent, stops, passes_closed] = cases.at(i);
            CAPTURE(i);
            level_map map(90, 90);
            map.fill(0, 0.0F);
            map.radius = radius;
            for (const auto& [left, right, top, bottom] : walls)
                for (int z = top; z < bottom; ++z)
                    for (int x = left; x < right; ++x)
                        map.at({0, x, z}) = nav_test::gap;
            if (walls.empty()) {
                for (int z = 0; z < 34; ++z)
                    for (int x = 0; x < 90; ++x)
                        map.at({0, x, z}) = 3.0F;
                map.link(KHAOZ_NAV_LINK_DROP, {0, 58, 33}, {0, 63, 36});
            }
            const nav_test::loaded_world loaded(map);
            const world_input input(loaded.pieces);
            const nav_test::world_token whole(loaded.pieces);
            for (const bool straighten : {false, true}) {
                CAPTURE(straighten);
                const auto ask_of = [&](khaoz_worldstore_token world) {
                    auto path = std::make_unique<stream_question>(world, loaded);
                    auto& question = path->input.question;
                    question.start = loaded.feet({0, start.x, start.z});
                    question.start.x += shift;
                    question.start.z += shift;
                    question.goal.anchor = loaded.feet({0, goal.x, goal.z});
                    question.radius = static_cast<float>(radius);
                    question.straighten = static_cast<uint8_t>(straighten);
                    path->input.keep_route = 1;
                    return path;
                };
                const auto places = [](const stream_question& path, const khaoz_nav_world_answer& answer) {
                    std::vector<std::pair<float, float>> route;
                    for (const auto& step : std::span(path.waypoints).first(answer.answer.waypoint_count))
                        route.emplace_back(step.x, step.z);
                    return route;
                };
                const auto check_legs = [&](khaoz_worldstore_token world, const stream_question& path,
                                            const khaoz_nav_world_answer& answer) {
                    uint8_t newest = 0;
                    REQUIRE(answer.route != 0);
                    REQUIRE(khaoz_nav_route_step(answer.route, &newest) == KHAOZ_OK);
                    CHECK(newest == 1);
                    CHECK(khaoz_nav_route_release(answer.route) == KHAOZ_OK);
                    auto feet = path.input.question.start;
                    for (const auto& step : std::span(path.waypoints).first(answer.answer.waypoint_count)) {
                        const auto next =
                            loaded.feet({0, static_cast<int>(step.x / map.cell), static_cast<int>(step.z / map.cell)});
                        const khaoz_nav_segment leg{step.kind == KHAOZ_NAV_WAYPOINT_DROP ? next : feet, next};
                        feet = next;
                        khaoz_nav_world_verdict verdict{};
                        REQUIRE(khaoz_nav_world_check_segments(world, KHAOZ_NAV_SEGMENT_WALK, &leg, 1, &verdict) ==
                                KHAOZ_OK);
                        CHECK(verdict.verdict != KHAOZ_NAV_VERDICT_BLOCK);
                    }
                };
                const auto complete = ask_of(whole.value());
                const auto expected = complete->ask();
                REQUIRE(expected.answer.status == KHAOZ_NAV_STATUS_COMPLETE);
                CHECK(khaoz_nav_route_release(expected.route) == KHAOZ_OK);

                const auto some = input.blocks(loaded.pieces, {0, 0}, 0b11'0011U & ~absent);
                auto desc = input.desc;
                desc.blocks = &some;
                desc.block_count = 1;
                khaoz_worldstore_token world = 0;
                khaoz_nav_refusal refusal{};
                REQUIRE(khaoz_nav_world_create(&desc, &world, &refusal) == KHAOZ_OK);
                REQUIRE(refusal.present == 0);

                const auto closed = ask_of(world);
                closed->input.close_missing = 1;
                const auto shut = closed->ask();
                CHECK(shut.answer.state == KHAOZ_NAV_STATE_READY);
                CHECK(shut.answer.status == (passes_closed ? KHAOZ_NAV_STATUS_COMPLETE : KHAOZ_NAV_STATUS_PARTIAL));
                CHECK(shut.used_closed == 1);
                check_legs(world, *closed, shut);

                const auto waits = ask_of(world);
                if (stops != 0)
                    CHECK(nav_test::ask(waits->input.question).answer.reason == KHAOZ_NAV_REASON_BLOCK);
                auto answer = waits->ask();
                unsigned stopped = 0;
                waits->input.question.resume = 1;
                for (; answer.answer.state == KHAOZ_NAV_STATE_MISSING_BLOCK && stopped < 4; ++stopped) {
                    CHECK(waits->ask().missing.x == answer.missing.x);
                    if (stopped == 0) {
                        // Giving up on the block at this point is the same question as closing it from the beginning.
                        const auto gives_up = ask_of(world);
                        REQUIRE(gives_up->ask().answer.state == KHAOZ_NAV_STATE_MISSING_BLOCK);
                        gives_up->input.question.resume = 1;
                        gives_up->input.close_missing = 1;
                        const auto given_up = gives_up->ask();
                        CHECK(given_up.answer.state == KHAOZ_NAV_STATE_READY);
                        CHECK(given_up.answer.status == shut.answer.status);
                        CHECK(given_up.answer.price == shut.answer.price);
                        CHECK(places(*gives_up, given_up) == places(*closed, shut));
                        CHECK(khaoz_nav_route_release(given_up.route) == KHAOZ_OK);
                    }
                    const auto one = 1U << static_cast<unsigned>(answer.missing.z * 4 + answer.missing.x);
                    REQUIRE((absent & one) != 0);
                    const auto came = input.blocks(loaded.pieces, {0, 0}, one);
                    REQUIRE(khaoz_nav_world_change(world, &came, 1, nullptr, 0, &refusal) == KHAOZ_OK);
                    REQUIRE(refusal.present == 0);
                    REQUIRE(khaoz_nav_blocks_release(came) == KHAOZ_OK);
                    answer = waits->ask();
                }
                CHECK(stopped == stops);
                REQUIRE(answer.answer.state == KHAOZ_NAV_STATE_READY);
                CHECK(answer.used_closed == 0);
                CHECK(answer.answer.price == expected.answer.price);
                CHECK(places(*waits, answer) == places(*complete, expected));
                check_legs(world, *waits, answer);
                CHECK(khaoz_nav_blocks_release(some) == KHAOZ_OK);
                CHECK(khaoz_nav_world_release(world) == KHAOZ_OK);
            }
        }
    }

    TEST_CASE("a route keeps just the revisions it crosses and releases old bytes on its next step") {
        const nav_test::loaded_world loaded(strip());
        const world_input input(loaded.pieces);
        const auto blocks = input.blocks(loaded.pieces, {0, 0}, 0b0111);
        khaoz_worldstore_token budget = 0, world = 0;
        REQUIRE(khaoz_nav_world_budget_create(KHAOZ_NAV_DEFAULT_OLD_BLOCK_BYTES, &budget) == KHAOZ_OK);
        auto desc = input.desc;
        desc.blocks = &blocks;
        desc.block_count = 1;
        desc.budget = budget;
        khaoz_nav_refusal refusal{};
        REQUIRE(khaoz_nav_world_create(&desc, &world, &refusal) == KHAOZ_OK);
        stream_question moving(world, loaded);
        moving.input.question.goal.anchor = loaded.feet({0, 50, 2});
        moving.input.keep_route = 1;
        const auto delivered = moving.ask();
        REQUIRE(delivered.route != 0);
        const auto route = delivered.route;

        const auto remove = [&](khaoz_nav_block_place place) {
            REQUIRE(khaoz_nav_world_change(world, nullptr, 0, &place, 1, &refusal) == KHAOZ_OK);
            REQUIRE(refusal.present == 0);
        };
        uint8_t newest = 0;
        remove({2, 0});
        REQUIRE(khaoz_nav_route_step(route, &newest) == KHAOZ_OK);
        CHECK(newest == 1);
        remove({0, 0});
        khaoz_nav_old_blocks counts{};
        REQUIRE(khaoz_nav_world_budget_counts(budget, &counts) == KHAOZ_OK);
        CHECK(counts.routes == 1);
        CHECK(counts.blocks == 1);
        CHECK(counts.bytes > 0);
        REQUIRE(khaoz_nav_route_step(route, &newest) == KHAOZ_OK);
        CHECK(newest == 0);
        REQUIRE(khaoz_nav_world_budget_counts(budget, &counts) == KHAOZ_OK);
        CHECK(counts.bytes == 0);
        CHECK(khaoz_nav_route_release(route) == KHAOZ_OK);
        CHECK(khaoz_nav_blocks_release(blocks) == KHAOZ_OK);
        CHECK(khaoz_nav_world_release(world) == KHAOZ_OK);
        CHECK(khaoz_nav_world_budget_release(budget) == KHAOZ_OK);
    }
}

TEST_SUITE("nav_world_unload") {
    TEST_CASE("navigation unloads with and without pending block storage") {
        for (const bool drain_before_unload : {true, false}) {
            CAPTURE(drain_before_unload);
            navigation_module library;
            const retirement_calls calls{
                library.symbol<decltype(&khaoz_nav_square_read)>("khaoz_nav_square_read"),
                library.symbol<decltype(&khaoz_nav_world_create)>("khaoz_nav_world_create"),
                library.symbol<decltype(&khaoz_nav_world_change)>("khaoz_nav_world_change"),
                library.symbol<decltype(&khaoz_nav_world_release)>("khaoz_nav_world_release"),
                library.symbol<decltype(&khaoz_nav_blocks_release)>("khaoz_nav_blocks_release"),
                library.symbol<decltype(&khaoz_nav_world_budget_create)>("khaoz_nav_world_budget_create"),
                library.symbol<decltype(&khaoz_nav_world_budget_counts)>("khaoz_nav_world_budget_counts"),
                library.symbol<decltype(&khaoz_nav_world_budget_drain)>("khaoz_nav_world_budget_drain"),
                library.symbol<decltype(&khaoz_nav_world_budget_release)>("khaoz_nav_world_budget_release"),
            };
            queue_navigation_storage(calls, drain_before_unload);
            CHECK(library.close());
        }
    }
}

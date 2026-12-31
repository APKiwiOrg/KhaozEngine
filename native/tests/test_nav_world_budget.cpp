#include "nav_world_fixture.hpp"
#include "worlddata/nav/path_world_store.hpp"
#include "worlddata/nav/route_query.hpp"
#include "worlddata/nav/world_change.hpp"

#include <array>
#include <random>
#include <set>
#include <thread>

using nav_test::level_map;
using nav_test::loaded_world;
using nav_test::nav::block_place;
using nav_test::nav::hold_kind;
using nav_test::nav::incoming_edge;

namespace {

namespace nav = nav_test::nav;

uint64_t bytes_of(const nav::block_source& source) {
    return sizeof(source) + source.relied.capacity() * sizeof(nav::relied_block) +
           source.bodies.capacity() * sizeof(nav::body_identity);
}

/// A flat world in one list, its store and what a tick holds of it.
struct held_world {
    loaded_world loaded;
    std::shared_ptr<nav::world_budget> budget;
    std::shared_ptr<nav::path_world_store> store;

    explicit held_world(uint64_t limit)
        : loaded(flat()), budget(std::make_shared<nav::world_budget>(limit)),
          store(std::make_shared<nav::path_world_store>(budget, loaded.world)) {}

    static level_map flat() {
        level_map map(200, 5);
        map.fill(0, 0.0F);
        return map;
    }
    /// A search that stopped after its first operation.
    [[nodiscard]] std::shared_ptr<nav::route_query> paused() const {
        auto search = std::make_shared<nav::route_query>();
        search->begin(store->select(0, 0, search), {loaded.question({0, 2, 2}, {0, 190, 2}), {}, false});
        search->run(1);
        return search;
    }
    /// A route of a few steps inside one block.
    [[nodiscard]] std::shared_ptr<nav::world_hold> route(int32_t block) const {
        const auto search = std::make_shared<nav::route_query>();
        const int x = block * nav::block_side + 3;
        const auto end = loaded.feet({0, x + 5, 2});
        const std::array leg{nav::raw_waypoint{{0, x + 5, 2}, end.x, end.z, incoming_edge::walk}};
        return store->keep_route(*store->select(0, 0, search).pin, loaded.feet({0, x, 2}), leg);
    }
    /// What one old block costs together with its file.
    [[nodiscard]] uint64_t bytes(int32_t block) const {
        const auto& facts = *loaded.pieces.blocks.at({block, 0});
        return facts.storage_bytes() + bytes_of(facts.source());
    }
};

/// Counts by going through every block of every held list.
nav::old_block_counts walk(std::span<const std::shared_ptr<const nav::world_hold>> holds) {
    nav::old_block_counts total;
    std::set<const nav::block*> blocks;
    std::set<const nav::block_source*> sources;
    for (const auto& held : holds) {
        const auto now = held->stream()->current();
        bool old = false;
        const auto add = [&](const std::shared_ptr<const nav::block>& facts) {
            const auto* there = now->stored(facts->place());
            if (there && there->facts == facts)
                return;
            old = true;
            if (!blocks.insert(facts.get()).second)
                return;
            total.bytes += facts->storage_bytes();
            if (sources.insert(&facts->source()).second)
                total.bytes += bytes_of(facts->source());
        };
        if (held->list())
            for (const auto& row : held->list()->blocks())
                add(row.facts);
        for (const auto& facts : held->blocks())
            add(facts);
        auto& kind = held->kind() == hold_kind::search  ? total.searches
                     : held->kind() == hold_kind::route ? total.routes
                                                        : total.drops;
        kind += static_cast<uint64_t>(old);
    }
    total.blocks = blocks.size();
    return total;
}

} // namespace

TEST_SUITE("nav_world_budget") {

    TEST_CASE("a list is only published with every hold that came during the count") {
        const std::array removed{block_place{1, 0}};
        SUBCASE("a search on the current list goes round once more and lets go") {
            const held_world world(0);
            nav::world_change change(*world.store, {}, removed);
            REQUIRE(change.fits());
            const auto search = world.paused();
            CHECK_FALSE(change.publish());
            CHECK(world.store->current()->find(removed[0]));
            CHECK(search->state() == nav::route_state::running);
            REQUIRE(change.fits());
            CHECK(search->state() == nav::route_state::changed);
            REQUIRE(change.publish());
            CHECK_FALSE(world.store->current()->find(removed[0]));
        }
        SUBCASE("a search that runs keeps its list, and the change waits") {
            const held_world world(0);
            std::shared_ptr<nav::route_query> search;
            {
                nav::world_change change(*world.store, {}, removed);
                REQUIRE(change.fits());
                search = world.paused();
                REQUIRE(search->claim());
                CHECK_FALSE(change.publish());
                CHECK_FALSE(change.fits());
            }
            CHECK(world.store->current()->find(removed[0]));
            CHECK(world.budget->counts().waiting_changes == 1);
            search->unclaim();
            CHECK(world.store->change({}, removed));
        }
        SUBCASE("searches that begin during every count make the change wait") {
            const held_world world(0);
            {
                std::vector<std::shared_ptr<nav::route_query>> begun;
                nav::world_change change(*world.store, {}, removed);
                while (change.fits()) {
                    begun.push_back(world.paused());
                    REQUIRE(begun.size() < 100);
                    CHECK_FALSE(change.publish());
                }
            }
            CHECK(world.budget->counts().waiting_changes == 1);
            CHECK(world.store->change({}, removed));
        }
        SUBCASE("holds that fit go in with the same count") {
            const held_world world(nav::default_old_block_bytes);
            nav::world_change change(*world.store, {}, removed);
            REQUIRE(change.fits());
            const auto search = world.paused();
            const auto route = world.route(1);
            REQUIRE(change.publish());
            CHECK(search->state() == nav::route_state::running);
        }
        SUBCASE("a block that is counted already costs a drop nothing, and another one does") {
            const std::array next{block_place{2, 0}};
            const held_world world(held_world(0).bytes(1));
            const auto route = world.route(1);
            REQUIRE(world.store->change({}, removed));
            {
                nav::world_change change(*world.store, {}, next);
                REQUIRE(change.fits());
                const auto drop = world.store->keep_drop(*route, removed);
                REQUIRE(drop.get());
                CHECK(change.publish());
            }
            REQUIRE(world.store->change(std::array{world.loaded.pieces.blocks.at(next[0])}, {}));
            const auto drop = world.store->keep_drop(*route, removed);
            nav::world_change change(*world.store, {}, next);
            REQUIRE(change.fits());
            const auto younger = world.route(2);
            CHECK_FALSE(change.publish());
            // The drop keeps its block to the end, so the younger route has to go although it is not the oldest.
            CHECK_FALSE(change.fits());
            CHECK(route->changed());
            CHECK(younger->changed());
        }
    }

    TEST_CASE("a hold that ends during the count spares the older one") {
        const held_world world(nav::default_old_block_bytes);
        for (const bool ends : {false, true}) {
            CAPTURE(ends);
            const auto older = world.route(1);
            auto younger = world.route(2);
            const std::array removed{block_place{1, 0}, block_place{2, 0}};
            REQUIRE(world.store->change({}, removed));
            const std::array<std::weak_ptr<nav::world_hold>, 2> holds{older, younger};
            nav::old_block_tally tally(holds);
            CHECK(tally.count().routes == 2);
            if (ends)
                younger.reset();
            tally.request_releases(world.bytes(1));
            CHECK(older->changed() == !ends);
            CHECK((!younger || !younger->changed()));
            REQUIRE(world.store->change(
                std::array{world.loaded.pieces.blocks.at(removed[0]), world.loaded.pieces.blocks.at(removed[1])}, {}));
        }
    }

    TEST_CASE("a search that stays is still charged for what an evicted one held as well") {
        const held_world sizes(0);
        const auto limit = sizes.bytes(1) + sizes.loaded.pieces.blocks.at({2, 0})->storage_bytes();
        const held_world world(limit);
        const auto remove = [&](int32_t block) { return world.store->change({}, std::array{block_place{block, 0}}); };
        const auto first = world.paused();
        REQUIRE(remove(3));
        const auto second = world.paused();
        REQUIRE(remove(1));
        CHECK(first->state() == nav::route_state::running);
        REQUIRE(remove(2));
        CHECK(first->state() == nav::route_state::changed);
        CHECK(second->state() == nav::route_state::running);
        CHECK(world.budget->counts().bytes == limit);
    }

    TEST_CASE("the count is that of a walk through every held list and never passes the limit") {
        level_map low(140, 70);
        level_map high(140, 70);
        low.fill(0, 0.0F);
        high.fill(0, 0.05F);
        const loaded_world one(low);
        const loaded_world two(high);
        const auto file_of = [&](const nav::path_world& list, block_place square) -> const loaded_world* {
            for (const auto& row : list.blocks())
                if (nav::square_of(row.place) == square)
                    return row.facts->source().hash == one.world->stored(row.place)->facts->source().hash ? &one : &two;
            return nullptr;
        };
        const auto places = one.world->blocks();
        for (const uint64_t limit : {uint64_t{1} << 40U, uint64_t{60'000}, uint64_t{20'000}}) {
            CAPTURE(limit);
            const auto budget = std::make_shared<nav::world_budget>(limit);
            const std::array stores{std::make_shared<nav::path_world_store>(budget, one.world),
                                    std::make_shared<nav::path_world_store>(budget, one.world)};
            struct item {
                std::shared_ptr<nav::route_query> search;
                std::shared_ptr<nav::world_hold> hold;
            };
            std::vector<item> items(20);
            std::mt19937 random(static_cast<unsigned>(limit));
            const auto pick = [&](std::size_t count) { return static_cast<std::size_t>(random()) % count; };
            unsigned admitted = 0;
            uint64_t most = 0;
            for (int step = 0; step < 400; ++step) {
                CAPTURE(step);
                const auto& store = stores.at(pick(2));
                auto& row = items[pick(items.size())];
                const auto now = store->current();
                switch (pick(8)) {
                case 0:
                case 1:
                case 2: {
                    // Some blocks leave and others come, from the file that the rest of their square has.
                    std::set<block_place> chosen;
                    for (auto i = pick(4) + 1; i > 0; --i)
                        chosen.insert(places[pick(places.size())].place);
                    std::vector<block_place> out;
                    std::vector<std::shared_ptr<const nav::block>> in;
                    for (const auto place : chosen) {
                        const auto* file = file_of(*now, nav::square_of(place));
                        if (now->stored(place))
                            out.push_back(place);
                        else
                            in.push_back((file ? file : &one)->world->stored(place)->facts);
                    }
                    admitted += static_cast<unsigned>(store->change(in, out));
                    break;
                }
                case 3: {
                    const auto square = nav::square_of(places[pick(places.size())].place);
                    const auto* other = file_of(*now, square) == &one ? &two : &one;
                    std::vector<std::shared_ptr<const nav::block>> in;
                    for (const auto& resident : now->blocks())
                        if (nav::square_of(resident.place) == square)
                            in.push_back(other->world->stored(resident.place)->facts);
                    admitted += static_cast<unsigned>(store->change(in, {}));
                    break;
                }
                case 4:
                    row = {};
                    break;
                case 5:
                    row = {std::make_shared<nav::route_query>(), {}};
                    row.search->begin(store->select(0, 0, row.search),
                                      {one.question({0, 2, 2}, {0, 130, 60}), {}, false});
                    row.search->run(1);
                    break;
                case 6: {
                    const auto cell = places[pick(places.size())].place;
                    if (!now->find(cell))
                        break;
                    const int x = std::min(cell.x * nav::block_side + 20, 120);
                    const int z = std::min(cell.z * nav::block_side + 20, 66);
                    if (!now->find(nav::block_of(x + 9, z)) || !now->find(nav::block_of(x, z)))
                        break;
                    const auto end = one.feet({0, x + 9, z});
                    const std::array leg{nav::raw_waypoint{{0, x + 9, z}, end.x, end.z, incoming_edge::walk}};
                    const auto search = std::make_shared<nav::route_query>();
                    row = {{}, store->keep_route(*store->select(0, 0, search).pin, one.feet({0, x, z}), leg)};
                    break;
                }
                default:
                    if (const auto& from = items[pick(items.size())].hold;
                        from && from->kind() == hold_kind::route && !from->blocks().empty())
                        row = {{}, from->stream()->keep_drop(*from, std::array{from->blocks()[0]->place()})};
                }
                for (auto& [search, hold] : items)
                    if (hold && hold->changed() && pick(3) == 0)
                        hold.reset();
                std::vector<std::shared_ptr<const nav::world_hold>> holds;
                for (const auto& [search, hold] : items)
                    if (const auto kept = search ? search->held_world().pin : hold)
                        holds.push_back(kept);
                const auto walked = walk(holds);
                const auto counted = budget->counts();
                CHECK(counted.bytes == walked.bytes);
                CHECK(counted.blocks == walked.blocks);
                CHECK(counted.searches == walked.searches);
                CHECK(counted.routes == walked.routes);
                CHECK(counted.drops == walked.drops);
                CHECK(counted.bytes <= limit);
                most = std::max(most, counted.blocks);
            }
            CHECK(admitted > 50);
            CHECK(most > 1);
            items.clear();
            CHECK(budget->counts().bytes == 0);
        }
    }

    TEST_CASE("a tick that begins, continues and keeps while a loader publishes leaves nothing old behind") {
        const held_world world(0);
        const auto question = nav::route_question{world.loaded.question({0, 2, 2}, {0, 190, 2}), {}, false};
        std::jthread tick([&] {
            std::vector<std::shared_ptr<nav::route_query>> searches(6);
            std::vector<std::shared_ptr<nav::world_hold>> kept;
            for (unsigned i = 0; i < 400; ++i) {
                auto& search = searches[i % searches.size()];
                if (!search || i % 5 == 0)
                    search = std::make_shared<nav::route_query>();
                if (!search->claim())
                    continue;
                const auto selected = world.store->select(0, 0, search, &search->held_world());
                if (search->in_world())
                    search->take_list(selected, false);
                else
                    search->begin(selected, question);
                search->run(200);
                search->unclaim();
                if (selected.owner->find({1, 0}))
                    if (const auto route = world.route(static_cast<int32_t>(i % 2)); route && i % 3 == 0) {
                        const std::array place{block_place{static_cast<int32_t>(i % 2), 0}};
                        kept.push_back(world.store->keep_drop(*route, place));
                    }
                if (kept.size() > 3)
                    kept.erase(kept.begin());
            }
        });
        const std::array place{block_place{1, 0}};
        const std::array block{world.loaded.pieces.blocks.at(place[0])};
        for (int i = 0; i < 200; ++i) {
            const bool there = world.store->current()->stored(place[0]) != nullptr;
            const bool published = there ? world.store->change({}, place) : world.store->change(block, {});
            if (published)
                CHECK(world.budget->counts().bytes == 0);
        }
        tick.join();
        CHECK(world.budget->counts().bytes == 0);
        CHECK(world.budget->counts().searches == 0);
    }
}

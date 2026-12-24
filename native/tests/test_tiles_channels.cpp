#include "worlddata/tiles/channel_inputs.hpp"

#include "common/fp_scope.hpp"
#include "khaoz/khaoz_tiles.h"
#include "tiles_channel_edits.hpp"
#include "tiles_channel_rows.hpp"
#include "tiles_cover_edits.hpp"
#include "tiles_filed_fixture.hpp"
#include "tiles_product_fixture.hpp"
#include "tiles_product_reads.hpp"
#include "tiles_request_cases.hpp"
#include "tiles_walk_fixture.hpp"
#include "worlddata/store/document_registry.hpp"
#include "worlddata/tiles/ground_lattice.hpp"
#include "worlddata/tiles/placement.hpp"
#include "worlddata/tiles/region_request.hpp"

#include <algorithm>
#include <array>
#include <barrier>
#include <cstddef>
#include <cstdint>
#include <map>
#include <memory>
#include <ostream>
#include <span>
#include <string>
#include <string_view>
#include <thread>
#include <tuple>
#include <utility>
#include <vector>

#include <doctest/doctest.h>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;
namespace test = khaoz::test;
namespace channels = khaoz::test::channels;
using channels::channel_at;
using channels::every_channel;
using channels::generations_of;
using channels::home;
using channels::request_of;
using refused = region_read_refusal_reason;

std::uint64_t generation_of(const region_generations& read, std::uint32_t channel) {
    const auto found = std::ranges::find(channels::region_channels, channel);
    REQUIRE(found != channels::region_channels.end());
    return generations_of(read).at(static_cast<std::size_t>(found - channels::region_channels.begin()));
}

region_generations admitted_read(const version_lease& snapshot, const region_read_request& request) {
    region_generations read{};
    region_read_refusal refusal{};
    REQUIRE(read_region_generations(snapshot, request, read, refusal) == KHAOZ_OK);
    return read;
}

/// The stamps and the rows of every channel over the versions of one world.
class stamp_history {
  public:
    /// Reads a version and compares each of its rows with those of every earlier one.
    void record(std::string_view name, const version_lease& snapshot, const khaoz_tiles_read_context& context) {
        const khaoz::fp::FpScope scope;
        const channels::row_source from(scope, *snapshot);
        names_.emplace_back(name);
        std::string stale;
        for (const auto region : from.view.order)
            for (std::int32_t plane = 0; plane < from.view.geometry.plane_count; ++plane) {
                const auto read = admitted_read(snapshot, request_of(context, region, plane, every_channel));
                for (const auto channel : channels::region_channels)
                    add(from, {channel, region, plane}, generation_of(read, channel), stale);
            }
        for (const auto region : from.view.order)
            for (const auto channel : channels::cover_channels) {
                const auto request = request_of(context, region, 0, channel);
                region_read_refusal refusal{};
                REQUIRE(check_cover_request(scope, snapshot, request, refusal) == KHAOZ_OK);
                add(from, {channel, region}, channel_generation(scope, *snapshot, request, channel), stale);
            }
        add(from, {channels::description}, description_generation(*snapshot), stale);
        add(from, {channels::interiors}, interiors_generation(*snapshot), stale);
        CHECK(stale == "");
    }

    /// Whether the last version changed these rows.
    [[nodiscard]] bool moved(const channel_at& at) const {
        const auto found = stamps_.find(key_of(at));
        REQUIRE(found != stamps_.end());
        const auto& stamps = found->second;
        const auto last = names_.size() - 1;
        REQUIRE(stamps.size() > 1);
        const auto rows = std::span(stamps).last(2);
        REQUIRE((rows[1].version == last && rows[0].version == last - 1));
        return rows[0].rows != rows[1].rows;
    }

  private:
    struct stamp {
        std::size_t version;
        std::uint64_t generation, rows;
    };
    using stamp_key = std::tuple<std::uint32_t, std::int32_t, std::int32_t, std::int32_t>;

    static stamp_key key_of(const channel_at& at) { return {at.channel, at.region.rx, at.region.rz, at.plane}; }

    void add(const channels::row_source& from, const channel_at& at, std::uint64_t generation, std::string& stale) {
        auto& stamps = stamps_[key_of(at)];
        const auto rows = channels::rows_of(from, at);
        for (const auto& earlier : stamps)
            if (earlier.rows != rows && earlier.generation == generation && stale.empty())
                stale = "channel " + std::to_string(at.channel) + " of region " + std::to_string(at.region.rx) + " " +
                        std::to_string(at.region.rz) + ", plane " + std::to_string(at.plane) + ", since " +
                        names_.at(earlier.version);
        stamps.push_back({names_.size() - 1, generation, rows});
    }

    std::vector<std::string> names_;
    std::map<stamp_key, std::vector<stamp>> stamps_;
};

void run(const channels::edit_script& script) {
    CAPTURE(script.name);
    test::product_document document;
    stamp_history history;
    auto world = script.world;
    const auto publish = [&](std::string_view name) {
        const auto publication = document.publish(world);
        history.record(name, version_lease(publication.snapshot), publication.context);
    };
    publish("the first version");
    for (const auto& edit : script.edits) {
        CAPTURE(edit.name);
        edit.change(world);
        world.same_catalog = !edit.selects_catalog;
        publish(edit.name);
        for (const auto& at : edit.moves) {
            CAPTURE(at.channel);
            CAPTURE(at.plane);
            CHECK(history.moved(at));
        }
    }
}

/// The region that a file brings holds the only deck that reaches region (0, 0) from outside it.
void run_filed_region() {
    constexpr region_coord wrapped{67108864, 0};
    constexpr channel_at reach{tile_channel::Reach, home};
    test::filed_world world({home, wrapped});
    REQUIRE(begin_catalog(world.catalog(), 1) == KHAOZ_OK);
    world.append(
        R"({"archetypes":[{"id":"post","name":"post","meshRef":"post.glb","walkSurfaces":[{"height":0.5}]}]})");
    REQUIRE(finish_catalog(world.catalog()) == KHAOZ_OK);
    world.install(home);
    stamp_history history;
    history.record("home", world.owner.lease_current(), world.context());
    world.install(wrapped);
    history.record("both", world.owner.lease_current(), world.context());
    CHECK(history.moved(reach));
    const auto body = *find_region(*world.owner.lease_current(), home);
    history.record("home again",
                   test::patch_regions(world.owner,
                                       {{home, KHAOZ_TILES_UPSERT, body}, {wrapped, KHAOZ_TILES_REMOVE, {}}},
                                       test::patch_scope::whole),
                   world.context());
    CHECK(history.moved(reach));
}

/// A version on which nothing is proved yet, whose last change is the small deck two regions away.
struct small_footprint {
    test::product_document document;
    test::product_publication last;

    small_footprint() : last(publish(document)) {}

    [[nodiscard]] region_generations read(std::uint32_t mask) const {
        return admitted_read(version_lease(last.snapshot), request_of(last.context, home, 0, mask));
    }

  private:
    static test::product_publication publish(test::product_document& into) {
        auto world = channels::small_footprint_world();
        static_cast<void>(into.publish(world));
        channels::small_footprint_edit()(world);
        world.same_catalog = true;
        return into.publish(world);
    }
};

} // namespace

TEST_SUITE("tiles_channels") {
    TEST_CASE("ChangedRowsAlwaysChangeTheGeneration") {
        SUBCASE("by an edit of the live world") {
            for (const auto& script : channels::all_edit_scripts())
                run(script);
        }
        SUBCASE("by a region from a file") { run_filed_region(); }
        SUBCASE("whichever channel asks first") {
            using namespace tile_channel;
            const auto check = [](const small_footprint& world) {
                const auto generation = world.last.snapshot->generation();
                CHECK(world.read(Walk).walk == generation);
                CHECK(world.read(Objects).objects == generation);
                CHECK(world.read(Reach).reach == generation);
                const khaoz::fp::FpScope scope;
                const channels::row_source from(scope, *world.last.snapshot);
                const std::vector expected{channels::small_footprint_deck};
                CHECK((channels::decks_over(from, {Reach, home}) == expected));
                const auto inputs = inputs_of(scope, *world.last.snapshot, home, Reach);
                const auto searched = inputs.regions.searched(from.view);
                CHECK(std::ranges::find(searched, expected.front().region) != searched.end());
            };
            for (const auto first : {Walk, Reach, Walk | Objects | Reach}) {
                CAPTURE(first);
                const small_footprint world;
                static_cast<void>(world.read(first));
                check(world);
            }
            const small_footprint world;
            std::barrier start(2);
            region_generations walk{}, reach{};
            region_read_refusal refusal{};
            khaoz_status status = KHAOZ_ERROR_INTERNAL;
            const version_lease lease(world.last.snapshot);
            std::jthread other([&] {
                start.arrive_and_wait();
                status = read_region_generations(lease, request_of(world.last.context, home, 0, Walk), walk, refusal);
            });
            start.arrive_and_wait();
            reach = world.read(Reach);
            other.join();
            CHECK(status == KHAOZ_OK);
            CHECK(walk.walk == world.last.snapshot->generation());
            CHECK(reach.reach == world.last.snapshot->generation());
            check(world);
        }
    }

    TEST_CASE("EveryAnchorTapLiesInTheRing") {
        const khaoz::fp::FpScope scope;
        test::product_document document;
        // Without a resident a corner looks in all of its regions. The largest footprint is still compact.
        auto input = test::empty_world();
        input.catalog.emplace().archetypes.push_back(test::walk::walkable("hall", {120, -120}, {}));
        const auto empty = document.publish(input);
        auto view = product_view_of(*empty.snapshot, product_need::catalog);
        auto archetype = view.catalog->archetypes.front();

        std::size_t rings = 0;
        std::vector<region_coord> outside, taps;
        const auto try_anchor = [&](region_coord region, std::span<const region_coord> ring, tile_coord local) {
            region_object object;
            object.x = region.rx * region_edge + local.x;
            object.z = region.rz * region_edge + local.z;
            for (const std::int32_t turn : {0, 1, 2, 3}) {
                object.rotation = turn;
                const auto at = world_anchor(scope, {archetype, object}, view.geometry.tile_size);
                taps.clear();
                add_bilinear_regions(scope, view, {at.x, at.z, 0}, taps);
                for (const auto tap : taps)
                    if (std::ranges::find(ring, tap) == ring.end())
                        outside.push_back(region);
            }
        };
        for (const std::int32_t rx : {0, -1, 32767, 32768, 32769, -32768, -32769, 16777217})
            for (const std::int32_t rz : {0, 32768, -32768, -16777217}) {
                const auto inputs = inputs_of(scope, *empty.snapshot, {rx, rz}, tile_channel::Walk);
                if (inputs.regions.holds_every())
                    continue;
                ++rings;
                for (const float tile_size : {0.001F, 0.0037F, 0.3F, 1.0F, 1.3F, 999.9F, 1000.0F}) {
                    view.geometry.tile_size = tile_size;
                    for (const std::int32_t side : {-120, -119, -1, 1, 2, 119, 120})
                        for (const std::int32_t other : {-120, -1, 119, 120}) {
                            archetype.size_x = side;
                            archetype.size_z = other;
                            for (const std::int32_t x : {0, 1, 62, 63})
                                for (const std::int32_t z : {0, 63})
                                    try_anchor({rx, rz}, inputs.regions.named(), {x, z, 0});
                        }
                }
            }
        // The bound counts the region 32,768 in on both sides of zero.
        CHECK(rings == 5 * 3);
        CHECK(outside.empty());
    }

    TEST_CASE("AnUnrelatedEditKeepsTheGeneration") {
        constexpr region_coord neighbour{-1, 0}, distant{4, 0};
        test::product_document document;
        auto world = channels::nine_regions(1);
        world.residents.push_back(test::empty_region(distant));
        const auto publish = [&] {
            const auto publication = document.publish(world);
            world.same_catalog = true;
            const auto read = admitted_read(version_lease(publication.snapshot),
                                            request_of(publication.context, home, 0, every_channel));
            return std::pair(read, description_generation(*publication.snapshot));
        };
        const auto [first, first_world] = publish();

        auto& body = channels::resident(world, distant);
        body = channels::resident(world, home);
        body.coord = distant;
        body.objects = {test::stored_object("deck", {4 * 64, 5, 0})};
        const auto [after, after_world] = publish();
        CHECK(generations_of(after) == generations_of(first));
        CHECK(after_world == first_world);

        // Water looks at no region to the west, and the catalog channels look at none at all.
        channels::raise(neighbour, 0, 900)(world);
        const auto [beside, beside_world] = publish();
        CHECK(beside.height != first.height);
        CHECK(beside.water == first.water);
        CHECK(beside.materials == first.materials);
        CHECK(beside.archetypes == first.archetypes);
        CHECK(beside_world == first_world);

        channels::catalog_of(world).materials.front().texture = std::string("soil.png");
        world.same_catalog = false;
        const auto [painted, painted_world] = publish();
        CHECK(painted.materials != beside.materials);
        CHECK(painted.height == beside.height);
        CHECK(painted.ground == beside.ground);
        CHECK(painted_world == first_world);
    }

    TEST_CASE("EveryRefusalNamesItsReasonAndItsRegion") {
        constexpr region_generations stale{1, 2, 3, 4, 5, 6, 7, 8, 9, 10};
        const region_read_refusal old{{}, refused::ReentrantRead, true, tile_key(map_kind)};
        for (const auto& world : test::requests::request_worlds()) {
            CAPTURE(world.name);
            test::product_document document;
            const auto publication = document.publish(world.input);
            version_lease snapshot(publication.snapshot);
            if (world.draft) {
                std::shared_ptr<khaoz::worlddata::document> writer;
                REQUIRE(acquire_document(document.token(), writer) == KHAOZ_OK);
                world.draft(*writer);
                snapshot = writer->publish();
            }
            for (std::size_t index = 0; index < world.requests.size(); ++index) {
                CAPTURE(index);
                const auto& asked = world.requests[index];
                auto request = request_of(publication.context, asked.region, asked.plane, asked.mask);
                request.expected_lineage += asked.other_lineage ? 1 : 0;
                request.expected_binding += asked.other_binding ? 1 : 0;
                auto read = stale;
                auto refusal = old;
                const auto status = read_region_generations(snapshot, request, read, refusal);
                const bool admitted = asked.reason == refused::None;
                CHECK(status == (admitted ? KHAOZ_OK : KHAOZ_ERROR_INVALID_ARGUMENT));
                CHECK((refusal.reason == asked.reason));
                CHECK(refusal.has_key == asked.key.has_value());
                CHECK((refusal.offending_key == asked.key.value_or(block_key{})));
                CHECK(refusal.request.mask == (admitted ? 0 : asked.mask));
                CHECK((refusal.request.region == (admitted ? region_coord{} : asked.region)));
                for (const auto channel : channels::region_channels) {
                    CAPTURE(channel);
                    CHECK((generation_of(read, channel) != 0) == (admitted && (asked.mask & channel) != 0));
                }
            }
        }

        auto read = stale;
        auto refusal = old;
        CHECK(read_region_generations({}, {home, 0, every_channel, 1, 1}, read, refusal) == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(generations_of(read) == std::array<std::uint64_t, 8>{});
        CHECK((refusal.reason == refused::None && !refusal.has_key && refusal.request.mask == 0));
    }
}

#include "common/fp_scope.hpp"
#include "counted_allocations.hpp"
#include "khaoz/worlddata/tiles_read.hpp"
#include "tiles_cover_fixture.hpp"
#include "tiles_file_fixture.hpp"
#include "tiles_handover_fixture.hpp"
#include "tiles_product_fixture.hpp"
#include "tiles_product_reads.hpp"
#include "tiles_walk_fixture.hpp"
#include "worlddata/store/document.hpp"
#include "worlddata/tiles/byte_codec.hpp"
#include "worlddata/tiles/cover_objects.hpp"
#include "worlddata/tiles/cover_surface.hpp"
#include "worlddata/tiles/file_admission.hpp"
#include "worlddata/tiles/live_map.hpp"
#include "worlddata/tiles/version_facts.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <latch>
#include <memory>
#include <new>
#include <string>
#include <string_view>
#include <thread>
#include <utility>
#include <vector>

#include <doctest/doctest.h>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;
namespace test = khaoz::test;
namespace channels = khaoz::test::channels;
using channels::every_channel;
using channels::request_of;

struct counted_read {
    khaoz_status status, interiors_status;
    std::size_t allocations;
    region_generations generations;
    std::uint64_t interiors_generation;
};

counted_read read_counted(const test::product_publication& world, region_coord region) {
    const version_lease snapshot(world.snapshot);
    const auto request = request_of(world.context, region, 0, every_channel);
    counted_read read{};
    region_read_refusal refusal{};
    const auto before = test::scalar_allocations();
    read.status = read_region_generations(snapshot, request, read.generations, refusal);
    read.interiors_status = read_world_interiors_generation(snapshot, channels::world_request_of(world.context),
                                                            read.interiors_generation, refusal);
    read.allocations = test::scalar_allocations() - before;
    return read;
}

/// Four hundred residents with two absent regions between each pair, so no ring holds more than its own.
test::product_input sparse_world() {
    std::vector<test::region_draft> residents;
    for (std::int32_t rz = 0; rz < 60; rz += 3)
        for (std::int32_t rx = 0; rx < 60; rx += 3)
            residents.push_back(test::empty_region({rx, rz}));
    return test::catalog_world(std::move(residents),
                               {test::walk::walkable("post", {1, 1}, test::walk::slots{test::walk::deck(0.5F)})});
}

test::product_input world_with(void (*change)(test::product_input&)) {
    auto world = test::complete_world();
    change(world);
    return world;
}

/// Two regions far from each other with a layer on each plane, and a solid of this length beside them.
test::product_input planted_world(std::int32_t side) {
    auto world = test::cover::planted_world({{0, 0}, {3, 0}}, {test::cover::grass_on(), test::cover::grass_on(1)});
    world.catalog.emplace().archetypes.push_back(test::cover::cover_archetype("beam", {side, 1}));
    return world;
}

struct world_case {
    std::string_view name;
    test::product_input input;
    khaoz_status status = KHAOZ_OK;
};

std::vector<world_case> readable_worlds() {
    return {{"small", test::complete_world()},
            {"sparse", sparse_world()},
            {"not near", world_with([](auto& world) { world.catalog->archetypes.front().size_x = 200; })},
            {"with a stray", world_with([](auto& world) { world.residents.front().objects.front().x = 500; })},
            {"planted", planted_world(1)},
            {"planted, where every region counts", planted_world(100)}};
}

/// Counts the allocations of a read. The next one starts with its slots still filled.
struct products_read {
    tile_region_products products;
    khaoz_status status = KHAOZ_ERROR_INTERNAL;
    std::size_t allocations = 0;
    region_read_refusal refusal{};

    void run(tile_product_cache& cache, const version_lease& snapshot, const region_read_request& request) {
        const auto before = test::scalar_allocations();
        status = read_region_products(cache, snapshot, request, products, refusal);
        allocations = test::scalar_allocations() - before;
    }

    /// The error of a read that was admitted: no slot and an empty record.
    void check_failed(khaoz_status expected) const {
        CHECK(status == expected);
        CHECK((channels::handles_of(products) == channels::slot_values<std::shared_ptr<const void>>{}));
        CHECK((refusal.reason == region_read_refusal_reason::None));
        CHECK(refusal.request.mask == 0);
        CHECK_FALSE(refusal.has_key);
    }
};

} // namespace

TEST_CASE("GenerationsAllocateNothing" * doctest::test_suite("tiles_allocations")) {
    auto worlds = readable_worlds();
    worlds.push_back({"unreadable",
                      world_with([](auto& world) { world.residents.front().planes.front().settings.emplace(1); }),
                      KHAOZ_ERROR_INVALID_ARGUMENT});
    auto far_ground = planted_world(1);
    far_ground.residents.back().planes.front().overlay.emplace(5, std::uint16_t{0});
    worlds.push_back({"planted, with short ground far away", std::move(far_ground)});
    for (const auto& row : worlds) {
        CAPTURE(row.name);
        test::product_document document;
        const auto before = test::scalar_allocations();
        const auto world = document.publish_drafted(row.input);
        // A counter that nothing moves would pass every check below.
        REQUIRE(test::scalar_allocations() > before);
        // The first read of a version also proves its facts.
        for (int pass = 0; pass < 2; ++pass)
            for (const auto region : {row.input.residents.front().coord, row.input.residents.back().coord}) {
                const auto read = read_counted(world, region);
                CHECK(read.allocations == 0);
                if (region == row.input.residents.front().coord)
                    CHECK(read.status == row.status);
                CHECK((read.generations.reach != 0) == (read.status == KHAOZ_OK));
                CHECK((read.generations.cover != 0) == (read.status == KHAOZ_OK));
                CHECK(read.interiors_status == row.status);
                CHECK((read.interiors_generation != 0) == (row.status == KHAOZ_OK));
            }
    }
    test::handover_document document;
    const auto twin = document.prepare_world(test::complete_world());
    const auto read = read_counted(twin, {0, 0});
    CHECK(read.status == KHAOZ_OK);
    CHECK(read.interiors_status == KHAOZ_OK);
    CHECK(read.allocations == 0);
}

TEST_CASE("ARegionDigestFollowsItsBlockAndRetriesAfterAllocationFailure" * doctest::test_suite("tiles_allocations")) {
    test::handover_document document;
    const auto input = test::complete_world();
    const auto world = document.prepare_world(input);
    document.publish(world);
    constexpr region_coord origin{0, 0}, west{-1, 0};
    test::fail_allocation_after(0);
    CHECK_THROWS_AS(static_cast<void>(region_digest(*world.snapshot, origin)), std::bad_alloc);
    REQUIRE_FALSE(test::allocation_failure_pending());

    const auto first = region_digest(*world.snapshot, origin);
    auto& owner = document.writer();
    constexpr auto edit = change_cause::edit;
    auto& metadata = owner.draft<tile_block<manifest>>(tile_key(manifest_kind), edit).value;
    metadata.display_name = std::string("another display name");
    const auto shared = owner.publish();
    REQUIRE(find_region(*shared, origin) == find_region(*world.snapshot, origin));
    const auto before = test::scalar_allocations();
    const auto from_shared_block = region_digest(*shared, origin);
    const auto allocations = test::scalar_allocations() - before;
    CHECK(from_shared_block == first);
    CHECK(allocations == 0);

    auto changed = input.residents.back();
    changed.objects.front().rotation += 1;
    owner.draft<region_block>(tile_key(region_kind, origin), edit) = store_region(std::move(changed));
    const auto edited = owner.publish();
    CHECK(region_digest(*edited, origin) != first);
    CHECK(region_digest(*world.snapshot, origin) == first);

    digest256 left{}, right{};
    std::latch ready(2);
    const auto read_region = [&](digest256& output) {
        ready.arrive_and_wait();
        output = region_digest(*edited, west);
    };
    std::jthread one([&] { read_region(left); });
    std::jthread two([&] { read_region(right); });
    one.join();
    two.join();
    CHECK(left == right);
    CHECK(left == region_digest(*edited, west));
}

TEST_CASE("AWarmReadAllocatesNothing" * doctest::test_suite("tiles_allocations")) {
    using namespace tile_channel;
    for (auto& row : readable_worlds()) {
        CAPTURE(row.name);
        test::product_document document;
        const auto first = document.publish(row.input);
        // No channel looks at the name of the world.
        row.input.header.display_name = std::string("renamed");
        row.input.same_catalog = true;
        const auto renamed = document.publish(row.input);
        REQUIRE(renamed.snapshot->generation() > first.snapshot->generation());
        const version_lease before(first.snapshot), after(renamed.snapshot);
        tile_product_cache cache;
        const auto lineage = first.context.expected_lineage;
        const auto described = channels::admitted_description(cache, before, lineage);
        const auto interiors = channels::admitted_interiors(cache, before, first.context);
        for (const auto region : {row.input.residents.front().coord, row.input.residents.back().coord}) {
            CAPTURE(region.rx);
            products_read read;
            for (const auto mask :
                 {Height | Ground | Walk, Walk | Reach | Water | Materials, Objects, Cover | CoverFlat}) {
                read.run(cache, before, request_of(first.context, region, 0, mask));
                CHECK(read.status == KHAOZ_OK);
                CHECK(read.allocations != 0);
            }
            read.run(cache, before, request_of(first.context, region, 0, Archetypes));
            for (const auto* snapshot : {&before, &after, &before})
                for (const auto mask : {every_channel, Ground | Reach | Archetypes}) {
                    read.run(cache, *snapshot, request_of(first.context, region, 0, mask));
                    CHECK(read.status == KHAOZ_OK);
                    CHECK(read.allocations == 0);
                }
        }
        std::shared_ptr<const world_description> again;
        region_read_refusal refusal{};
        const auto start = test::scalar_allocations();
        const auto status = read_world_description(cache, after, lineage, again, refusal);
        CHECK(test::scalar_allocations() == start);
        CHECK(status == KHAOZ_OK);
        CHECK((again == described));

        std::shared_ptr<const world_interiors> same;
        const auto next = test::scalar_allocations();
        const auto found = read_world_interiors(cache, after, channels::world_request_of(first.context), same, refusal);
        CHECK(test::scalar_allocations() == next);
        CHECK(found == KHAOZ_OK);
        CHECK((same == interiors));
    }
}

TEST_CASE("AFillAllocatesNothing" * doctest::test_suite("tiles_allocations")) {
    std::vector<test::region_draft> residents;
    for (const std::int32_t rx : {0, 1})
        residents.emplace_back(test::empty_region({rx, 0}))
            .planes.front()
            .settings.emplace(std::size_t{4096}, tile_setting::Indoors);
    test::product_document document;
    const auto world = document.publish(test::catalog_world(std::move(residents)));
    const version_lease snapshot(world.snapshot);
    const auto fill = std::make_unique<interior_fill>();
    region_read_refusal refusal{};
    const auto before = test::scalar_allocations();
    const auto status = fill_interior(snapshot, world.context.expected_lineage, {5, 5, 0}, *fill, refusal);
    CHECK(test::scalar_allocations() == before);
    CHECK(status == KHAOZ_OK);
    CHECK(fill->tile_count == interior_fill::max_tiles);
    CHECK(fill->cut_off);
}

TEST_CASE("ARefusedReadBuildsNothing" * doctest::test_suite("tiles_allocations")) {
    using namespace tile_channel;
    test::product_document document;
    const auto world = document.publish_drafted(
        world_with([](auto& input) { input.residents.back().planes.front().overlay.emplace(1, std::uint16_t{9}); }));
    const version_lease snapshot(world.snapshot);
    tile_product_cache cache;
    products_read read;
    read.run(cache, snapshot, request_of(world.context, {0, 0}, 0, Height | Ground));
    CHECK(read.status == KHAOZ_ERROR_INVALID_ARGUMENT);
    CHECK((read.refusal.reason == region_read_refusal_reason::ManagedOnlyInputs));
    for (const bool warm : {false, true}) {
        CAPTURE(warm);
        read.run(cache, snapshot, request_of(world.context, {0, 0}, 0, Height));
        CHECK(read.status == KHAOZ_OK);
        CHECK((read.allocations == 0) == warm);
    }
}

TEST_CASE("AFailedReadKeepsWhatItBuiltBefore" * doctest::test_suite("tiles_allocations")) {
    using namespace tile_channel;
    test::product_document document;
    tile_product_cache cache;
    products_read read;
    SUBCASE("A builder meets a value that the check has let pass") {
        auto input = planted_world(1);
        input.residents.front().planes.at(1).underlay.emplace(1, test::cover::soil_key);
        const auto world = document.publish_drafted(input);
        const version_lease snapshot(world.snapshot);
        snapshot->remember(version_fact::readable);
        read.run(cache, snapshot, request_of(world.context, {3, 0}, 0, every_channel));
        REQUIRE(read.status == KHAOZ_OK);
        read.run(cache, snapshot, request_of(world.context, {0, 0}, 0, every_channel));
        read.check_failed(KHAOZ_ERROR_INTERNAL);
        read.run(cache, snapshot, request_of(world.context, {0, 0}, 0, Height | Ground | Walk));
        CHECK(read.status == KHAOZ_OK);
        CHECK(read.allocations == 0);
        read.run(cache, snapshot, request_of(world.context, {0, 0}, 0, Cover));
        read.check_failed(KHAOZ_ERROR_INTERNAL);
    }
    SUBCASE("The last allocation fails") {
        const auto world = document.publish_drafted(test::complete_world());
        const version_lease snapshot(world.snapshot);
        const auto request = request_of(world.context, {0, 0}, 0, every_channel);
        tile_product_cache twin;
        read.run(twin, snapshot, request);
        REQUIRE(read.status == KHAOZ_OK);
        test::fail_allocation_after(read.allocations - 1);
        read.run(cache, snapshot, request);
        REQUIRE_FALSE(test::allocation_failure_pending());
        read.check_failed(KHAOZ_ERROR_OUT_OF_MEMORY);
        read.run(cache, snapshot, request_of(world.context, {0, 0}, 0, every_channel & ~CoverFlat));
        CHECK(read.status == KHAOZ_OK);
        CHECK(read.allocations == 0);
        read.run(cache, snapshot, request);
        CHECK(read.status == KHAOZ_OK);
        CHECK(read.allocations != 0);
    }
}

TEST_CASE("AFailedPrepareKeepsTheDraftsAndBothVersions" * doctest::test_suite("tiles_allocations")) {
    struct number_block final : block {
        int value = 0;
    };
    constexpr block_key first{1, 0, 0, 0, 0}, second{1, 1, 0, 0, 0};
    const auto value_at = [](const version& snapshot, block_key key) {
        const auto* found = dynamic_cast<const number_block*>(snapshot.find(key));
        return found ? found->value : 0;
    };
    document doc;
    for (int32_t x = 1; x <= 80; ++x)
        doc.draft<number_block>({1, 2, x, 0, 0}, change_cause::residency).value = x;
    doc.draft<number_block>(first, change_cause::edit).value = 1;
    const auto visible = doc.publish();
    bool at_once = false;
    SUBCASE("prepare") {}
    SUBCASE("publish") { at_once = true; }
    version_lease hidden;
    if (!at_once) {
        doc.draft<number_block>(first, change_cause::edit).value = 2;
        hidden = doc.prepare();
    }
    doc.draft<number_block>(first, change_cause::edit).value = 3;
    doc.draft<number_block>(second, change_cause::edit).value = 3;
    const auto number = doc.next_generation();

    version_lease made;
    std::size_t failures = 0;
    for (; !made.get(); ++failures) {
        CAPTURE(failures);
        const auto held = test::live_allocations();
        test::fail_allocation_after(failures);
        // Outside a doctest macro, which would swallow the exception.
        try {
            made = at_once ? doc.publish() : doc.prepare();
        } catch (const std::bad_alloc&) {
            CHECK(test::live_allocations() == held);
            CHECK(doc.next_generation() == number);
            CHECK(doc.lease_current().get() == visible.get());
            CHECK(value_at(*visible, first) == 1);
            CHECK(value_at(*visible, {1, 2, 80, 0, 0}) == 80);
            if (hidden.get()) {
                CHECK_FALSE(doc.publish(*hidden));
                CHECK(value_at(*hidden, first) == 2);
            }
        }
    }
    // No allocation met the last failure, so another prepare has to.
    bool failed = false;
    try {
        doc.prepare();
    } catch (const std::bad_alloc&) {
        failed = true;
    }
    CHECK(failed);
    CHECK(failures > 1);
    CHECK(made->generation() == number);
    CHECK((value_at(*made, first) == 3 && value_at(*made, second) == 3));
    CHECK(value_at(*made, {1, 2, 80, 0, 0}) == 80);
    CHECK(made->find(second)->generation() == number);
}

TEST_CASE("PublishingAndAbandoningAHandOverNeedNoAllocation" * doctest::test_suite("tiles_allocations")) {
    test::handover_document document;
    const auto input = test::empty_world();
    const auto first = document.prepare_world(input);
    test::handover_rows empty;
    const auto newest = document.prepare(empty, 0);
    const auto without_memory = [](const auto& call) {
        const auto start = test::scalar_allocations();
        test::fail_allocation_after(0);
        const auto status = call();
        const auto allocations = test::scalar_allocations() - start;
        const bool pending = test::allocation_failure_pending();
        if (pending) {
            bool rejected_probe = false;
            try {
                ::operator delete(::operator new(1));
            } catch (const std::bad_alloc&) {
                rejected_probe = true;
            }
            CHECK(rejected_probe);
        }
        CHECK(pending);
        CHECK(allocations == 0);
        CHECK(status == KHAOZ_OK);
    };
    khaoz_tiles_refusal refusal{};
    without_memory([&] { return khaoz_tiles_publish_version(document.token(), first.lease.token, &refusal); });
    CHECK(refusal.present == 1);
    CHECK(refusal.reason == KHAOZ_TILES_STALE_BASE);
    CHECK(document.writer().lease_current()->generation() == 0);
    without_memory([&] { return khaoz_tiles_publish_version(document.token(), newest.lease.token, &refusal); });
    CHECK(refusal.present == 0);
    CHECK(document.writer().lease_current().get() == newest.snapshot.get());
    const auto discarded = document.prepare(empty, 0);
    khaoz_tiles_publication_info shown{};
    without_memory([&] { return khaoz_tiles_abandon_versions(document.token(), &shown); });
    CHECK(shown.generation == newest.snapshot->generation());
    CHECK(document.writer().lease_newest().get() != discarded.snapshot.get());
}

TEST_CASE("EveryHandOverAllocationFailureKeepsTheHiddenBaseAndAllowsRetry" * doctest::test_suite("tiles_allocations")) {
    const auto world = test::empty_world();
    auto body = test::empty_region({0, 0});
    body.planes.front().overlay.emplace(4096, std::uint16_t{9});
    body.objects.push_back(test::stored_object("oak", {1, 0, 0}));
    test::handover_rows changed;
    changed.add_loaded(body);
    bool first = false, shown = false;
    SUBCASE("The first hand-over") { first = true; }
    SUBCASE("On a hidden base") {}
    SUBCASE("On a base that is shown before the retry") { shown = true; }
    std::size_t failures = 0;
    for (;; ++failures) {
        CAPTURE(failures);
        test::handover_document document;
        if (!first)
            static_cast<void>(document.prepare_world(world));
        const auto base = document.writer().lease_newest();
        auto updated = world.header;
        updated.display_name = std::string("a display name that requires an allocation");
        changed.set_header(updated);
        const auto input = changed.records(document.newest(), 1);
        const auto held = measure_blocks();
        khaoz_tiles_publication_info info{};
        khaoz_worldstore_lease_info lease{};
        khaoz_tiles_refusal refusal{};
        test::fail_allocation_after(failures);
        const auto status = khaoz_tiles_prepare_version(document.token(), &input, &info, &lease, &refusal);
        const bool consumed = !test::allocation_failure_pending();
        if (!consumed) {
            test::fail_allocation_after(0);
            void* allocation = ::operator new(sizeof(int), std::nothrow);
            ::operator delete(allocation);
        }
        test::RetainedLease returned;
        returned.token = lease.lease;
        CHECK(document.writer().lease_current()->generation() == 0);
        if (status == KHAOZ_OK) {
            REQUIRE_FALSE(consumed);
            REQUIRE(returned.token != 0);
            const auto snapshot = document.writer().lease_newest();
            CHECK_FALSE(check_complete(*snapshot).reason);
            CHECK_FALSE(first_mismatch(*snapshot));
            break;
        }
        REQUIRE(consumed);
        REQUIRE(status == KHAOZ_ERROR_OUT_OF_MEMORY);
        CHECK(info.generation == 0);
        CHECK(returned.token == 0);
        CHECK(refusal.present == 0);
        CHECK(measure_blocks() == held);
        CHECK(document.writer().lease_newest().get() == base.get());
        CHECK_FALSE(find_region(*base, body.coord));
        if (shown)
            REQUIRE(document.writer().publish(*base));
        const auto retried = document.prepare(changed, 1);
        REQUIRE(find_region(*retried.snapshot, body.coord));
        CHECK(required_row(find_region(*retried.snapshot, body.coord)->planes.front().overlay).at(0) == 9);
    }
    CHECK(failures > 1);
}

TEST_CASE("AnExchangeOfRegionsAllocatesNothingInEitherDirection" * doctest::test_suite("tiles_allocations")) {
    // One region more each round, so the table passes every size at which a library may grow it.
    constexpr std::int32_t rounds = 300;
    live_map map(1);
    const auto flags = std::make_shared<native_block>(KHAOZ_TILES_BLOCK_SHORTS, 4096U);
    for (std::int32_t x = 0; x < rounds; ++x) {
        CAPTURE(x);
        const std::array changes{live_map_change{{x, 0}, flags}, live_map_change{{x, 1}, flags},
                                 live_map_change{{x - 1, 1}, {}}};
        auto prepared = map.prepare(changes);
        const auto before = test::scalar_allocations();
        const bool published = map.exchange(prepared, {});
        const bool restored = map.exchange(prepared, {});
        const bool again = map.exchange(prepared, {});
        CHECK(test::scalar_allocations() == before);
        CHECK((published && restored && again));
    }
    const live_map::reading held(map);
    CHECK(held.flags({rounds - 1, 1}));
    CHECK_FALSE(held.flags({rounds - 2, 1}));
}

TEST_CASE("ASampleOfALayerAllocatesNothing" * doctest::test_suite("tiles_allocations")) {
    test::product_document document;
    const auto world = document.publish(test::complete_world());
    const auto view = product_view_of(*world.snapshot, product_need::catalog);
    foliage_rows layers;
    auto& layer = layers.emplace_back().emplace();
    layer.width = layer.height = 1;
    layer.cell_size = layer.edge_fade = 2.0F;
    layer.door_clearance = 1.0F;
    layer.origin_x = 3.5F;
    layer.origin_z = -2.5F;
    layer.density.emplace(1, std::byte{255});
    const khaoz::fp::FpScope scope;
    product_outcome outcome;
    const auto objects = collect_cover_objects(scope, view, layers, {0, 0}, view.order, outcome);
    const auto before = test::scalar_allocations();
    const auto smooth = cover_sampler(scope, view).sample({layer, objects.on(0), true}, {3.5F, -2.5F}, outcome);
    const auto flat = cover_sampler(scope, view).sample({layer, objects.on(0), false}, {3.5F, -2.5F}, outcome);
    CHECK(test::scalar_allocations() == before);
    CHECK_FALSE(outcome.failed());
    CHECK((smooth.density > 0.0F && flat.density > 0.0F));
}

TEST_CASE("An engine filename reports failure to allocate the checked spelling" *
          doctest::test_suite("tiles_allocations")) {
    constexpr std::u16string_view name = u"r_-2147483648_-2147483648.json.0123456789abcdef0123456789abcdef.new";
    const auto unable_to_copy = [&] {
        test::fail_allocation_after(0);
        try {
            static_cast<void>(engine_file_name(name));
            return false;
        } catch (const std::bad_alloc&) {
            return true;
        }
    };
    CHECK(unable_to_copy());
    CHECK(engine_file_name(name).text() == name);
}

TEST_CASE("A late share allocation failure clears all records and preserves the earlier caller's ownership" *
          doctest::test_suite("tiles_allocations")) {
    test::file_fixture fixture;
    test::file_token_owner region;
    const auto directory = fixture.folder.path / "regions";
    REQUIRE(std::filesystem::create_directory(directory));
    constexpr std::string_view body = R"({"planes":[null],"objects":[{"id":19}],"markers":[{"name":"door"}]})";
    files::test::put_file(directory / "r_0_0.json", body);
    const auto hash = digest_hex(sha256(std::as_bytes(std::span(body))));
    const std::vector<uint16_t> units(hash.begin(), hash.end());
    const khaoz_tiles_text_view expected{units.data(), static_cast<uint32_t>(units.size()), 1, {}};
    uint32_t staged = 0;
    REQUIRE(khaoz_tiles_load_file_region(&fixture.path, {0, 0}, &expected, 1, &region.token, &staged,
                                         &fixture.refusal) == KHAOZ_OK);
    REQUIRE(fixture.refusal.present == 0);
    struct row_shares {
        khaoz_tiles_shared_region rows{};
        ~row_shares() {
            if (rows.objects.block)
                khaoz_tiles_block_release(rows.objects.block);
            if (rows.markers.block)
                khaoz_tiles_block_release(rows.markers.block);
        }
    };
    std::array<khaoz_tiles_shared_plane, 2> old_planes{};
    row_shares original;
    REQUIRE(khaoz_tiles_share_region(region.token, old_planes.data(), 2, &original.rows, &fixture.refusal) == KHAOZ_OK);
    REQUIRE(original.rows.objects.block != 0);
    REQUIRE(original.rows.markers.block != 0);
    std::size_t allocations = 0;
    {
        row_shares calibration;
        const auto before = test::scalar_allocations();
        const auto status =
            khaoz_tiles_share_region(region.token, old_planes.data(), 2, &calibration.rows, &fixture.refusal);
        allocations = test::scalar_allocations() - before;
        REQUIRE(status == KHAOZ_OK);
    }
    REQUIRE(allocations > 0);
    const auto held = measure_blocks();
    auto records = original.rows;
    for (auto& plane : old_planes)
        plane.layers[0] = original.rows.objects;
    test::fail_allocation_after(allocations - 1);
    const auto status = khaoz_tiles_share_region(region.token, old_planes.data(), 2, &records, &fixture.refusal);
    const auto consumed = !test::allocation_failure_pending();
    if (!consumed) {
        test::fail_allocation_after(0);
        ::operator delete(::operator new(sizeof(int), std::nothrow));
    }
    REQUIRE(consumed);
    CHECK(status == KHAOZ_ERROR_OUT_OF_MEMORY);
    CHECK(records.plane_count == 0);
    CHECK(records.objects.block == 0);
    CHECK(records.markers.block == 0);
    for (const auto& plane : old_planes) {
        CHECK(plane.layers[0].block == 0);
        CHECK(plane.layers[0].address == nullptr);
    }
    CHECK(measure_blocks() == held);
}
